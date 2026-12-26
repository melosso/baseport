using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

public static class FormDraftEndpoints
{
    internal sealed record CreateDraft(string TableId, string? Title, string? Kind, FormDocument? Document);

    public static void MapFormDraftEndpoints(this WebApplication app)
    {
        var forms = app.MapGroup("/api/_admin/forms");

        forms.MapPost("/drafts", async (AppDbContext db, HttpContext ctx, CreateDraft body, CancellationToken ct) =>
        {
            if (body.Kind is not (null or FormKinds.Form or FormKinds.List))
                return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Choose form or list.");
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == body.TableId, ct);
            if (table is null) return Results.NotFound();
            var kind = body.Kind ?? FormKinds.Form;
            var document = body.Document ?? FormDocument.Generate(table, kind, body.Title?.Trim() ?? table.Name);
            if (!document.IsWellFormed(kind)) return InvalidDocument(ctx);
            var (form, review) = await AddDraftAsync(db, ctx, table, kind, document, ct);
            await db.SaveChangesAsync(ct);
            return await EditorAsync(db, ctx, form, review, 0, ct, StatusCodes.Status201Created);
        });

        forms.MapGet("/{fpid}/draft", async (AppDbContext db, HttpContext ctx, string fpid, CancellationToken ct) =>
        {
            var form = await db.FormConfigs.FindAsync([fpid], ct);
            if (form is null) return Results.NotFound();
            var table = await db.Tables.Include(t => t.Fields).FirstAsync(t => t.Id == form.TableId, ct);
            var document = FormDocument.Current(form);
            if (!document.IsWellFormed(form.Kind)) return InvalidDocument(ctx);
            return await EditorAsync(db, ctx, form, await CheckAsync(db, form, table, document, ct), await LastVersionAsync(db, form.Id, ct), ct);
        });

        forms.MapPut("/{fpid}/draft", async (AppDbContext db, HttpContext ctx, string fpid, FormDocument document, bool? rebind, CancellationToken ct) =>
        {
            var form = await db.FormConfigs.FindAsync([fpid], ct);
            if (form is null) return Results.NotFound();
            if (CheckRevision(ctx, form) is { } refusal) return refusal;
            if (!document.IsWellFormed(form.Kind)) return InvalidDocument(ctx);
            var prior = rebind == true ? null : FormDocument.Current(form);
            return await SaveDraftAsync(db, ctx, form, document with { Contract = prior?.Contract, NeedsReview = prior?.NeedsReview == true, Distribution = document.Distribution ?? FormDocument.Current(form).Distribution }, ct);
        });

