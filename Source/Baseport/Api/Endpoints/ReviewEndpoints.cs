using System.Collections.Frozen;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

// The inbox of a reviewer and the status page of a requester. Somebody else's review answers 404.
public static class ReviewEndpoints
{
    internal const string Inbox = "/portal/reviews";

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record Decision(string Outcome, string? Reason = null);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record Assignment(string AccountId);

    private sealed record Item(string Id, string Title, string Process, string Status, string Reason, DateTime CreatedAt, DateTime DueAt, DateTime? RemindAt, DateTime? DecidedAt, string TableId, string RecordId);

    private sealed record Shown(FieldDefinition Field, JsonNode? Value, string Html);

    private sealed record View(RequestReview Review, string Process, bool Current, IReadOnlyList<Shown> Fields, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<Shown>> Lines);

    public static void MapReviewEndpoints(this WebApplication app)
    {
        app.MapGet(Inbox, async (AppDbContext db, HttpContext ctx, CancellationToken ct) =>
        {
            if (await FormAccess.ResolveAsync(db, ctx, authenticated: true) is not { Id: { } user }) return await PortalEndpoints.SignInAsync(db, ctx, "?review=");
            return await InboxPageAsync(db, ctx, user, ct);
        }).RequireRateLimiting(RateLimit.Portal);

        app.MapGet(Inbox + "/{reviewId}", async (AppDbContext db, HttpContext ctx, string reviewId, CancellationToken ct) =>
        {
            if (!FormAccess.IsId(reviewId)) return PortalEndpoints.Missing(ctx);
            if (await FormAccess.ResolveAsync(db, ctx, authenticated: true) is not { } caller) return await PortalEndpoints.SignInAsync(db, ctx, "?review=" + reviewId);
            return await ViewAsync(db, reviewId, caller, ct) is { } view ? DetailPage(ctx, view, await FragmentEndpoints.ZoneAsync(db)) : PortalEndpoints.Missing(ctx);
        }).RequireRateLimiting(RateLimit.Portal);

        var api = app.MapGroup("/api/portal/reviews").AddEndpointFilter(PortalAccess.CheckAsync).RequireRateLimiting(RateLimit.Portal);
        api.MapGet("", async (AppDbContext db, HttpContext ctx, CancellationToken ct) =>
        {
            static object Row(Item i) => new { i.Id, i.Title, i.Process, i.Status, i.Reason, i.CreatedAt, i.DueAt, i.RemindAt, i.DecidedAt };
            var (assigned, requested) = (await AssignedAsync(db, Caller(ctx), ct), await RequestedAsync(db, Caller(ctx), ct));
            return Results.Ok(new { assigned = assigned.Select(Row), requested = requested.Select(Row) });
        });

        api.MapGet("/{reviewId}", async (AppDbContext db, HttpContext ctx, string reviewId, CancellationToken ct) =>
        {
            if (await FormAccess.ResolveAsync(db, ctx, authenticated: true) is not { } caller || await ViewAsync(db, reviewId, caller, ct) is not { } view) return Results.NotFound();
            ctx.Response.Headers.ETag = Reviews.ETag(view.Review).ToString();
            return Results.Ok(new
            {
                view.Review.Id,
                view.Review.Title,
                view.Process,
                view.Review.Status,
                view.Review.Reason,
                view.Current,
                view.Review.CreatedAt,
                view.Review.DueAt,
                view.Review.ExpiresAt,
                Fields = view.Fields.Select(f => new { f.Field.Name, f.Field.Label, f.Value }),
                Lines = view.Lines.Select(line => line.ToDictionary(c => c.Field.Name, c => c.Value))
            });
        });

        api.MapPost("/{reviewId}/decision", async (AppDbContext db, HttpContext ctx, string reviewId, Decision body, CancellationToken ct) =>
        {
            if (!Guid.TryParse(ctx.Request.Headers["Idempotency-Key"], out var key)) return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Send a random UUID as Idempotency-Key.");
            if (ctx.Request.Headers.IfMatch.Count != 1) return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Send the ETag of the review as If-Match.");
            var reason = body.Reason?.Trim() ?? "";
            if (!Reviews.Outcomes.Contains(body.Outcome)) return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Choose approved, rejected or returned.");
            if (reason.Length == 0 && body.Outcome != ReviewStatus.Approved) return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Enter a reason.");
            if (reason.Length > Reviews.MaxReason) return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Use at most 2,000 characters for the reason.");

            var result = await Reviews.DecideAsync(db, reviewId, Caller(ctx), body.Outcome, reason, ctx.Request.Headers.IfMatch.ToString(), key.ToString("N"), ct);
            if (result.Status == 404) return Results.NotFound();
            AuditLogMiddleware.Note(ctx, $"Review {reviewId}: {(result.Review == null ? "refused" : body.Outcome)}");
            return result.Status switch
            {
                200 => Results.Ok(new { result.Review!.Id, result.Review.Status, result.Review.Reason, result.Review.DecidedAt }),
                403 => ApiProblems.Write(ctx, ApiProblem.Forbidden, result.Problem),
                412 => ApiConditional.Failed(ctx),
                _ => ApiProblems.Write(ctx, ApiProblem.Conflict, result.Problem)
            };
        });

        api.MapGet("/{reviewId}/files/{attachmentId}", async (AppDbContext db, HttpContext ctx, string reviewId, string attachmentId, CancellationToken ct) =>
        {
            if (await FormAccess.ResolveAsync(db, ctx, authenticated: true) is not { } caller || await ViewAsync(db, reviewId, caller, ct) is not { } view) return Results.NotFound();
            // Only a file in a field that this reviewer sees now.
            return view.Fields.Concat(view.Lines.SelectMany(l => l)).Any(f => AttachmentId(f.Value) == attachmentId)
                ? await FormEndpoints.DownloadAsync(db, ctx, attachmentId, ct) : Results.NotFound();
        });

        app.MapGet("/api/_admin/actions/{apid}/runs/{runId}/reviews", async (AppDbContext db, string apid, string runId, CancellationToken ct) =>
            Results.Ok(await (from r in db.Reviews.AsNoTracking()
                              join u in db.UserAccounts on r.AssigneeId equals u.Id into accounts
                              from u in accounts.DefaultIfEmpty()
                              where r.ActionId == apid && r.RunId == runId
                              orderby r.CreatedAt
                              select new { r.Id, r.StepId, r.Status, r.Reason, Reviewer = u == null ? "" : u.Username, r.AssigneeId, r.CreatedAt, r.DueAt, r.ExpiresAt, r.DecidedAt }).ToListAsync(ct)));

        app.MapPost("/api/_admin/reviews/{id}/assign", async (AppDbContext db, HttpContext ctx, string id, Assignment body, CancellationToken ct) =>
        {
            var result = await Reviews.ReassignAsync(db, id, body.AccountId, AdminAuth.UserIdFor(ctx), ct);
            if (result.Status == 404) return Results.NotFound();
            if (result.Review == null) return Results.Conflict(new { errors = new[] { result.Problem } });
            AuditLogMiddleware.Note(ctx, $"Review {id} assigned to account {body.AccountId}");
            return Results.Ok(new { result.Review.Id });
        });
    }

