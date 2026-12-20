using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

public static class PortalAdminEndpoints
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record CreateApp(string Title, string? TableId = null, string? OwnerField = null);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record Grant(IReadOnlyList<string> Screens);

    public static void MapPortalAdminEndpoints(this WebApplication app)
    {
        var apps = app.MapGroup("/api/_admin/apps");

        apps.MapGet("", async (AppDbContext db, CancellationToken ct) => Results.Ok(await db.PortalApps.AsNoTracking().OrderBy(a => a.Title).Select(a => new
        {
            a.Id,
            a.Title,
            a.CreatedAt,
            a.UpdatedAt,
            IsPublished = a.ActiveReleaseId != null,
            Members = db.PortalMembers.Count(m => m.AppId == a.Id && db.UserAccounts.Any(u => u.Id == m.UserId))
        }).ToListAsync(ct)));

        // Every form version an app may use, newest first.
        apps.MapGet("/sources", async (AppDbContext db, CancellationToken ct) =>
        {
            var tables = await db.Tables.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
            var latest = await db.FormReleases.AsNoTracking().Where(r => r.RevokedAt == null && db.FormConfigs.Any(f => f.Id == r.FormId) &&
                    !db.FormReleases.Any(n => n.FormId == r.FormId && n.Version > r.Version))
                .Select(r => new { r.Id, r.FormId, r.Version }).ToListAsync(ct);
            var rows = new List<object>();
            foreach (var release in latest)
                if (await PortalAccess.SourceAsync(db, release.FormId, release.Id, ct) is { } source)
                    rows.Add(new
                    {
                        release.FormId,
                        ReleaseId = release.Id,
                        release.Version,
                        source.Form.Title,
                        source.Form.Kind,
                        source.TableId,
                        // The table of the containing form, when this form is saved with another one.
                        ParentTableId = await ParentTableAsync(db, source.Form, ct),
                        ParentField = RelatedForm.ParentOf(source.Form),
                        Subjects = PortalSubject.Choices(source).Select(f => new { f.Id, Label = f.Label.Length > 0 ? f.Label : f.Name, TableId = FieldValidation.RefTableId(f.OptionsJson) }),
                        Fields = FormPlan.Read(source.Form.LayoutJson)?.Bindings.Keys ?? [],
                        Table = tables.GetValueOrDefault(source.TableId),
                        source.Operations,
                        source.Problem
                    });
            return Results.Ok(new { rows });
        });

        apps.MapPost("", async (AppDbContext db, HttpContext ctx, CreateApp body, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var title = body.Title?.Trim() ?? "";
            IReadOnlyList<PortalScreen> screens = [new(Ids.NewShortId(12), "Home", true, [[new(Ids.NewShortId(12), PortalBlock.Heading, title)]])];
            if (body.TableId != null)
            {
                var table = await db.Tables.Include(t => t.Fields).SingleOrDefaultAsync(t => t.Id == body.TableId, ct);
                if (table == null || table.IsProxy) return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Choose a local table.");
                if (body.OwnerField != null && !table.Fields.Any(f => f.Name == body.OwnerField && f.Name != table.ScopeField && FieldValidation.NormalizeType(f.DataType) == "text"))
                    return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Choose a text field for the owner.");
                screens = await GenerateAsync(db, ctx, table, body.OwnerField, ct);
            }
            var document = new PortalDocument(1, title, new(), screens);
            if (document.ShapeProblem() is { } problem) return ApiProblems.Write(ctx, ApiProblem.BadRequest, problem);
            var created = new PortalApp { Title = title, DraftJson = document.Json() };
            db.PortalApps.Add(created);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return await EditorAsync(db, ctx, created, ct, StatusCodes.Status201Created);
        });

        apps.MapGet("/{appId}", async (AppDbContext db, HttpContext ctx, string appId, CancellationToken ct) =>
            await db.PortalApps.FindAsync([appId], ct) is { } found ? await EditorAsync(db, ctx, found, ct) : Results.NotFound());

        apps.MapPut("/{appId}/draft", async (AppDbContext db, HttpContext ctx, string appId, PortalDocument document, CancellationToken ct) =>
        {
            if (await db.PortalApps.FindAsync([appId], ct) is not { } found) return Results.NotFound();
            if (CheckRevision(ctx, found) is { } refusal) return refusal;
            return await SaveDraftAsync(db, ctx, found, document, ct);
        });

        // The canvas shows each selected form version with sample data. Nothing is read or written for a visitor.
        apps.MapGet("/sources/{formId}/{releaseId}", async (AppDbContext db, HttpContext ctx, string formId, string releaseId, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (await PortalAccess.SourceAsync(db, formId, releaseId, ct) is not { Problem: null, Form: { } form }) return Results.NotFound();
            var table = await db.Tables.AsNoTracking().Include(t => t.Fields).SingleAsync(t => t.Id == form.TableId, ct);
            if (FormPlan.Read(form.LayoutJson) is not { } plan || form.Kind == FormKinds.Form && plan.ConfigureFields(table, apply: true) != null) return Results.NotFound();
            return await FormEndpoints.RenderSchemaAsync(db, form, table, [.. table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id)], plan, ct);
        });

        apps.MapPost("/{appId}/publish", async (AppDbContext db, HttpContext ctx, string appId, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (await db.PortalApps.FindAsync([appId], ct) is not { } found) return Results.NotFound();
            if (CheckRevision(ctx, found) is { } refusal) return refusal;
            if (await db.SettingsAsync() is not { PublicAuthEnabled: true })
                return ApiProblems.Write(ctx, ApiProblem.Unprocessable, "Enable public authentication before publishing an app.");
            var document = PortalDocument.Read(found.DraftJson);
            var issues = await document.CheckAsync(db, ct);
            if (issues.Count > 0)
                return ApiProblems.Write(ctx, ApiProblem.Unprocessable, issues[0].Message, issues.Select(i => i.Message).ToArray(),
                    extensions: new Dictionary<string, object?> { ["issues"] = issues });
            var version = (await db.PortalReleases.Where(r => r.AppId == appId).MaxAsync(r => (int?)r.Version, ct) ?? 0) + 1;
            var release = new PortalRelease { AppId = appId, Version = version, DocumentJson = found.DraftJson, PublisherId = AdminAuth.UserIdFor(ctx) };
            db.PortalReleases.Add(release);
            foreach (var (_, block) in document.Placements())
                db.PortalPins.Add(new PortalPin { AppId = appId, ReleaseId = release.Id, PlacementId = block.Id, FormId = block.Form!, FormReleaseId = block.Release! });
            found.ActiveReleaseId = release.Id;
            AuditLogMiddleware.Note(ctx, $"Published app {appId} version {version}");
            if (await SaveAsync(db, ctx, found, ct) is { } conflict) return conflict;
            await tx.CommitAsync(ct);
            return await EditorAsync(db, ctx, found, ct);
        });

        apps.MapPost("/{appId}/unpublish", async (AppDbContext db, HttpContext ctx, string appId, CancellationToken ct) =>
        {
            if (await db.PortalApps.FindAsync([appId], ct) is not { } found) return Results.NotFound();
            if (CheckRevision(ctx, found) is { } refusal) return refusal;
            found.ActiveReleaseId = null;
            AuditLogMiddleware.Note(ctx, $"Withdrew app {appId}");
            return await SaveAsync(db, ctx, found, ct) ?? await EditorAsync(db, ctx, found, ct);
        });

        apps.MapGet("/{appId}/releases", async (AppDbContext db, string appId, int? page, CancellationToken ct) =>
        {
            const int size = 25;
            var query = db.PortalReleases.AsNoTracking().Where(r => r.AppId == appId);
            var total = await query.CountAsync(ct);
            var current = Math.Clamp(page ?? 1, 1, int.MaxValue / size);
            var rows = await query.OrderByDescending(r => r.Version).Skip((current - 1) * size).Take(size).Select(r => new
            {
                r.Id,
                r.Version,
                r.PublishedAt,
                Publisher = db.UserAccounts.Where(u => u.Id == r.PublisherId).Select(u => u.Username).FirstOrDefault()
            }).ToListAsync(ct);
            return Results.Ok(new { rows, total, page = current, pageSize = size });
        });

        apps.MapPost("/{appId}/releases/{releaseId}/restore", async (AppDbContext db, HttpContext ctx, string appId, string releaseId, CancellationToken ct) =>
        {
            if (await db.PortalApps.FindAsync([appId], ct) is not { } found) return Results.NotFound();
            if (CheckRevision(ctx, found) is { } refusal) return refusal;
            return await db.PortalReleases.AsNoTracking().SingleOrDefaultAsync(r => r.Id == releaseId && r.AppId == appId, ct) is { } release
                ? await SaveDraftAsync(db, ctx, found, PortalDocument.Read(release.DocumentJson), ct)
                : Results.NotFound();
        });

        apps.MapDelete("/{appId}", async (AppDbContext db, HttpContext ctx, string appId, bool? confirm, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (await db.PortalApps.FindAsync([appId], ct) is not { } found) return Results.NotFound();
            if (CheckRevision(ctx, found) is { } refusal) return refusal;
            if (confirm != true) return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Confirm deletion with confirm=true.");
            db.PortalApps.Remove(found);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Stale(ctx); }
            await db.PortalMembers.Where(m => m.AppId == appId).ExecuteDeleteAsync(ct);
            await db.PortalPins.Where(p => p.AppId == appId).ExecuteDeleteAsync(ct);
            await db.PortalReleases.Where(r => r.AppId == appId).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { deleted = appId });
        });

        apps.MapGet("/{appId}/members", async (AppDbContext db, string appId, int? page, CancellationToken ct) =>
        {
            const int size = 50;
            var query = db.PortalMembers.AsNoTracking().Where(m => m.AppId == appId)
                .Join(db.UserAccounts, m => m.UserId, u => u.Id, (m, u) => new { m.UserId, u.Username, u.Email, u.IsDisabled, m.ScreensJson });
            var total = await query.CountAsync(ct);
            var current = Math.Clamp(page ?? 1, 1, int.MaxValue / size);
            var rows = await query.OrderBy(m => m.Username).Skip((current - 1) * size).Take(size).ToListAsync(ct);
            return Results.Ok(new
            {
                rows = rows.Select(m => new { m.UserId, m.Username, m.Email, m.IsDisabled, Screens = JsonSerializer.Deserialize<string[]>(m.ScreensJson) }),
                total,
                page = current,
                pageSize = size
            });
        });

        // Grants take effect on the next request. They are not part of a release.
        apps.MapPut("/{appId}/members/{userId}", async (AppDbContext db, HttpContext ctx, string appId, string userId, Grant grant, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (await db.PortalApps.AsNoTracking().SingleOrDefaultAsync(a => a.Id == appId, ct) is not { } found ||
                !await db.UserAccounts.AnyAsync(u => u.Id == userId && !u.IsAnonymous, ct)) return Results.NotFound();
            var known = PortalDocument.Read(found.DraftJson).Screens.Select(s => s.Id).ToHashSet();
            if (found.ActiveReleaseId is { } active)
                known.UnionWith(PortalDocument.Read((await db.PortalReleases.AsNoTracking().SingleAsync(r => r.Id == active, ct)).DocumentJson).Screens.Select(s => s.Id));
            if (grant.Screens is not { Count: > 0 } || grant.Screens.Any(s => !known.Contains(s)))
                return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Choose at least one screen of this app.");
            var member = await db.PortalMembers.SingleOrDefaultAsync(m => m.AppId == appId && m.UserId == userId, ct);
            if (member == null) db.PortalMembers.Add(member = new PortalMember { AppId = appId, UserId = userId, ScreensJson = "" });
            member.ScreensJson = JsonSerializer.Serialize(grant.Screens.Distinct());
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { userId, grant.Screens });
        });

        apps.MapDelete("/{appId}/members/{userId}", async (AppDbContext db, string appId, string userId, CancellationToken ct) =>
            await db.PortalMembers.Where(m => m.AppId == appId && m.UserId == userId).ExecuteDeleteAsync(ct) == 0
                ? Results.NotFound() : Results.Ok(new { removed = userId }));
    }

    private static async Task<string?> ParentTableAsync(AppDbContext db, FormConfig form, CancellationToken ct) =>
        RelatedForm.ParentOf(form) is { } name && await db.Tables.Where(t => t.Id == form.TableId).SelectMany(t => t.Fields)
            .Where(f => f.Name == name).Select(f => f.OptionsJson).FirstOrDefaultAsync(ct) is { } options ? FieldValidation.RefTableId(options) : null;

    // Reuses published signed-in forms on the table. Missing ones become drafts for the author to review and publish.
    private static async Task<IReadOnlyList<PortalScreen>> GenerateAsync(AppDbContext db, HttpContext ctx, TableDefinition table, string? owner, CancellationToken ct)
    {
        var releases = await db.FormReleases.AsNoTracking().Where(r => r.TableId == table.Id && r.RevokedAt == null &&
            !db.FormReleases.Any(n => n.FormId == r.FormId && n.Version > r.Version)).Select(r => new { r.Id, r.FormId }).ToListAsync(ct);
        var sources = new List<(string Form, string? Release, PortalSource Source)>();
        foreach (var release in releases)
            if (await PortalAccess.SourceAsync(db, release.FormId, release.Id, ct) is { Problem: null } source && RecordPolicy.For(source.Form)?.Owner == owner)
                sources.Add((release.FormId, release.Id, source));

        var wanted = owner == null ? [FormActions.Submit] : new[] { FormActions.Submit, FormActions.View, FormActions.Update };
        async Task<PortalBlock> PlaceAsync(string kind, string title, string[] operations, string? target)
        {
            var (form, release, _) = sources.Find(s => s.Source.Form.Kind == kind && !operations.Except(s.Source.Operations).Any());
            if (form == null)
            {
                var generated = FormDocument.Generate(table, kind, title, owner);
                var config = new Dictionary<string, object?> { ["audience"] = "authenticated" };
                if (owner != null) config["ownerField"] = owner;
                foreach (var setting in generated.Config.EnumerateObject()) config[setting.Name] = setting.Value;
                generated = generated with { Config = JsonSerializer.SerializeToElement(config), Actions = kind == FormKinds.List ? [] : operations };
                form = (await FormDraftEndpoints.AddDraftAsync(db, ctx, table, kind, generated, ct, FormDistribution.Apps)).Form.Id;
                sources.Add((form, null, new(new FormConfig { Kind = kind }, table.Id, operations, null)));
            }
            return new(Ids.NewShortId(12), PortalBlock.Placement, "", form, release, operations, target);
        }

        var detail = owner == null ? null : Ids.NewShortId(12);
        var create = await PlaceAsync(FormKinds.Form, table.Name, wanted, detail);
        var list = new PortalScreen(Ids.NewShortId(12), owner == null ? table.Name : $"My {table.Name}", true,
            [[await PlaceAsync(FormKinds.List, table.Name, [PortalBlock.ListRecords], detail)]]);
        var screens = new List<PortalScreen> { list, new(Ids.NewShortId(12), "New", true, [[create with { Operations = [FormActions.Submit] }]]) };
        if (detail != null)
            screens.Add(new(detail, "Details", false, [[create with { Id = Ids.NewShortId(12), Operations = [FormActions.View, FormActions.Update], Target = null }]]));
        return screens;
    }

    private static async Task<IResult> SaveDraftAsync(AppDbContext db, HttpContext ctx, PortalApp app, PortalDocument document, CancellationToken ct)
    {
        if (document.ShapeProblem() is { } problem) return ApiProblems.Write(ctx, ApiProblem.BadRequest, problem);
        app.DraftJson = document.Json();
        app.Title = document.Title.Trim();
        return await SaveAsync(db, ctx, app, ct) ?? await EditorAsync(db, ctx, app, ct);
    }

    private static async Task<IResult?> SaveAsync(AppDbContext db, HttpContext ctx, PortalApp app, CancellationToken ct)
    {
        app.EditRevision = Ids.NewShortId(12);
        app.UpdatedAt = DateTime.UtcNow;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Stale(ctx); }
        return null;
    }

    private static async Task<IResult> EditorAsync(AppDbContext db, HttpContext ctx, PortalApp app, CancellationToken ct, int status = 200)
    {
        var live = app.ActiveReleaseId is { } active ? await db.PortalReleases.AsNoTracking().SingleAsync(r => r.Id == active, ct) : null;
        var document = PortalDocument.Read(app.DraftJson);
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers.ETag = Tag(app);
        return Results.Json(new
        {
            app.Id,
            app.Title,
            LiveVersion = live?.Version,
            HasChanges = live?.DocumentJson != app.DraftJson,
            Document = document,
            Issues = await document.CheckAsync(db, ct)
        }, statusCode: status);
    }

    private static string Tag(PortalApp app) => $"\"{app.Id}-{app.EditRevision}\"";

    private static IResult? CheckRevision(HttpContext ctx, PortalApp app) =>
        ctx.Request.Headers.IfMatch.Count == 0 ? ApiProblems.Write(ctx, ApiProblem.BadRequest, "Send the editor ETag in If-Match.")
            : ctx.Request.Headers.IfMatch.ToString() == Tag(app) ? null : Stale(ctx);

    private static IResult Stale(HttpContext ctx) =>
        ApiProblems.Write(ctx, ApiProblem.PreconditionFailed, "This app changed in another editor. Reload it before saving.");
}
