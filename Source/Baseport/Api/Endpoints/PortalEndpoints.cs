using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

public static class PortalEndpoints
{
    private sealed record View(string Id, string Title, PortalTheme Theme, string Revision, PortalScreen Screen,
        IReadOnlyList<Link> Menu, Link? Back, IReadOnlyDictionary<string, string> Targets, int? Reviews);

    private sealed record Link(string Id, string Title);

    private sealed record Entry(string Id, string Title, string Home);

    public static void MapPortalEndpoints(this WebApplication app)
    {
        app.MapGet("/portal", async (AppDbContext db, HttpContext ctx, CancellationToken ct) =>
        {
            if (await UserAsync(db, ctx) is not { } user) return await SignInAsync(db, ctx, "?app=");
            var apps = await AppsAsync(db, user, ct);
            return apps.Count == 1 ? Results.Redirect($"/portal/{apps[0].Id}") : Page(ctx, "Apps", new(), null, "", new StringBuilder("<h1>Apps</h1>")
                .Append(apps.Count == 0 ? "<p>No apps are shared with your account.</p>" : "<ul class=\"portal-apps\">")
                .AppendJoin("", apps.Select(a => $"<li><a href=\"/portal/{a.Id}\">{Html.Text(a.Title)}</a></li>"))
                .Append(apps.Count == 0 ? "" : "</ul>").ToString(), reviews: await ReviewEndpoints.CountAsync(db, user, ct));
        }).RequireRateLimiting(RateLimit.Portal);

        app.MapGet("/portal/{appId}", async (AppDbContext db, HttpContext ctx, string appId, CancellationToken ct) =>
        {
            var query = FormAccess.IsId(appId) ? $"?app={appId}" : "?app=";
            if (await UserAsync(db, ctx) is not { } user) return await SignInAsync(db, ctx, query);
            return (await AppsAsync(db, user, ct)).FirstOrDefault(a => a.Id == appId) is { } entry
                ? Results.Redirect($"/portal/{appId}/{entry.Home}") : Missing(ctx);
        }).RequireRateLimiting(RateLimit.Portal);

        app.MapGet("/portal/{appId}/{screenId}", async (AppDbContext db, HttpContext ctx, string appId, string screenId, string? record, CancellationToken ct) =>
        {
            record = record is { Length: > 0 } ? record : null;
            if (!FormAccess.IsId(appId) || !FormAccess.IsId(screenId) || record != null && !FormAccess.IsId(record)) return Missing(ctx);
            var query = $"?app={appId}&screen={screenId}" + (record == null ? "" : $"&record={record}");
            if (await UserAsync(db, ctx) is not { } user) return await SignInAsync(db, ctx, query);
            return await ViewAsync(db, appId, screenId, user, ct) is { } view ? Render(ctx, view, record) : Missing(ctx);
        }).RequireRateLimiting(RateLimit.Portal);

        var api = app.MapGroup("/api/portal/apps").AddEndpointFilter(PortalAccess.CheckAsync).RequireRateLimiting(RateLimit.Portal);
        api.MapGet("", async (AppDbContext db, HttpContext ctx, CancellationToken ct) => Results.Ok(new { rows = await AppsAsync(db, Caller(ctx), ct) }));
        api.MapGet("/{appId}/screens/{screenId}", async (AppDbContext db, HttpContext ctx, string appId, string screenId, CancellationToken ct) =>
            await ViewAsync(db, appId, screenId, Caller(ctx), ct) is not { } view ? Results.NotFound() : Results.Ok(new
            {
                view.Id,
                view.Title,
                view.Revision,
                view.Theme,
                view.Menu,
                Screen = new
                {
                    view.Screen.Id,
                    view.Screen.Title,
                    Columns = view.Screen.Columns.Select(c => c.Select(b => new
                    {
                        b.Id,
                        b.Type,
                        b.Text,
                        Operations = b.Operations ?? [],
                        Target = view.Targets.GetValueOrDefault(b.Id),
                        b.OpenFrom
                    }))
                }
            }));
    }

    private static string Caller(HttpContext ctx) => (string)ctx.Items[AdminAuth.ResolvedKey]!;

    private static async Task<string?> UserAsync(AppDbContext db, HttpContext ctx) =>
        (await FormAccess.ResolveAsync(db, ctx, authenticated: true))?.Id;

    internal static async Task<IResult> SignInAsync(AppDbContext db, HttpContext ctx, string query) =>
        await db.SettingsAsync() is { PublicAuthEnabled: true } ? Results.Redirect("/auth/login" + query) : Missing(ctx);

    private static async Task<IReadOnlyList<Entry>> AppsAsync(AppDbContext db, string user, CancellationToken ct)
    {
        var rows = await (from member in db.PortalMembers
                          join app in db.PortalApps on member.AppId equals app.Id
                          join release in db.PortalReleases on app.ActiveReleaseId equals release.Id
                          where member.UserId == user
                          select new { app.Id, member.ScreensJson, release.DocumentJson }).AsNoTracking().ToListAsync(ct);
        var entries = new List<Entry>();
        foreach (var row in rows)
        {
            var document = PortalDocument.Read(row.DocumentJson);
            var granted = JsonSerializer.Deserialize<HashSet<string>>(row.ScreensJson)!;
            if (document.Screens.FirstOrDefault(s => s.InMenu && granted.Contains(s.Id)) is { } home) entries.Add(new(row.Id, document.Title, home.Id));
        }
        return [.. entries.OrderBy(e => e.Title, StringComparer.OrdinalIgnoreCase)];
    }

