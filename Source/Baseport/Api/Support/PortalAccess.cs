using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

// A grant opens a screen. The form release, its access rules and the record rules still decide everything behind it.
internal static class PortalAccess
{
    internal const string RevisionHeader = "X-App-Revision";

    internal sealed record Opened(PortalApp App, PortalDocument Document, PortalScreen Screen, IReadOnlySet<string> Granted);

    internal sealed record Placement(string Id, string ReleaseId, string Scope, FormConfig Form, IReadOnlyList<string> Operations,
        string? OpenFrom = null, string? Subject = null, string? Selected = null)
    {
        internal void Narrow(FormConfig form)
        {
            if (form.Kind == FormKinds.List)
            {
                if (!Operations.Contains(PortalBlock.ListRecords)) form.Kind = "";
            }
            else form.Actions = string.Join(',', FormActions.Parse(form.Actions).Where(Operations.Contains));
        }
    }

    internal static string? ReturnPath(IQueryCollection query)
    {
        var app = query["app"].ToString();
        var screen = query["screen"].ToString();
        var record = query["record"].ToString();
        if (app.Length == 0) return "/portal";
        if (!FormAccess.IsId(app) || screen.Length > 0 && !FormAccess.IsId(screen) || record.Length > 0 && !FormAccess.IsId(record)) return null;
        return $"/portal/{app}" + (screen.Length == 0 ? "" : $"/{screen}" + (record.Length == 0 ? "" : $"?record={record}"));
    }

