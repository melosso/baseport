using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

public static class FragmentEndpoints
{
    private const string Fragment = "text/html; charset=utf-8";

    public static void MapFragmentEndpoints(this WebApplication app)
    {

        app.MapGet("/api/_admin/fragments/tables", async (AppDbContext db, string? sort, string? order) =>
        {
            var tables = await db.Tables.Include(t => t.Fields).ToListAsync();
            var formCounts = await db.FormConfigs.GroupBy(f => f.TableId)
                .Select(g => new { TableId = g.Key, Count = g.Count() }).ToListAsync();
            var recordCounts = await db.Records.GroupBy(r => r.TableId)
                .Select(g => new { TableId = g.Key, Count = g.Count() }).ToListAsync();

            var dataBytes = await db.Records.GroupBy(r => r.TableId)
                .Select(g => new { TableId = g.Key, Bytes = g.Sum(r => (long)r.JsonData.Length) }).ToListAsync();

            long DataSize(TableDefinition t) => dataBytes.FirstOrDefault(d => d.TableId == t.Id)?.Bytes ?? 0;
            long IndexSize(TableDefinition t) => RecordIndexes.EstimateIndexBytes(t, recordCounts.FirstOrDefault(r => r.TableId == t.Id)?.Count ?? 0);

            IEnumerable<TableDefinition> ordered = (sort ?? "name").ToLowerInvariant() switch
            {
                "fields" => tables.OrderBy(t => t.Fields.Count),
                "forms" => tables.OrderBy(t => formCounts.FirstOrDefault(f => f.TableId == t.Id)?.Count ?? 0),
                "records" => tables.OrderBy(t => recordCounts.FirstOrDefault(r => r.TableId == t.Id)?.Count ?? 0),
                "api" => tables.OrderBy(t => t.ApiEnabled),
                "datasize" => tables.OrderBy(DataSize),
                "indexsize" => tables.OrderBy(IndexSize),
                _ => tables.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase),
            };
            if (string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase)) ordered = ordered.Reverse();

            var html = new StringBuilder();
            foreach (var t in ordered)
            {
                var count = recordCounts.FirstOrDefault(r => r.TableId == t.Id)?.Count ?? 0;
                // An empty table opens on its fields.
                var target = $"/tables/{t.Id}" + (count > 0 ? "/records" : "");
                html.Append($"<tr class=\"row-link\"{Html.Click("navigate", target)}>")
                    .Append(Html.RawCell(Html.Object("table", "blue", t.Name) + (t.IsProxy ? " " + Html.Badge("proxy") : "")))
                    .Append(Description(t.Description))
                    .Append(Html.RawCell(Html.Num(t.Fields.Count), "r"))
                    .Append(Html.RawCell(Html.Num(formCounts.FirstOrDefault(f => f.TableId == t.Id)?.Count ?? 0), "r"))
                    .Append(Html.RawCell(t.IsProxy ? Html.Muted("-") : Html.Num(count), "r"))
                    .Append(Html.RawCell(t.ApiEnabled ? $"<code>{Html.Text(t.ApiName)}</code>" : Html.Muted("Off")))
                    .Append(Html.RawCell(t.IsProxy ? Html.Muted("-") : Html.BytesHtml(DataSize(t)), "r"))
                    .Append(Html.RawCell(t.IsProxy ? Html.Muted("-") :
                        $"<span class=\"muted\" title=\"Estimated from row and index-column counts; SQLite's dbstat isn't compiled into this build, this isn't an exact measurement.\">~{Html.BytesHtml(IndexSize(t))}</span>", "r"))
                    .Append(Open(target))
                    .Append("</tr>");
            }
            return Results.Text(html.ToString(), Fragment);
        });

        app.MapGet("/api/_admin/fragments/records/{tableId}", async (AppDbContext db, HttpContext ctx, string tableId,
                                                             string? q, string? sort, string? order, int? page, int? pageSize) =>
        {
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == tableId);
            if (table == null) return Results.NotFound();

            var fields = table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();

            var identifier = fields.FirstOrDefault(f => f.IsIdentifier);
            var sortField = fields.FirstOrDefault(f => f.Name == sort && !f.IsSensitive);
            var systemSort = sortField is null && string.Equals(sort, "updatedAt", StringComparison.OrdinalIgnoreCase) ? "UpdatedAt" : null;
            var descending = !string.Equals(order, "asc", StringComparison.OrdinalIgnoreCase);

            var result = await QueryEngine.ListAsync(db, table, Array.Empty<FieldDefinition>(), sortField, descending, q, page ?? 1, pageSize ?? 25,
                systemSort: systemSort, ct: ctx.RequestAborted);

            var zone = await ZoneAsync(db);
            var choices = fields.ToDictionary(f => f.Name, f => FieldValidation.ParseOptions(f.OptionsJson));
            var records = result.Records.Select(r => r.Id).ToArray();
            var files = fields.Any(f => f.DataType == "file")
                ? await db.FormAttachments.Where(a => records.Contains(a.RecordId)).ToDictionaryAsync(a => a.Id, a => a.Name, ctx.RequestAborted)
                : [];
            var html = new StringBuilder();
            foreach (var record in result.Records)
            {
                var data = JsonNode.Parse(string.IsNullOrWhiteSpace(record.JsonData) ? "{}" : record.JsonData) as JsonObject ?? new JsonObject();
                ApiDtos.MaskSensitive(data, fields);
                html.Append("<tr>");
                foreach (var f in fields)
                    html.Append(RecordAccess.IsMask(data[f.Name]) ? Html.RawCell(Html.Muted("••••••")) : f.DataType == "file" ? FileCell(data[f.Name], files) : ValueCell(f, data[f.Name], choices));
                html.Append(Html.Cell(Html.When(record.CreatedAt, zone), "muted"))
                    .Append(Html.Cell(Html.When(record.UpdatedAt, zone), "muted"))
                    .Append(Html.RawCell("<div class=\"field-row-actions\">" + Html.IconButton("pencil-simple", "Edit record", "openRecord", record.Id) +
                        Html.IconButton("trash", "Delete record", "deleteRecord", record.Id, Html.Shorten(identifier is null || identifier.IsSensitive ? "" : Html.DisplayValue(data[identifier.Name]))) + "</div>", "actions"))
                    .Append("</tr>");
            }

            Paging(ctx, result.Page, result.PageSize, result.Total, result.TotalPages, result.HasMore, result.CountExact);
            return Results.Text(html.ToString(), Fragment);
        });

        app.MapGet("/api/_admin/fragments/indexes/{tableId}", async (AppDbContext db, string tableId, CancellationToken ct) =>
        {
            var table = await db.Tables.AsNoTracking().Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == tableId, ct);
            if (table == null) return Results.NotFound();

            var html = new StringBuilder();
            foreach (var index in await RecordIndexes.ListAsync(db, table, ct))
                html.Append(Html.Row(
                    Html.Cell(index.Field.Name),
                    Html.RawCell($"<code>{Html.Text(index.Name)}</code>"),
                    Html.Cell(index.IgnoresCase ? "Duplicate check" : "Sort and filter")));
            return Results.Text(html.ToString(), Fragment);
        });

        app.MapGet("/api/_admin/fragments/schema/{tableId}", async (AppDbContext db, string tableId, CancellationToken ct) =>
        {
            var table = await db.Tables.AsNoTracking().Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == tableId, ct);
            if (table == null) return Results.NotFound();

            var columns = TableSql.Columns(table, await db.Tables.ToDictionaryAsync(t => t.Id, t => t.Name, ct));
            var rows = string.Concat(columns.Select(c => Html.Row(
                Html.Cell(c.Name),
                Html.RawCell($"<code>{c.Type}</code>"),
                Html.RawCell($"<span class=\"chips\">{string.Concat(c.Rules.Select(r => Html.Badge(r)))}</span>"))));
            return Results.Text($"""
                <div class="table-wrap"><table class="table"><thead><tr><th>Column</th><th>Type</th><th>Constraints</th></tr></thead><tbody>{rows}</tbody></table></div>
                <div class="toolbar"><h2>Create table</h2><p class="muted">For reference. Baseport keeps records as JSON and checks these rules itself.</p></div>
                <pre class="code-block">{Html.Text(TableSql.Create(table.Name, columns))}</pre>
                """, Fragment);
        });

        app.MapGet("/api/_admin/fragments/actions", async (AppDbContext db, HttpContext ctx, string? tableId, string? sort,
            string? order, int? page, int? pageSize, CancellationToken ct) =>
        {
            var query = from action in db.Actions
                        join table in db.Tables on action.TableId equals table.Id
                        where tableId == null || table.Id == tableId
                        select new
                        {
                            action.Id,
                            action.Name,
                            TableName = table.Name,
                            action.TriggerKind,
                            action.IsEnabled,
                            Problems = db.PendingActionRuns.Count(r => r.ActionDefId == action.Id &&
                                (r.Status == ActionRunStatus.Failed || r.Status == ActionRunStatus.Uncertain))
                        };
            var total = await query.CountAsync(ct);
            var size = Math.Clamp(pageSize ?? 25, 1, 100);
            var pages = Math.Max(1, (int)Math.Ceiling((double)total / size));
            var current = Math.Clamp(page ?? 1, 1, pages);
            var ordered = sort switch
            {
                "trigger" => query.OrderBy(a => a.TriggerKind),
                "table" => query.OrderBy(a => EF.Functions.Collate(a.TableName, "NOCASE")),
                "status" => query.OrderBy(a => a.IsEnabled),
                "problems" => query.OrderBy(a => a.Problems),
                _ => query.OrderBy(a => EF.Functions.Collate(a.Name, "NOCASE"))
            };
            query = ordered.ThenBy(a => a.Id);
            if (string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase)) query = query.Reverse();
            var actions = await query.Skip((current - 1) * size).Take(size).ToListAsync(ct);
            var html = new StringBuilder();
            foreach (var action in actions)
            {
                var path = $"/actions/{action.Id}";
                var trigger = action.TriggerKind switch
                {
                    ActionTriggers.OnCreate => "On create",
                    ActionTriggers.OnUpdate => "On update",
                    ActionTriggers.OnDelete => "On delete",
                    ActionTriggers.Schedule => "Schedule",
                    ActionTriggers.Webhook => "Webhook",
                    ActionTriggers.Button => "App button",
                    _ => action.TriggerKind
                };
                html.Append($"<tr class=\"row-link\"{Html.Click("navigate", path)}>")
                    .Append(Html.RawCell(Html.Object("lightning", "orange", action.Name.Length == 0 ? "Untitled action" : action.Name)))
                    .Append(tableId == null ? Html.Cell(action.TableName) : "")
                    .Append(Html.Cell(trigger))
                    .Append(Html.RawCell(Status(action.IsEnabled ? "Enabled" : "Disabled", action.IsEnabled)))
                    .Append(action.Problems > 0 ? Html.Cell(action.Problems, "r status-bad") : Html.Cell("-", "r muted"))
                    .Append(Open(path))
                    .Append("</tr>");
            }
            Paging(ctx, current, size, total, pages);
            return Results.Text(html.ToString(), Fragment);
        });

        app.MapGet("/api/_admin/fragments/forms", async (AppDbContext db, HttpContext ctx, string? kind, string? sort, string? order, CancellationToken ct) =>
        {
            var tables = await db.Tables.ToDictionaryAsync(t => t.Id, t => t.Name, ct);
            var query = db.FormConfigs.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(kind))
            {
                var selected = FormKinds.Normalize(kind);
                query = query.Where(f => f.Kind == selected);
            }
            var entries = await query.Select(f => new
            {
                Form = f,
                InReview = db.FormApprovals.Any(a => a.FormId == f.Id && a.EditRevision == f.EditRevision && a.Status == FormApprovalStatus.Requested),
                Latest = db.FormReleases.Where(r => r.FormId == f.Id).OrderByDescending(r => r.Version)
                    .Select(r => new { r.Version, r.PublishedAt, r.AuthorId }).FirstOrDefault()
            }).ToListAsync(ct);
            var latest = entries.ToDictionary(e => e.Form.Id, e => e.Latest);
            var authors = entries.Select(e => e.Form.DraftAuthorId ?? e.Latest?.AuthorId).OfType<string>().Distinct().ToArray();
            var users = await db.UserAccounts.Where(u => authors.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Username, ct);
            var forms = entries.Select(e => e.Form);
            var inReview = entries.Where(e => e.InReview).Select(e => e.Form.Id).ToHashSet();
            string StatusOf(FormConfig f) => inReview.Contains(f.Id) ? "In review" : f.IsReleased
                ? f.DraftJson == null ? "Published" : "Unpublished changes"
                : latest[f.Id] == null ? "Draft" : "Unpublished";

            IEnumerable<FormConfig> ordered;
            if (string.IsNullOrEmpty(sort))
            {
                ordered = forms.OrderByDescending(f => f.CreatedAt);
            }
            else
            {
                ordered = sort.ToLowerInvariant() switch
                {
                    "title" => forms.OrderBy(f => f.Title, StringComparer.OrdinalIgnoreCase),
                    "kind" => forms.OrderBy(f => f.Kind, StringComparer.OrdinalIgnoreCase),
                    "table" => forms.OrderBy(f => tables.GetValueOrDefault(f.TableId) ?? "", StringComparer.OrdinalIgnoreCase),
                    "status" => forms.OrderBy(StatusOf),
                    _ => forms.OrderByDescending(f => f.CreatedAt),
                };
                if (string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase)) ordered = ordered.Reverse();
            }

            var origin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
            var zone = await ZoneAsync(db);
            var html = new StringBuilder();
            foreach (var f in ordered)
            {
                var release = latest[f.Id];
                var author = f.DraftAuthorId ?? release?.AuthorId;
                var editor = author == null ? "Unknown" : users.GetValueOrDefault(author) ?? author;
                var shown = f.IsReleased ? FormDocument.Published(f) : FormDocument.Current(f);
                var (icon, color, kinds) = f.Kind == FormKinds.List ? ("list-bullets", "green", "List")
                    : shown.Actions.Contains(FormActions.Submit) ? ("clipboard-text", "blue", Actions(shown.Actions))
                    : ("magnifying-glass", "orange", Actions(shown.Actions));
                var audience = (shown.Distribution ?? f.Distribution) == FormDistribution.Apps ? "Apps only" : shown.Config.TryGetProperty("audience", out var value) && value.ToString() == "authenticated"
                    ? "Sign-in required" : "Public";
                var version = f.IsReleased && release != null
                    ? $" <span class=\"muted\" title=\"{(release.PublishedAt is { } at ? Html.When(at, zone) : "")}\">v{release.Version}</span>" : "";
                var embed = f.IsPublished
                    ? Html.IconButton("copy", "Copy embed code", "copyEmbed", $"{origin}/embed.js?id={f.Id}") : "";

                html.Append($"<tr class=\"row-link\"{Html.Click("navigate", $"/forms/{f.Id}")}>")
                    .Append(Html.RawCell(Html.Object(icon, color, shown.Title.Length > 0 ? shown.Title : "Untitled form")))
                    .Append(Description(shown.Description))
                    .Append(Html.Cell(kinds))
                    .Append(Html.Cell(tables.GetValueOrDefault(f.TableId) ?? "-"))
                    .Append(Html.RawCell(Status(StatusOf(f), f.IsReleased) + version))
                    .Append(Html.Cell(audience))
                    .Append(Html.Cell(editor))
                    .Append(Html.RawCell(embed))
                    .Append(Open($"/forms/{f.Id}"))
                    .Append("</tr>");
            }
            return Results.Text(html.ToString(), Fragment);
        });

        app.MapGet("/api/_admin/fragments/apps", async (AppDbContext db, string? sort, string? order, CancellationToken ct) =>
        {
            var query = db.PortalApps.AsNoTracking().Select(a => new
            {
                a.Id,
                a.Title,
                a.UpdatedAt,
                Members = db.PortalMembers.Count(m => m.AppId == a.Id && db.UserAccounts.Any(u => u.Id == m.UserId)),
                Live = db.PortalReleases.Where(r => r.Id == a.ActiveReleaseId).Select(r => new { r.Version, r.DocumentJson }).FirstOrDefault(),
                a.DraftJson
            });
            var rows = (await query.ToListAsync(ct)).Select(a => new
            {
                a.Id,
                a.Title,
                a.UpdatedAt,
                a.Members,
                IsLive = a.Live != null,
                Status = a.Live == null ? "Draft" : a.Live.DocumentJson == a.DraftJson ? $"Published v{a.Live.Version}" : "Unpublished changes"
            });
            rows = sort switch
            {
                "members" => rows.OrderBy(a => a.Members),
                "status" => rows.OrderBy(a => a.Status, StringComparer.Ordinal),
                "updated" => rows.OrderBy(a => a.UpdatedAt),
                _ => rows.OrderBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
            };
            if (string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase)) rows = rows.Reverse();
            var zone = await ZoneAsync(db);
            var html = new StringBuilder();
            foreach (var app in rows)
                html.Append($"<tr class=\"row-link\"{Html.Click("navigate", $"/apps/{app.Id}")}>")
                    .Append(Html.RawCell(Html.Object("layout", "blue", app.Title)))
                    .Append(Html.RawCell(Status(app.Status, app.IsLive)))
                    .Append(Html.Cell(app.Members, "r"))
                    .Append(Html.Cell(Html.When(app.UpdatedAt, zone)))
                    .Append(Open($"/apps/{app.Id}"))
                    .Append("</tr>");
            return Results.Text(html.ToString(), Fragment);
        });

        app.MapGet("/api/_admin/fragments/accounts", async (AppDbContext db, HttpContext ctx, string? q, int? page, int? pageSize) =>
        {
            var accounts = await db.UserAccounts.OrderBy(u => u.Username).ToListAsync();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                accounts = accounts.Where(a =>
                    a.Username.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    a.Email.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var size = Math.Clamp(pageSize ?? 25, 1, 200);
            var current = Math.Max(1, page ?? 1);
            var total = accounts.Count;
            var slice = accounts.Skip((current - 1) * size).Take(size).ToList();

            var zone = await ZoneAsync(db);
            var html = new StringBuilder();
            foreach (var a in slice)
            {
                html.Append("<tr>")
                    .Append(Html.Cell(a.Id, "mono-id"))
                    .Append(Html.RawCell($"<strong>{Html.Text(a.Username)}</strong>"))
                    .Append(Html.RawCell(a.Email.Length > 0 ? Html.Text(a.Email) : Html.Muted("-"), "muted"))
                    .Append(Html.RawCell(a.Role == AccountRoles.Admin ? Html.Badge(a.Role, "badge-purple") : Html.Text(a.Role)))
                    .Append(Html.RawCell(AccessState(a, zone)))
                    .Append(Html.Cell(Html.When(a.UpdatedAt, zone), "muted"))
                    .Append(Html.Cell(Html.When(a.CreatedAt, zone), "muted"))
                    .Append(Html.RawCell(Html.IconButton("pencil-simple", $"Edit {a.Username}", "openAccountForm", a.Id), "actions"))
                    .Append("</tr>");
            }

            Paging(ctx, current, size, total, Math.Max(1, (int)Math.Ceiling(total / (double)size)));
            return Results.Text(html.ToString(), Fragment);
        });

        app.MapGet("/api/_admin/fragments/logs", async (AppDbContext db, HttpContext ctx, string? filter, string? sort,
                                                 string? order, int? page, int? perPage) =>
        {
            var size = Math.Clamp(perPage ?? 50, 1, 100);
            var current = Math.Max(1, page ?? 1);

            IQueryable<AuditLog> query = db.AuditLogs;
            if (!string.IsNullOrWhiteSpace(filter))
            {
                var f = filter.Trim().ToLowerInvariant();
                query = query.Where(l => l.Method.ToLower().Contains(f) || l.Path.ToLower().Contains(f) || l.TableName.ToLower().Contains(f));
            }

            var total = await query.CountAsync();

            var descending = !string.Equals(order, "asc", StringComparison.OrdinalIgnoreCase);
            IQueryable<AuditLog> ordered = (sort, descending) switch
            {
                ("createdAt", false) => query.OrderBy(l => l.CreatedAt),
                ("createdAt", true) => query.OrderByDescending(l => l.CreatedAt),
                ("userId", false) => query.OrderBy(l => l.UserId),
                ("userId", true) => query.OrderByDescending(l => l.UserId),
                ("method", false) => query.OrderBy(l => l.Method),
                ("method", true) => query.OrderByDescending(l => l.Method),
                ("path", false) => query.OrderBy(l => l.Path),
                ("path", true) => query.OrderByDescending(l => l.Path),
                ("status", false) => query.OrderBy(l => l.Status),
                ("status", true) => query.OrderByDescending(l => l.Status),
                ("tableName", false) => query.OrderBy(l => l.TableName),
                ("tableName", true) => query.OrderByDescending(l => l.TableName),
                ("message", false) => query.OrderBy(l => l.Message),
                ("message", true) => query.OrderByDescending(l => l.Message),
                _ => query.OrderByDescending(l => l.CreatedAt)
            };

            var logs = await ordered.Skip((current - 1) * size).Take(size).ToListAsync();

            var zone = await ZoneAsync(db);
            var html = new StringBuilder();
            foreach (var l in logs)
            {
                html.Append("<tr>")
                    .Append(Html.Cell(Html.When(l.CreatedAt, zone, seconds: true), "muted"))
                    .Append(Html.Cell(l.UserId.Length > 0 ? l.UserId : "-", "mono-id"))
                    .Append(Html.RawCell(Html.Badge(l.Method, MethodColor(l.Method))))
                    .Append(Html.RawCell($"<code>{Html.Text(l.Path)}</code>"))

                    .Append(l.Status >= 400 || l.Method == ClientErrorEndpoints.ClientMethod
                        ? Html.Cell(l.Status > 0 ? l.Status.ToString() : "-", "r status-bad")
                        : Html.Cell(l.Status, "r"))
                    .Append(Html.Cell(l.TableName.Length > 0 ? l.TableName : "-", "muted"))
                    .Append(Html.Cell(l.Message.Length > 0 ? l.Message : "-", "muted"))
                    .Append("</tr>");
            }

            Paging(ctx, current, size, total, Math.Max(1, (int)Math.Ceiling(total / (double)size)));
            return Results.Text(html.ToString(), Fragment);
        });

        app.MapPost("/api/_admin/fragments/sql", async (AppDbContext db, HttpContext ctx, JsonObject body) =>
        {
            var sql = body["sql"]?.GetValue<string>() ?? "";
            var queryId = body["queryId"]?.GetValue<string>();

            SavedQuery? saved = null;
            if (!string.IsNullOrWhiteSpace(queryId))
                saved = await db.SavedQueries.FirstOrDefaultAsync(q => q.Id == queryId);

            var invalid = SqlEngine.Validate(sql);
            if (invalid is not null) return Results.BadRequest(new { errors = new[] { invalid } });

            var result = await SqlEngine.ReadAsync(db, sql, WireCatalog.Views, restrict: false, ctx.RequestAborted);
            if (result.Error is not null) return Results.BadRequest(new { errors = new[] { result.Error } });

            if (saved is not null)
            {
                saved.LastExecutedAt = DateTime.UtcNow;
                await db.SaveChangesAsync();
            }

            ctx.Response.Headers["X-Row-Count"] = result.Rows.Count.ToString();
            ctx.Response.Headers["X-Truncated"] = result.Truncated ? "1" : "0";
            ctx.Response.Headers["X-Column-Count"] = result.Columns.Count.ToString();

            if (result.Columns.Count == 0) return Results.Text("", Fragment);

            var html = new StringBuilder("<div class=\"table-wrap\"><table class=\"table lines\"><thead><tr>");
            var numeric = result.Columns.Select((_, i) => result.Rows.Any(row => IsNumber(row[i])) &&
                                                          result.Rows.All(row => row[i] is null || IsNumber(row[i]))).ToArray();
            for (var i = 0; i < result.Columns.Count; i++)
                html.Append($"<th{(numeric[i] ? " class=\"r\"" : "")}>{Html.Text(result.Columns[i])}</th>");
            html.Append("</tr></thead><tbody>");
            foreach (var row in result.Rows)
            {
                html.Append("<tr>");
                for (var i = 0; i < row.Count; i++)
                    html.Append(row[i] is null ? Html.RawCell(Html.Muted("NULL"), numeric[i] ? "r" : null) : TextCell(Html.Text(row[i]), numeric[i] ? "r" : null));
                html.Append("</tr>");
            }
            html.Append("</tbody></table></div>");
            return Results.Text(html.ToString(), Fragment);
        });
    }

    private static void Paging(HttpContext ctx, int page, int pageSize, int total, int totalPages, bool hasMore = false, bool countExact = true)
    {
        ctx.Response.Headers["X-Page"] = page.ToString();
        ctx.Response.Headers["X-Page-Size"] = pageSize.ToString();
        ctx.Response.Headers["X-Total"] = total.ToString();
        ctx.Response.Headers["X-Total-Pages"] = totalPages.ToString();

        ctx.Response.Headers["X-Has-More"] = hasMore ? "1" : "0";
        ctx.Response.Headers["X-Count-Exact"] = countExact ? "1" : "0";
    }

    internal static async Task<TimeZoneInfo> ZoneAsync(AppDbContext db) =>
        TimeZoneInfo.TryFindSystemTimeZoneById((await db.SettingsAsync())?.TimeZone ?? "UTC", out var zone) ? zone : TimeZoneInfo.Utc;

    private static string Open(string path) => Html.RawCell(Html.IconButton("caret-right", "Open", "navigate", path), "actions");

    private static string Description(string text) => TextCell(Html.Text(text), "muted");

    private static string Status(string text, bool on) => $"<span class=\"{(on ? "status-ok" : "status-off")}\">{Html.Text(text)}</span>";

    private static string Actions(IEnumerable<string> actions) =>
        string.Join(", ", actions.Select(a => char.ToUpperInvariant(a[0]) + a[1..]));

    private static string MethodColor(string method) => method switch
    {
        "POST" => "badge-blue",
        "PUT" or "PATCH" => "badge-orange",
        "DELETE" or ClientErrorEndpoints.ClientMethod => "badge-red",
        _ => ""
    };

    private static bool IsNumber(string? value) =>
        value is { Length: > 0 } && !(value.Length > 1 && value[0] == '0' && char.IsAsciiDigit(value[1])) &&
        double.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture, out _);

    // Long text keeps one row: the cell ellipsizes and the title carries the rest.
    private static string TextCell(string html, string? className = null) =>
        html.Length > 80 ? $"<td class=\"{className} long\" title=\"{html}\">{html}</td>" : Html.RawCell(html, className);

    private static readonly string[] ChoiceColors = ["badge-blue", "badge-orange", "badge-green", "", "badge-red", "badge-purple"];

    private static string FileCell(JsonNode? value, IReadOnlyDictionary<string, string> attachments)
    {
        var text = Html.DisplayValue(value);
        if (ReviewEndpoints.AttachmentId(value) is { } id && attachments.TryGetValue(id, out var name))
            return Html.RawCell($"<a href=\"/api/_admin/attachments/{Html.Text(id)}\" download>{Html.Text(name)}</a>");
        const string uploads = "/uploads/";
        var at = text.IndexOf(uploads, StringComparison.Ordinal);
        // Link to this origin only. The stored value can name any host.
        return at < 0 ? TextCell(Html.Text(text))
            : Html.RawCell($"<a href=\"{Html.Text(text[at..])}\" target=\"_blank\" rel=\"noopener\">Open file</a>");
    }

    private static string ValueCell(FieldDefinition field, JsonNode? value, IReadOnlyDictionary<string, IReadOnlyList<string>> choices)
    {
        if (value is null) return Html.RawCell("");
        switch (field.DataType)
        {
            case "select" or "multiselect":
                var options = choices[field.Name];
                var values = value is JsonArray many ? many.Select(Html.DisplayValue) : [Html.DisplayValue(value)];
                return Html.RawCell(string.Join(" ", values.Where(v => v.Length > 0).Select(v =>
                {
                    var at = options.ToList().IndexOf(v);
                    return Html.Badge(v, at < 0 ? null : ChoiceColors[at % ChoiceColors.Length]);
                })));
            case "reference":
                var id = Html.DisplayValue(value);
                return Html.RawCell(id.Length == 0 ? "" : Html.Badge(id, "badge-ref"));
            case "currency" when FieldValidation.TryNumber(value, out var amount):
                return Html.RawCell(Html.Num(amount, field.Scale ?? 2), "r");
            case "password":
                return Html.RawCell(Html.Muted("••••••••"));
            case "number":
                return Html.Cell(Html.DisplayValue(value), "r");
            default:
                return TextCell(Html.Text(Html.DisplayValue(value)));
        }
    }

    private static string AccessState(UserAccount a, TimeZoneInfo zone)
    {
        if (a.IsDisabled) return Status("Disabled", false);
        if (!a.ApiEnabled) return Html.Muted("No API");
        if (a.ApiTokenExpiresAt is not { } expiry) return Html.Muted("No token");
        return expiry <= DateTime.UtcNow
            ? "<span class=\"status-bad\">Token expired</span>"
            : $"{Status("API", true)} {Html.Muted($"until {Html.When(expiry, zone)[..10]}")}";
    }
}