    private static async Task<View?> ViewAsync(AppDbContext db, string appId, string screenId, string user, CancellationToken ct)
    {
        if (await PortalAccess.OpenAsync(db, appId, screenId, user, ct) is not { } opened) return null;
        var screens = opened.Document.Screens.Where(s => opened.Granted.Contains(s.Id)).ToList();
        var targets = opened.Screen.Blocks.Where(b => screens.Exists(s => s.Id == b.Target)).ToDictionary(b => b.Id, b => b.Target!);
        var back = screens.Find(s => s.Id != screenId && s.Blocks.Any(b => b.Target == screenId && b.Allows(PortalBlock.ListRecords)));
        return new(appId, opened.Document.Title, opened.Document.Theme, opened.App.ActiveReleaseId!, opened.Screen,
            [.. screens.Where(s => s.InMenu).Select(s => new Link(s.Id, s.Title))], back == null ? null : new(back.Id, back.Title), targets, await ReviewEndpoints.CountAsync(db, user, ct));
    }

    private static IResult Render(HttpContext ctx, View view, string? record)
    {
        var root = $"/portal/{view.Id}";
        var body = new StringBuilder();
        if (record != null && view.Back is { } back) body.Append($"<a class=\"portal-back\" data-back href=\"{root}/{back.Id}\">Back to {Html.Text(back.Title)}</a>");
        body.Append($"<h1>{Html.Text(view.Screen.Title)}</h1><div class=\"portal-columns\" data-columns=\"{view.Screen.Columns.Count}\">");
        foreach (var column in view.Screen.Columns)
        {
            body.Append("<div>");
            foreach (var block in column)
            {
                var target = view.Targets.GetValueOrDefault(block.Id);
                if (block.Type == PortalBlock.Heading) body.Append($"<h2>{Html.Text(block.Text)}</h2>");
                else if (block.Type == PortalBlock.Paragraph) body.Append($"<p class=\"portal-text\">{Html.Text(block.Text)}</p>");
                else if (block.Type == PortalBlock.Button && block.OpenFrom == null)
                {
                    if (target != null) body.Append($"<p><a class=\"portal-button\" href=\"{root}/{target}\">{Html.Text(block.Text)}</a></p>");
                }
                else if (block.Type == PortalBlock.Placement && block.OpenFrom is null or PortalBlock.FromButton)
                {
                    // A screen without a selected record shows the form as a new entry when that is allowed.
                    var open = record != null && block.Allows(FormActions.View) ? record : "";
                    var link = target ?? (block.Allows(FormActions.View) ? view.Screen.Id : null);
                    var launches = view.Screen.Blocks.Where(b => b.OpenFrom == block.Id).Select(b => new { b.Id, Label = b.Text, Action = b.Action != null });
                    var dialog = block.OpenFrom == null ? $"data-launch=\"{Html.Text(JsonSerializer.Serialize(launches, JsonSerializerOptions.Web))}\"" : $"data-button=\"{Html.Text(block.Text)}\"";
                    // One list keeps its search and page in the address.
                    var synced = view.Screen.Blocks.FirstOrDefault(b => b.Allows(PortalBlock.ListRecords))?.Id == block.Id ? " data-synced" : "";
                    var tag = block.OpenFrom == null ? "section" : "p";
                    body.Append($"<{tag}><script src=\"/embed.js?id={block.Id}\" {dialog}{synced} data-record=\"{open}\" data-app=\"{view.Id}\" data-screen=\"{view.Screen.Id}\" data-revision=\"{view.Revision}\" data-open=\"{(link == null ? "" : $"{root}/{link}")}\"></script></{tag}>");
                }
            }
            body.Append("</div>");
        }
        body.Append("</div>");
        var menu = string.Concat(view.Menu.Select(m => $"<a href=\"{root}/{m.Id}\"{(m.Id == view.Screen.Id ? " aria-current=\"page\"" : "")}>{Html.Text(m.Title)}</a>"));
        return Page(ctx, $"{view.Screen.Title} · {view.Title}", view.Theme, $"<a class=\"portal-title\" href=\"{root}\">{Html.Text(view.Title)}</a>", menu, body.ToString(), reviews: view.Reviews);
    }

    internal static IResult Missing(HttpContext ctx) => Page(ctx, "Not available", new(), null, "",
        "<h1>Not available</h1><p>This screen does not exist or is not shared with your account.</p><p><a href=\"/portal\">Open your apps</a></p>", 404);

    internal static IResult Page(HttpContext ctx, string title, PortalTheme theme, string? brand, string menu, string body, int status = 200, int? reviews = null)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        var inbox = reviews is { } open ? $"<a class=\"portal-account\" href=\"{ReviewEndpoints.Inbox}\">Requests{(open > 0 ? $" ({open})" : "")}</a>" : "";
        return Results.Content($"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{Html.Text(title)}</title>
            <link rel="icon" type="image/svg+xml" href="/favicon.svg">
            <link rel="stylesheet" href="/portal.css">
            </head>
            <body class="portal" data-font="{theme.Font}" data-spacing="{theme.Spacing}" style="--accent:{theme.Accent};--accent-fg:{Foreground(theme.Accent)}">
            <header class="portal-header">{brand ?? "<a class=\"portal-title\" href=\"/portal\">Apps</a>"}<nav aria-label="Main">{menu}</nav>{inbox}<a class="portal-account" href="/auth/profile">Account</a></header>
            <main>{body}</main>
            <script src="/js/portal.js"></script>
            </body>
            </html>
            """, "text/html; charset=utf-8", statusCode: status);
    }

    // Black or white, whichever contrasts more with the accent.
    internal static string Foreground(string accent)
    {
        double Channel(int at)
        {
            var value = Convert.ToInt32(accent.Substring(at, 2), 16) / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5) > 0.179 ? "#000000" : "#ffffff";
    }
}