    private static string Caller(HttpContext ctx) => (string)ctx.Items[AdminAuth.ResolvedKey]!;

    private static IQueryable<Item> Items(AppDbContext db, IQueryable<RequestReview> reviews) =>
        from r in reviews.AsNoTracking()
        join a in db.Actions on r.ActionId equals a.Id
        select new Item(r.Id, r.Title, a.Name, r.Status, r.Reason, r.CreatedAt, r.DueAt, r.RemindAt, r.DecidedAt, r.TableId, r.RecordId);

    private static async Task<IReadOnlyList<Item>> AssignedAsync(AppDbContext db, string user, CancellationToken ct) =>
        await Items(db, db.Reviews.Where(r => r.AssigneeId == user && r.Status != ReviewStatus.Reassigned && r.Status != ReviewStatus.Superseded)
            .OrderBy(r => r.Status == ReviewStatus.Pending ? 0 : 1).ThenBy(r => r.Status == ReviewStatus.Pending ? r.DueAt : default).ThenByDescending(r => r.DecidedAt).Take(100)).ToListAsync(ct);

    private static async Task<IReadOnlyList<Item>> RequestedAsync(AppDbContext db, string user, CancellationToken ct) =>
        await Items(db, db.Reviews.Where(r => r.RequesterId == user && r.Status != ReviewStatus.Reassigned && r.Status != ReviewStatus.Superseded)
            .OrderByDescending(r => r.CreatedAt).Take(100)).ToListAsync(ct);