        forms.MapPost("/{fpid}/preview", async (AppDbContext db, HttpContext ctx, string fpid, FormDocument document, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var form = await db.FormConfigs.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fpid, ct);
            if (form is null) return Results.NotFound();
            if (!document.IsWellFormed(form.Kind)) return InvalidDocument(ctx);
            var prior = FormDocument.Current(form);
            document = document with { Contract = prior.Contract, NeedsReview = prior.NeedsReview };
            var table = await db.Tables.AsNoTracking().Include(t => t.Fields).FirstAsync(t => t.Id == form.TableId, ct);
            var review = await CheckAsync(db, form, table, document, ct);
            if (review.Diagnostics.Count != 0) return InvalidReview(ctx, review);
            document = review.Document;

            var candidate = document.Candidate(form);
            if (FormPlan.Read(candidate.LayoutJson) is not { } plan)
                return ApiProblems.Write(ctx, ApiProblem.Unprocessable, "Check the form layout.");
            if (candidate.Kind == FormKinds.Form && plan.ConfigureFields(table, apply: true) is { } issue)
                return ApiProblems.Write(ctx, ApiProblem.Unprocessable, issue.Message);
            // A preview has no public submission target.
            candidate.Id = "";
            candidate.PublishedRevision = "";
            return await FormEndpoints.RenderSchemaAsync(db, candidate, table, table.Fields.ToList(), plan, ct);
        });

        forms.MapPost("/{fpid}/publish", async (AppDbContext db, HttpContext ctx, string fpid, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var form = await db.FormConfigs.FindAsync([fpid], ct);
            if (form is null) return Results.NotFound();
            if (CheckRevision(ctx, form) is { } refusal) return refusal;
            var table = await db.Tables.Include(t => t.Fields).FirstAsync(t => t.Id == form.TableId, ct);
            var document = FormDocument.Current(form);
            if (!document.IsWellFormed(form.Kind)) return InvalidDocument(ctx);
            var review = await CheckAsync(db, form, table, document, ct);
            if (review.Diagnostics.Count != 0) return InvalidReview(ctx, review);
            document = review.Document;
            if (ctx.Request.Headers.TryGetValue("X-Form-Review", out var reviewed) &&
                reviewed.ToString() != ActionRunner.Hash(review.Proposed.Json()))
                return ApiProblems.Write(ctx, ApiProblem.PreconditionFailed, "The form contract changed. Reload and review it again.");
            document.ApplyTo(form);
            form.Release(true);
            form.DraftJson = null;
            if (await SaveRevisionAsync(db, form, ctx, true, ct) is { } conflict) return conflict;
            await tx.CommitAsync(ct);
            return await EditorAsync(db, ctx, form, review, await LastVersionAsync(db, form.Id, ct), ct);
        });

        forms.MapPost("/{fpid}/approvals", async (AppDbContext db, HttpContext ctx, string fpid, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var (form, review, problem) = await LoadForReviewAsync(db, ctx, fpid, ct);
            if (problem != null) return problem;
            if (review!.Diagnostics.Count != 0) return InvalidReview(ctx, review);
            if (ctx.Request.Headers.TryGetValue("X-Form-Review", out var reviewed) && reviewed.ToString() != ActionRunner.Hash(review.Proposed.Json()))
                return ApiProblems.Write(ctx, ApiProblem.PreconditionFailed, "The form contract changed. Reload and review it again.");
            if (await FormApprovals.RequestAsync(db, ctx, form!, review, ct) is { } refusal) return refusal;
            await tx.CommitAsync(ct);
            return await EditorAsync(db, ctx, form!, review, await LastVersionAsync(db, fpid, ct), ct);
        });

        foreach (var (path, status) in new[]
        {
            ("approve", FormApprovalStatus.Approved), ("reject", FormApprovalStatus.Rejected), ("withdraw", FormApprovalStatus.Withdrawn)
        })
            forms.MapPost("/{fpid}/approvals/{approvalId}/" + path, async (AppDbContext db, HttpContext ctx, string fpid, string approvalId,
                FormApprovals.Note? note, CancellationToken ct) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var (form, review, problem) = await LoadForReviewAsync(db, ctx, fpid, ct);
                if (problem != null) return problem;
                var refusal = await FormApprovals.DecideAsync(db, ctx, form!, review!, approvalId, status, note?.Reason, ct);
                await tx.CommitAsync(ct);
                return refusal ?? await EditorAsync(db, ctx, form!, review!, await LastVersionAsync(db, fpid, ct), ct);
            });

        forms.MapGet("/{fpid}/approvals", async (AppDbContext db, HttpContext ctx, string fpid, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var rows = await db.FormApprovals.AsNoTracking().Where(a => a.FormId == fpid).OrderByDescending(a => a.RequestedAt).Take(50)
                .Select(a => new { a.Id, a.Status, a.RequestedBy, a.RequestedAt, a.DecidedBy, a.DecidedAt, a.Reason }).ToListAsync(ct);
            return Results.Ok(new { rows });
        });

        forms.MapPost("/{fpid}/unpublish", async (AppDbContext db, HttpContext ctx, string fpid, CancellationToken ct) =>
        {
            var form = await db.FormConfigs.FindAsync([fpid], ct);
            if (form is null) return Results.NotFound();
            if (CheckRevision(ctx, form) is { } refusal) return refusal;
            form.Release(false);
            if (await SaveRevisionAsync(db, form, ctx, true, ct) is { } conflict) return conflict;
            return Results.Ok(new { form.Id, IsPublished = false });
        });

        forms.MapGet("/{fpid}/releases", async (AppDbContext db, HttpContext ctx, string fpid, int? page, int? pageSize, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var query = db.FormReleases.Where(r => r.FormId == fpid);
            var total = await query.CountAsync(ct);
            if (total == 0 && !await db.FormConfigs.AnyAsync(f => f.Id == fpid, ct)) return Results.NotFound();
            var size = Math.Clamp(pageSize ?? 25, 1, 100);
            var current = Math.Clamp(page ?? 1, 1, int.MaxValue / size);
            var rows = await query.OrderByDescending(r => r.Version).Skip((current - 1) * size).Take(size)
                .Select(r => new
                {
                    r.Id,
                    r.Version,
                    r.PublishedRevision,
                    r.PublishedAt,
                    r.AuthorId,
                    r.PublisherId,
                    r.Summary,
                    SubmissionCount = db.SubmissionReceipts.Count(s => s.FormId == fpid && s.ResultTag == null && s.PublishedRevision == r.PublishedRevision)
                }).ToListAsync(ct);
            return Results.Ok(new { rows, total, page = current, pageSize = size, totalPages = Math.Max(1, (int)Math.Ceiling((double)total / size)) });
        });

        forms.MapGet("/{fpid}/releases/{releaseId}", async (AppDbContext db, HttpContext ctx, string fpid, string releaseId, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var release = await ReleaseAsync(db, fpid, releaseId, ct);
            if (release is null) return Results.NotFound();
            var count = await db.SubmissionReceipts.CountAsync(s => s.FormId == fpid && s.ResultTag == null && s.PublishedRevision == release.PublishedRevision, ct);
            return Results.Ok(new
            {
                release.Id,
                release.FormId,
                release.TableId,
                release.Kind,
                release.Version,
                release.PublishedRevision,
                release.PublishedAt,
                release.AuthorId,
                release.PublisherId,
                release.Summary,
                SubmissionCount = count,
                Contract = FormContract.Read(release.ContractJson),
                Document = JsonElement.Parse(release.DocumentJson)
            });
        });

        forms.MapPost("/{fpid}/releases/{releaseId}/restore", async (AppDbContext db, HttpContext ctx, string fpid,
            string releaseId, bool? replaceDraft, CancellationToken ct) =>
        {
            var form = await db.FormConfigs.FindAsync([fpid], ct);
            if (form is null) return Results.NotFound();
            if (CheckRevision(ctx, form) is { } refusal) return refusal;
            var release = await ReleaseAsync(db, fpid, releaseId, ct);
            if (release is null || release.TableId != form.TableId || release.Kind != form.Kind) return Results.NotFound();
            if (form.DraftJson is not null && replaceDraft != true)
                return ApiProblems.Write(ctx, ApiProblem.Conflict, "Confirm replacing the existing draft with replaceDraft=true.");
            var document = JsonSerializer.Deserialize<FormDocument>(release.DocumentJson, JsonSerializerOptions.Web)!;
            if (!document.IsWellFormed(form.Kind)) return InvalidDocument(ctx);
            return await SaveDraftAsync(db, ctx, form, document with
            {
                Contract = FormContract.Read(release.ContractJson),
                NeedsReview = release.ContractJson == null,
                Distribution = FormDocument.Current(form).Distribution
            }, ct);
        });
    }

    internal static async Task<(FormConfig Form, FormReview Review)> AddDraftAsync(AppDbContext db, HttpContext ctx, TableDefinition table,
        string kind, FormDocument document, CancellationToken ct, string distribution = FormDistribution.Standalone)
    {
        var now = DateTime.UtcNow;
        var form = new FormConfig
        {
            Id = Ids.NewShortId(12),
            TableId = table.Id,
            Kind = kind,
            Title = document.Title.Trim(),
            IsPublished = false,
            Distribution = document.Distribution ?? distribution,
            DraftAuthorId = AdminAuth.UserIdFor(ctx),
            CreatedAt = now,
            UpdatedAt = now
        };
        var review = await CheckAsync(db, form, table, document with { Contract = null, NeedsReview = false }, ct);
        form.DraftJson = JsonSerializer.Serialize(review.Document, JsonSerializerOptions.Web);
        db.FormConfigs.Add(form);
        return (form, review);
    }

    private static async Task<(FormConfig? Form, FormReview? Review, IResult? Problem)> LoadForReviewAsync(
        AppDbContext db, HttpContext ctx, string id, CancellationToken ct)
    {
        var form = await db.FormConfigs.FindAsync([id], ct);
        if (form is null) return (null, null, Results.NotFound());
        if (CheckRevision(ctx, form) is { } stale) return (null, null, stale);
        var document = FormDocument.Current(form);
        if (!document.IsWellFormed(form.Kind)) return (null, null, InvalidDocument(ctx));
        var table = await db.Tables.Include(t => t.Fields).FirstAsync(t => t.Id == form.TableId, ct);
        return (form, await CheckAsync(db, form, table, document, ct), null);
    }

    private static Task<FormRelease?> ReleaseAsync(AppDbContext db, string formId, string releaseId, CancellationToken ct) =>
        db.FormReleases.AsNoTracking().SingleOrDefaultAsync(r => r.FormId == formId && r.Id == releaseId, ct);

    private static async Task<IResult> SaveDraftAsync(AppDbContext db, HttpContext ctx, FormConfig form, FormDocument document, CancellationToken ct)
    {
        var table = await db.Tables.Include(t => t.Fields).FirstAsync(t => t.Id == form.TableId, ct);
        var review = await CheckAsync(db, form, table, document, ct);
        document = review.Document;
        form.DraftJson = JsonSerializer.Serialize(document, JsonSerializerOptions.Web);
        form.DraftAuthorId = AdminAuth.UserIdFor(ctx);
        if (!form.IsReleased) form.Title = document.Title.Trim();
        if (await SaveRevisionAsync(db, form, ctx, false, ct) is { } conflict) return conflict;
        return await EditorAsync(db, ctx, form, review, await LastVersionAsync(db, form.Id, ct), ct);
    }

    private static async Task<int> LastVersionAsync(AppDbContext db, string id, CancellationToken ct) =>
        await db.FormReleases.Where(r => r.FormId == id).MaxAsync(r => (int?)r.Version, ct) ?? 0;

    private static async Task RecordReleaseAsync(AppDbContext db, FormConfig form, HttpContext ctx, CancellationToken ct)
    {
        var previous = await LastVersionAsync(db, form.Id, ct);
        var publisher = AdminAuth.UserIdFor(ctx);
        var release = new FormRelease
        {
            FormId = form.Id,
            TableId = form.TableId,
            Kind = form.Kind,
            Version = previous + 1,
            PublishedRevision = form.PublishedRevision,
            PublishedAt = form.UpdatedAt,
            PublisherId = publisher,
            AuthorId = form.DraftAuthorId,
            Summary = previous == 0 ? "Initial publication" : ChangeSummary(db, form),
            ContractJson = form.ContractJson,
            DocumentJson = JsonSerializer.Serialize(FormDocument.Current(form) with { Contract = null }, JsonSerializerOptions.Web)
        };
        form.DraftAuthorId = null;
        db.FormReleases.Add(release);
        db.AuditLogs.Add(new AuditLog
        {
            Id = Ids.NewShortId(12),
            CreatedAt = form.UpdatedAt,
            UserId = publisher ?? "",
            Method = ctx.Request.Method,
            Path = ctx.Request.Path.Value ?? "",
            Status = StatusCodes.Status200OK,
            ClientIp = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            Message = $"Published form {form.Id} version {release.Version} ({release.Id})."
        });
    }

    private static string ChangeSummary(AppDbContext db, FormConfig form)
    {
        var before = db.Entry(form).OriginalValues;
        var changes = new List<string>();
        if (before.GetValue<string>(nameof(form.Title)) != form.Title) changes.Add("title");
        if (before.GetValue<string>(nameof(form.Description)) != form.Description) changes.Add("description");
        if (before.GetValue<string>(nameof(form.LayoutJson)) != form.LayoutJson) changes.Add("layout");
        if (before.GetValue<string>(nameof(form.ConfigJson)) != form.ConfigJson) changes.Add("settings");
        if (before.GetValue<string>(nameof(form.Actions)) != form.Actions) changes.Add("actions");
        if (before.GetValue<bool>(nameof(form.IsReadOnly)) != form.IsReadOnly) changes.Add("read-only access");
        if (before.GetValue<string>(nameof(form.Distribution)) != form.Distribution) changes.Add("availability");
        if (FormContract.Read(form.ContractJson) is { } contract)
            changes.AddRange(contract.Changes(FormContract.Read(before.GetValue<string?>(nameof(form.ContractJson)))).Except(changes));
        return changes.Count == 0 ? "Republished" : "Changed " + string.Join(", ", changes);
    }

    internal static IResult InvalidDocument(HttpContext ctx) =>
        ApiProblems.Write(ctx, ApiProblem.BadRequest, "Expected a version 1 document with a layout, settings and valid actions.");

    internal static async Task<FormReview> CheckAsync(
        AppDbContext db, FormConfig form, TableDefinition table, FormDocument document, CancellationToken ct)
    {
        var review = await FormReview.ResolveAsync(db, form, table, document, ct);
        var issues = review.Diagnostics.ToList();
        if (document.NeedsReview)
            issues.Add(new("bindings.review", form.Id, "contract", "This version predates stable bindings. Review the proposed fields and save with rebind=true."));
        if (FormAccess.DropsAudience(form, document.Config.GetRawText()))
            issues.Add(new("audience.required", form.Id, "config.audience", FormAccess.AudienceRequired));
        if ((document.Distribution ?? form.Distribution) != FormDistribution.Standalone &&
            (!document.Config.TryGetProperty("audience", out var audience) || audience.ToString() != "authenticated"))
            issues.Add(new("distribution.audience", form.Id, "config.audience", "A form that is only available in apps requires sign-in."));
        if (table.IsProxy && document.Config.TryGetProperty(FormSubmission.HourlyLimit, out _))
            issues.Add(new("limit.proxy", form.Id, "config.hourlyLimit", "Remove the hourly limit. A proxy table does not count submissions."));
        issues.AddRange(await FormEndpoints.ValidateDefinitionAsync(db, review.Document.Candidate(form), table, ct));
        return review with { Diagnostics = issues };
    }

    internal static IResult InvalidReview(HttpContext ctx, FormReview review, bool legacy = false)
    {
        var errors = review.Diagnostics.Select(d => d.Message).ToArray();
        return ApiProblems.Write(ctx, legacy ? ApiProblem.BadRequest : ApiProblem.Unprocessable, errors[0], errors,
            extensions: new Dictionary<string, object?> { ["diagnostics"] = review.Diagnostics });
    }

    private static async Task<IResult> EditorAsync(AppDbContext db, HttpContext ctx, FormConfig form, FormReview review, int latestVersion,
        CancellationToken ct, int status = 200)
    {
        var live = FormContract.Read(form.ContractJson);
        SetHeaders(ctx, form);
        return Results.Json(new
        {
            form.Id,
            form.TableId,
            form.Kind,
            IsPublished = form.IsReleased,
            form.Distribution,
            HasDraft = form.DraftJson is not null,
            form.PublishedRevision,
            latestVersion,
            ReviewHash = ActionRunner.Hash(review.Proposed.Json()),
            review.Document,
            review.Diagnostics,
            Forms = await RelatedForm.UsedByAsync(db, form.Id, ct),
            Apps = await PortalAccess.UsedByAsync(db, form.Id, ct),
            Approval = await FormApprovals.ViewAsync(db, ctx, form, review, ct),
            Comparison = new
            {
                Changes = review.Document.Distribution is { } next && next != form.Distribution
                ? review.Proposed.Changes(live).Append("availability") : review.Proposed.Changes(live),
                Previous = live,
                review.Proposed
            }
        }, statusCode: status);
    }

    private static string Tag(FormConfig form) => $"\"{form.Id}-{form.EditRevision}\"";

    internal static void SetHeaders(HttpContext ctx, FormConfig form)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers.ETag = Tag(form);
    }

    internal static IResult? CheckRevision(HttpContext ctx, FormConfig form)
    {
        if (ctx.Request.Headers.IfMatch.Count == 0)
            return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Send the editor ETag in If-Match.");
        return ctx.Request.Headers.IfMatch.ToString() == Tag(form) ? null : Stale(ctx);
    }

    internal static IResult Stale(HttpContext ctx) =>
        ApiProblems.Write(ctx, ApiProblem.PreconditionFailed, "This form changed in another editor. Reload it before saving.");

    internal static async Task<IResult?> SaveRevisionAsync(
        AppDbContext db, FormConfig form, HttpContext ctx, bool publicationChanged, CancellationToken ct)
    {
        if (await FormApprovals.CheckReleaseAsync(db, ctx, form, publicationChanged && form.IsReleased, ct) is { } refused) return refused;
        form.UpdatedAt = DateTime.UtcNow;
        form.EditRevision = Ids.NewShortId(12);
        if (publicationChanged) form.PublishedRevision = Ids.NewShortId(12);
        if (publicationChanged && form.IsReleased) await RecordReleaseAsync(db, form, ctx, ct);
        await using var tx = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(ct) : null;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Stale(ctx); }
        if (publicationChanged && !form.IsReleased)
            await db.FormReleases.Where(r => r.FormId == form.Id && r.RevokedAt == null)
                .ExecuteUpdateAsync(r => r.SetProperty(x => x.RevokedAt, form.UpdatedAt), ct);
        if (tx != null) await tx.CommitAsync(ct);
        SetHeaders(ctx, form);
        return null;
    }
}
