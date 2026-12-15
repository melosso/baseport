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
            var now = DateTime.UtcNow;
            var form = new FormConfig
            {
                Id = Ids.NewShortId(12), TableId = table.Id, Kind = body.Kind ?? FormKinds.Form,
                Title = body.Title?.Trim() ?? table.Name, IsPublished = false, CreatedAt = now, UpdatedAt = now
            };
            var document = body.Document ?? FormDocument.Generate(table, form.Kind, form.Title);
            if (!document.IsWellFormed(form.Kind)) return InvalidDocument(ctx);
            form.Title = document.Title.Trim();
            form.DraftJson = JsonSerializer.Serialize(document, JsonSerializerOptions.Web);
            db.FormConfigs.Add(form);
            var errors = await CheckAsync(db, form, table, document, ct);
            await db.SaveChangesAsync(ct);
            return Editor(ctx, form, document, errors, StatusCodes.Status201Created);
        });

        forms.MapGet("/{fpid}/draft", async (AppDbContext db, HttpContext ctx, string fpid, CancellationToken ct) =>
        {
            var form = await db.FormConfigs.FindAsync([fpid], ct);
            if (form is null) return Results.NotFound();
            var table = await db.Tables.Include(t => t.Fields).FirstAsync(t => t.Id == form.TableId, ct);
            var document = FormDocument.Current(form);
            return Editor(ctx, form, document, await CheckAsync(db, form, table, document, ct));
        });

        forms.MapPut("/{fpid}/draft", async (AppDbContext db, HttpContext ctx, string fpid, FormDocument document, CancellationToken ct) =>
        {
            var form = await db.FormConfigs.FindAsync([fpid], ct);
            if (form is null) return Results.NotFound();
            if (CheckRevision(ctx, form) is { } refusal) return refusal;
            if (!document.IsWellFormed(form.Kind)) return InvalidDocument(ctx);
            var table = await db.Tables.Include(t => t.Fields).FirstAsync(t => t.Id == form.TableId, ct);
            var errors = await CheckAsync(db, form, table, document, ct);
            form.DraftJson = JsonSerializer.Serialize(document, JsonSerializerOptions.Web);
            if (!form.IsPublished) form.Title = document.Title.Trim();
            if (await SaveRevisionAsync(db, form, ctx, false, ct) is { } conflict) return conflict;
            return Editor(ctx, form, document, errors);
        });

        forms.MapPost("/{fpid}/preview", async (AppDbContext db, HttpContext ctx, string fpid, FormDocument document, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var form = await db.FormConfigs.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fpid, ct);
            if (form is null) return Results.NotFound();
            if (!document.IsWellFormed(form.Kind)) return InvalidDocument(ctx);
            var table = await db.Tables.AsNoTracking().Include(t => t.Fields).FirstAsync(t => t.Id == form.TableId, ct);
            var errors = await CheckAsync(db, form, table, document, ct);
            if (errors.Count != 0) return ApiProblems.Write(ctx, ApiProblem.Unprocessable, errors);

            var candidate = document.Candidate(form);
            if (FormPlan.Read(candidate.LayoutJson) is not { } plan)
                return ApiProblems.Write(ctx, ApiProblem.Unprocessable, "Check the form layout.");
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
            var errors = await CheckAsync(db, form, table, document, ct);
            if (errors.Count != 0) return ApiProblems.Write(ctx, ApiProblem.Unprocessable, errors);
            document.ApplyTo(form);
            form.IsPublished = true;
            form.DraftJson = null;
            if (await SaveRevisionAsync(db, form, ctx, true, ct) is { } conflict) return conflict;
            await tx.CommitAsync(ct);
            return Editor(ctx, form, document, []);
        });

        forms.MapPost("/{fpid}/unpublish", async (AppDbContext db, HttpContext ctx, string fpid, CancellationToken ct) =>
        {
            var form = await db.FormConfigs.FindAsync([fpid], ct);
            if (form is null) return Results.NotFound();
            if (CheckRevision(ctx, form) is { } refusal) return refusal;
            form.IsPublished = false;
            if (await SaveRevisionAsync(db, form, ctx, true, ct) is { } conflict) return conflict;
            return Results.Ok(new { form.Id, form.IsPublished });
        });
    }

    private static IResult InvalidDocument(HttpContext ctx) =>
        ApiProblems.Write(ctx, ApiProblem.BadRequest, "Expected a version 1 document with a layout, settings and valid actions.");

    private static Task<IReadOnlyList<string>> CheckAsync(
        AppDbContext db, FormConfig form, TableDefinition table, FormDocument document, CancellationToken ct) =>
        FormAccess.DropsAudience(form, document.Config.GetRawText())
            ? Task.FromResult<IReadOnlyList<string>>([FormAccess.AudienceRequired])
            : FormEndpoints.ValidateDefinitionAsync(db, document.Candidate(form), table, ct);

    private static IResult Editor(HttpContext ctx, FormConfig form, FormDocument document, IReadOnlyList<string> errors, int status = 200)
    {
        SetHeaders(ctx, form);
        return Results.Json(new
        {
            form.Id, form.TableId, form.Kind, form.IsPublished, HasDraft = form.DraftJson is not null,
            form.PublishedRevision, Document = document, Diagnostics = errors
        }, statusCode: status);
    }

    private static string Tag(FormConfig form) => $"\"{form.Id}-{form.EditRevision}\"";

    private static void SetHeaders(HttpContext ctx, FormConfig form)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers.ETag = Tag(form);
    }

    private static IResult? CheckRevision(HttpContext ctx, FormConfig form)
    {
        if (ctx.Request.Headers.IfMatch.Count == 0)
            return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Send the editor ETag in If-Match.");
        return ctx.Request.Headers.IfMatch.ToString() == Tag(form) ? null : Stale(ctx);
    }

    private static IResult Stale(HttpContext ctx) =>
        ApiProblems.Write(ctx, ApiProblem.PreconditionFailed, "This form changed in another editor. Reload it before saving.");

    internal static async Task<IResult?> SaveRevisionAsync(
        AppDbContext db, FormConfig form, HttpContext ctx, bool publicationChanged, CancellationToken ct)
    {
        form.UpdatedAt = DateTime.UtcNow;
        form.EditRevision = Ids.NewShortId(12);
        if (publicationChanged) form.PublishedRevision = Ids.NewShortId(12);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Stale(ctx); }
        SetHeaders(ctx, form);
        return null;
    }
}