    // Null without any review, so that the header shows the link only to people who need it.
    internal static async Task<int?> CountAsync(AppDbContext db, string user, CancellationToken ct) =>
        !await db.Reviews.AnyAsync(r => r.AssigneeId == user || r.RequesterId == user, ct) ? null
            : await db.Reviews.CountAsync(r => r.AssigneeId == user && r.Status == ReviewStatus.Pending || r.RequesterId == user && r.Status == ReviewStatus.Returned, ct);

    internal static string? AttachmentId(JsonNode? value) =>
        value is JsonValue v && v.TryGetValue<string>(out var path) && path.StartsWith("/api/forms/", StringComparison.Ordinal) && path.Split('/') is [.., "attachments", var id] ? id : null;

    private static async Task<View?> ViewAsync(AppDbContext db, string id, AccessCaller caller, CancellationToken ct)
    {
        if (await db.Reviews.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id && r.AssigneeId == caller.Id && r.Status != ReviewStatus.Reassigned, ct) is not { } review ||
            review.Scope != null && review.Scope != caller.Scope ||
            await db.Actions.AsNoTracking().SingleOrDefaultAsync(a => a.Id == review.ActionId, ct) is not { } action ||
            await db.PendingActionRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == review.RunId, ct) is not { } run ||
            (await ActionEngine.PinnedAsync(db, run, ct))?.All().FirstOrDefault(s => s.Id == review.StepId) is not { Show: { } show }) return null;
        var content = await Reviews.ReadAsync(db, review.TableId, review.RecordId, review.LinesTableId, ct);
        // Later content belongs to another review, or to nobody yet.
        if (content?.Digest != review.Digest) return new(review, action.Name, false, [], [], []);

        var settings = await db.SettingsAsync();
        var fields = show.Select(n => content.Table.Fields.Find(f => f.Name == n)).OfType<FieldDefinition>().Where(f => !FieldTypes.Of(f).Secret).ToList();
        var record = await RecordAccess.RedactAsync(db, content.Table, content.Table.Fields, caller, [content.Record], ct);
        var shown = await ShowAsync(db, review, fields, record, settings, caller, ct);
        IReadOnlyList<FieldDefinition> columns = [];
        IReadOnlyList<IReadOnlyList<Shown>> lines = [];
        if (content.LinesTable is { } table)
        {
            var parent = Reviews.ParentField(table, review.TableId);
            columns = [.. table.Fields.Where(f => f != parent && FormPlan.Readable(f)).OrderBy(f => f.Position)];
            lines = await ShowAsync(db, review, columns, await RecordAccess.RedactAsync(db, table, table.Fields, caller, content.Lines, ct), settings, caller, ct);
        }
        return new(review, action.Name, true, shown[0], [.. columns.Select(Label)], lines);
    }

    private static string Label(FieldDefinition field) => field.Label.Length > 0 ? field.Label : field.Name;

    private static async Task<IReadOnlyList<IReadOnlyList<Shown>>> ShowAsync(AppDbContext db, RequestReview review, IReadOnlyList<FieldDefinition> fields,
        IReadOnlyList<Record> records, AppSettings? settings, AccessCaller caller, CancellationToken ct)
    {
        var rows = records.Select(r => JsonNode.Parse(r.JsonData) as JsonObject ?? []).ToList();
        var labels = new Dictionary<string, string>();
        foreach (var field in fields.Where(f => FieldValidation.NormalizeType(f.DataType) == "reference"))
        {
            if (await db.Tables.AsNoTracking().Include(t => t.Fields).SingleOrDefaultAsync(t => t.Id == FieldValidation.RefTableId(field.OptionsJson), ct) is not { } target) continue;
            var readable = target.Fields.Where(f => FormPlan.Readable(f) && string.IsNullOrWhiteSpace(f.ReadRule)).OrderBy(f => f.Position).ToList();
            if ((readable.Find(f => f.IsIdentifier) ?? readable.FirstOrDefault()) is not { } label) continue;
            var ids = rows.Select(r => Html.DisplayValue(r[field.Name])).Distinct().ToArray();
            foreach (var linked in await db.Records.AsNoTracking().Where(r => r.TableId == target.Id && ids.Contains(r.Id)).ToListAsync(ct))
                if (await RecordAccess.AllowsAsync(db, target, target.Fields, Permission.Read, caller, linked.Id))
                    labels[linked.Id] = Html.DisplayValue((JsonNode.Parse(linked.JsonData) as JsonObject)?[label.Name]);
        }
        var files = rows.SelectMany(r => fields.Select(f => AttachmentId(r[f.Name]))).OfType<string>().Distinct().ToArray();
        var names = await db.FormAttachments.AsNoTracking().Where(a => files.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);

        string Text(FieldDefinition field, JsonNode? value)
        {
            var text = Html.DisplayValue(value);
            if (text.Length == 0) return "-";
            if (AttachmentId(value) is { } file) return $"<a href=\"/api/portal/reviews/{review.Id}/files/{Html.Text(file)}\">{Html.Text(names.GetValueOrDefault(file) ?? "File")}</a>";
            return FieldValidation.NormalizeType(field.DataType) switch
            {
                "currency" when FieldValidation.TryNumber(value, out var amount) =>
                    $"<span data-money=\"{amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" data-currency=\"{Html.Text(field.Currency is { Length: > 0 } code ? code : settings?.Currency ?? "EUR")}\">{Html.Num(amount, field.Scale ?? 2)}</span>",
                "boolean" => text == "true" ? "Yes" : "No",
                "file" when text.StartsWith("/uploads/", StringComparison.Ordinal) => $"<a href=\"{Html.Text(text)}\">File</a>",
                "reference" => Html.Text(labels.GetValueOrDefault(text) is { Length: > 0 } label ? label : "Record"),
                _ => Html.Text(text)
            };
        }
        return [.. rows.Select(r => (IReadOnlyList<Shown>)[.. fields.Select(f => new Shown(f, r[f.Name]?.DeepClone(), Text(f, r[f.Name])))])];
    }

    private static readonly FrozenDictionary<string, string> Statuses = new Dictionary<string, string>
    {
        [ReviewStatus.Pending] = "Waiting for a decision",
        [ReviewStatus.Approved] = "Approved",
        [ReviewStatus.Rejected] = "Rejected",
        [ReviewStatus.Returned] = "Returned for correction",
        [ReviewStatus.Expired] = "Expired",
        [ReviewStatus.Superseded] = "Changed"
    }.ToFrozenDictionary();

    private static string Status(string status) => $"<span class=\"portal-status\" data-status=\"{status}\">{Statuses[status]}</span>";

    private static async Task<IResult> InboxPageAsync(AppDbContext db, HttpContext ctx, string user, CancellationToken ct)
    {
        var zone = await FragmentEndpoints.ZoneAsync(db);
        var now = DateTime.UtcNow;
        var assigned = await AssignedAsync(db, user, ct);
        var requested = await RequestedAsync(db, user, ct);
        var body = new StringBuilder("<h1>Requests</h1>");

        void Section(string title, string empty, IEnumerable<Item> items, Func<Item, string> render)
        {
            var rows = string.Concat(items.Select(i => $"<li>{render(i)}</li>"));
            if (rows.Length == 0 && empty.Length == 0) return;
            body.Append($"<section class=\"portal-reviews\"><h2>{title}</h2>").Append(rows.Length == 0 ? $"<p>{empty}</p>" : $"<ul>{rows}</ul>").Append("</section>");
        }
        static string Head(Item i, string title) => $"<div>{title}<span>{Html.Text(i.Process)}</span></div>";
        static string Link(Item i) => $"<a href=\"{Inbox}/{i.Id}\">{Html.Text(i.Title)}</a>";
        static string Reason(Item i) => i.Reason.Length == 0 ? "" : $"<p>{Html.Text(i.Reason)}</p>";

        Section("To review", "Nothing waits for your decision.", assigned.Where(i => i.Status == ReviewStatus.Pending), i =>
            Head(i, Link(i)) + (i.DueAt < now ? $"<span class=\"portal-status\" data-status=\"rejected\">Due since {Html.When(i.DueAt, zone)}</span>"
                : $"<span class=\"portal-status\">{(i.RemindAt < now ? "Reminder: due" : "Due")} {Html.When(i.DueAt, zone)}</span>"));

        var links = new Dictionary<string, string?>();
        foreach (var table in requested.Where(i => i.Status == ReviewStatus.Returned).Select(i => i.TableId).Distinct()) links[table] = await EditorAsync(db, user, table, ct);
        Section("My requests", "", requested, i => Head(i, $"<strong>{Html.Text(i.Title)}</strong>") + Status(i.Status) + Reason(i) +
            (i.Status == ReviewStatus.Returned && links[i.TableId] is { } editor ? $"<a class=\"portal-button\" href=\"{editor}?record={i.RecordId}\">Correct request</a>" : ""));
        Section("Decided by me", "", assigned.Where(i => i.Status != ReviewStatus.Pending), i => Head(i, Link(i)) + Status(i.Status) + Reason(i));
        return PortalEndpoints.Page(ctx, "Requests", new(), null, "", body.ToString(), reviews: 0);
    }

    // The screen on which this person can edit a record of the table.
    private static async Task<string?> EditorAsync(AppDbContext db, string user, string tableId, CancellationToken ct)
    {
        foreach (var app in await db.PortalMembers.Where(m => m.UserId == user).Select(m => m.AppId).ToListAsync(ct))
        {
            if (await db.PortalApps.AsNoTracking().SingleOrDefaultAsync(a => a.Id == app, ct) is not { ActiveReleaseId: { } release } ||
                await db.PortalReleases.AsNoTracking().SingleOrDefaultAsync(r => r.Id == release, ct) is not { } live) continue;
            foreach (var (screen, block) in PortalDocument.Read(live.DocumentJson).Placements().Where(p => p.Block.Allows(FormActions.Update)))
                if (await PortalAccess.OpenAsync(db, app, screen.Id, user, ct) != null &&
                    (await PortalAccess.SourceAsync(db, block.Form!, block.Release!, ct))?.TableId == tableId) return $"/portal/{app}/{screen.Id}";
        }
        return null;
    }

    private static IResult DetailPage(HttpContext ctx, View view, TimeZoneInfo zone)
    {
        var review = view.Review;
        var body = new StringBuilder($"<a class=\"portal-back\" href=\"{Inbox}\">Back to Requests</a><h1>{Html.Text(review.Title)}</h1>");
        body.Append("<section class=\"portal-review\">");
        body.Append($"<p class=\"portal-review-state\">{Html.Text(view.Process)} {Status(review.Status)}</p>");
        if (review.Reason.Length > 0) body.Append($"<p>{Html.Text(review.Reason)}</p>");
        if (!view.Current) body.Append("<p>This request changed or was removed after it was sent to you. A changed request comes back as a new review.</p>");
        else
        {
            body.Append("<dl>").AppendJoin("", view.Fields.Select(f => $"<div><dt>{Html.Text(Label(f.Field))}</dt><dd>{f.Html}</dd></div>")).Append("</dl>");
            if (view.Lines.Count > 0)
                body.Append("<div class=\"portal-scroll\" tabindex=\"0\" role=\"region\" aria-label=\"Lines\"><table><thead><tr>").AppendJoin("", view.Columns.Select(c => $"<th scope=\"col\">{Html.Text(c)}</th>"))
                    .Append("</tr></thead><tbody>").AppendJoin("", view.Lines.Select(l => $"<tr>{string.Concat(l.Select(c => $"<td>{c.Html}</td>"))}</tr>")).Append("</tbody></table></div>");
            if (review.Status == ReviewStatus.Pending)
                body.Append($"""
                    <form data-review="{review.Id}" data-tag="{Html.Text(Reviews.ETag(review).ToString())}">
                    <p>Decide before {Html.When(review.ExpiresAt, zone)}.</p>
                    <label for="reason">Reason</label>
                    <textarea id="reason" rows="3" maxlength="{Reviews.MaxReason}" aria-describedby="reason-help"></textarea>
                    <p id="reason-help">Required when you return or reject the request. The requester sees it.</p>
                    <div class="portal-actions"><button class="portal-button" value="approved">Approve</button><button value="returned">Return</button><button value="rejected">Reject</button></div>
                    <p role="status" aria-live="polite"></p>
                    </form>
                    """);
        }
        return PortalEndpoints.Page(ctx, review.Title, new(), null, "", body.Append("</section>").ToString(), reviews: 0);
    }
}