    // Runs before any app is looked up, so a visitor without a session cannot tell which apps exist.
    internal static async ValueTask<object?> CheckAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var ctx = context.HttpContext;
        ctx.Response.Headers.CacheControl = "no-store";
        var db = ctx.RequestServices.GetRequiredService<AppDbContext>();
        if (await FormAccess.ResolveAsync(db, ctx, authenticated: true) is not { Id: { } user })
            return ApiProblems.Write(ctx, ApiProblem.Unauthorized, "Sign in to use this app.");
        if (!RateLimit.AllowPortal(ctx, user))
        {
            ctx.Response.Headers.RetryAfter = "60";
            return ApiProblems.Write(ctx, ApiProblem.TooManyRequests, "Too many requests. Wait a minute and try again.");
        }
        if (!HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.RouteValues.ContainsKey("appId"))
        {
            var revision = ctx.Request.Headers[RevisionHeader].ToString();
            if (revision.Length == 0) return ApiProblems.Write(ctx, ApiProblem.BadRequest, $"Send the app revision in {RevisionHeader}.");
            var appId = ctx.Request.RouteValues["appId"]?.ToString();
            if (await db.PortalMembers.AnyAsync(m => m.AppId == appId && m.UserId == user, ctx.RequestAborted) &&
                !await db.PortalApps.AnyAsync(a => a.Id == appId && a.ActiveReleaseId == revision, ctx.RequestAborted))
                return ApiProblems.Write(ctx, ApiProblem.Conflict, "This app changed. Reload it and review your answers.");
        }
        return await next(context);
    }

    internal static async Task<Opened?> OpenAsync(AppDbContext db, string appId, string screenId, string userId, CancellationToken ct)
    {
        if (await db.PortalMembers.AsNoTracking().SingleOrDefaultAsync(m => m.AppId == appId && m.UserId == userId, ct) is not { } member ||
            await db.PortalApps.AsNoTracking().SingleOrDefaultAsync(a => a.Id == appId, ct) is not { ActiveReleaseId: { } active } app ||
            await db.PortalReleases.AsNoTracking().SingleOrDefaultAsync(r => r.Id == active && r.AppId == appId, ct) is not { } release) return null;
        var granted = JsonSerializer.Deserialize<HashSet<string>>(member.ScreensJson)!;
        var document = PortalDocument.Read(release.DocumentJson);
        return document.Screen(screenId) is { } screen && granted.Contains(screenId) ? new(app, document, screen, granted) : null;
    }

    internal static async Task<Placement?> PlacementAsync(AppDbContext db, HttpContext ctx, string placementId, CancellationToken ct)
    {
        var appId = ctx.Request.RouteValues["appId"]?.ToString() ?? "";
        if (await FormAccess.ResolveAsync(db, ctx, authenticated: true) is not { Id: { } user } ||
            await OpenAsync(db, appId, ctx.Request.RouteValues["screenId"]?.ToString() ?? "", user, ct) is not { } opened ||
            !HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers[RevisionHeader].ToString() != opened.App.ActiveReleaseId ||
            opened.Screen.Blocks.FirstOrDefault(b => b.Id == placementId && b.Type == PortalBlock.Placement) is not { Form: { } formId, Release: { } pinned } block ||
            await SnapshotAsync(db, formId, pinned, ct) is not { } form) return null;
        var placement = new Placement(placementId, opened.App.ActiveReleaseId!, $"{appId}/{placementId}", form, block.Operations ?? []);
        return block.Subject == null || block.OpenFrom is null or PortalBlock.FromButton ? placement : placement with
        {
            OpenFrom = block.OpenFrom,
            Subject = block.Subject,
            Selected = PortalSubject.Read(ctx, user, placement.ReleaseId, placementId)
        };
    }

    internal static async Task<FormConfig?> SnapshotAsync(AppDbContext db, string formId, string releaseId, CancellationToken ct)
    {
        var release = await db.FormReleases.AsNoTracking().SingleOrDefaultAsync(r => r.Id == releaseId && r.FormId == formId && r.RevokedAt == null, ct);
        if (release?.ContractJson == null || !await db.FormConfigs.AnyAsync(f => f.Id == formId, ct)) return null;
        var form = new FormConfig { Id = formId, TableId = release.TableId, Kind = release.Kind, IsPublished = true, PublishedRevision = release.PublishedRevision };
        (JsonSerializer.Deserialize<FormDocument>(release.DocumentJson, JsonSerializerOptions.Web)! with { Contract = FormContract.Read(release.ContractJson) }).ApplyTo(form);
        return form;
    }

    internal static async Task<PortalSource?> SourceAsync(AppDbContext db, string formId, string releaseId, CancellationToken ct)
    {
        if (await SnapshotAsync(db, formId, releaseId, ct) is not { } form) return null;
        var methods = FormMethods.For(form);
        IReadOnlyList<string> operations = methods.List ? [PortalBlock.ListRecords]
            : [.. FormActions.Parse(form.Actions).Where(a => a != FormActions.Lookup && (!form.IsReadOnly || a == FormActions.View))];
        var table = await db.Tables.AsNoTracking().Include(t => t.Fields).SingleOrDefaultAsync(t => t.Id == form.TableId, ct);
        var contract = FormContract.Read(form.ContractJson)!;
        var problem = table == null || table.IsProxy ? "Choose a form on a local table."
            : contract.Audience != "authenticated" ? "Publish this form with sign-in required before adding it to an app."
            : RelatedForm.ParentOf(form) != null ? "This form is saved with another form. Add it there."
            : operations.Count == 0 ? "This form only supports lookup. Choose a form that submits, shows or lists records."
            : !await contract.IsCurrentAsync(db, table, ct) ? "The table behind this form version changed. Publish the form again and choose the new version."
            : null;
        return new(form, form.TableId, operations, problem, table);
    }

    private static IQueryable<PortalPin> LivePins(AppDbContext db) =>
        db.PortalPins.AsNoTracking().Where(p => db.PortalApps.Any(a => a.Id == p.AppId && a.ActiveReleaseId == p.ReleaseId));

    internal static Task<string[]> UsedByAsync(AppDbContext db, string formId, CancellationToken ct) =>
        db.PortalApps.Where(a => LivePins(db).Any(p => p.AppId == a.Id && (p.FormId == formId ||
            db.FormReleases.Any(r => r.Id == p.FormReleaseId && r.DocumentJson.Contains(formId))))).OrderBy(a => a.Title).Select(a => a.Title).ToArrayAsync(ct);

    // Called inside the transaction that saved the proposed schema, like the check for standalone forms.
    internal static async Task<string?> ConflictAsync(AppDbContext db, string tableId, CancellationToken ct)
    {
        var pins = await LivePins(db).Join(db.FormReleases.Where(r => r.RevokedAt == null && (r.TableId == tableId || r.ContractJson!.Contains(tableId))),
            p => p.FormReleaseId, r => r.Id, (p, r) => new { p.AppId, p.FormId, p.FormReleaseId }).Distinct().ToListAsync(ct);
        foreach (var pin in pins)
            if (await SourceAsync(db, pin.FormId, pin.FormReleaseId, ct) is { Problem: not null })
                return $"App '{await db.PortalApps.Where(a => a.Id == pin.AppId).Select(a => a.Title).SingleAsync(ct)}' depends on this configuration. Withdraw the app or change it first.";
        return null;
    }
}
