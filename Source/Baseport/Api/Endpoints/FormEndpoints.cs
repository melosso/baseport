using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Baseport;

public static class FormEndpoints
{
    public static void MapFormEndpoints(this WebApplication app)
    {
        app.MapGet("/api/_admin/forms", async (AppDbContext db, string? table, string? kind) =>
        {
            var tables = await db.Tables.ToDictionaryAsync(t => t.Id);
            var query = db.FormConfigs.AsQueryable();

            if (!string.IsNullOrWhiteSpace(table))
            {
                var owner = tables.Values.FirstOrDefault(t => t.Id == table);
                if (owner == null) return Results.NotFound();
                query = query.Where(f => f.TableId == owner.Id);
            }
            if (!string.IsNullOrWhiteSpace(kind))
                query = query.Where(f => f.Kind == FormKinds.Normalize(kind));

            var forms = await query.OrderByDescending(f => f.Id).ToListAsync();
            return Results.Ok(forms.Select(f => ApiDtos.FormDto(f, tables.GetValueOrDefault(f.TableId))));
        });

        app.MapPost("/api/_admin/forms", async (AppDbContext db, JsonObject body, CancellationToken ct) =>
        {
            var tablePid = Str(body, "tableId");
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == tablePid, ct);
            if (table == null) return Results.BadRequest(new { errors = new[] { "Select a table for this form." } });

            var form = new FormConfig
            {
                TableId = table.Id,
                Id = Ids.NewShortId(12),
                Kind = FormKinds.Normalize(Str(body, "kind")),
                Actions = FormActions.Serialize(ActionsFrom(body)),
                IsReadOnly = Bool(body, "isReadOnly") ?? false,
                Title = Str(body, "title"),
                Description = Str(body, "description"),
                LayoutJson = Str(body, "layoutJson", "[]"),
                ConfigJson = Str(body, "configJson", "{}"),
                IsPublished = Bool(body, "isPublished") ?? true,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            var errors = await ValidateDefinitionAsync(db, form, table, ct);
            if (errors.Count > 0) return Results.BadRequest(new { errors });

            db.FormConfigs.Add(form);
            await db.SaveChangesAsync(ct);
            return Results.Ok(ApiDtos.FormDto(form, table));
        });

        app.MapGet("/api/_admin/forms/{fpid}", async (AppDbContext db, string fpid) =>
        {
            var form = await db.FormConfigs.FirstOrDefaultAsync(f => f.Id == fpid);
            if (form == null) return Results.NotFound();
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == form.TableId);
            return Results.Ok(ApiDtos.FormDto(form, table));
        });

        app.MapPatch("/api/_admin/forms/{fpid}", async (AppDbContext db, HttpContext ctx, string fpid, JsonObject patch, CancellationToken ct) =>
        {
            var form = await db.FormConfigs.FirstOrDefaultAsync(f => f.Id == fpid, ct);
            if (form == null) return Results.NotFound();
            if (form.DraftJson is not null)
                return ApiProblems.Write(ctx, ApiProblem.Conflict, "This form has an editor draft. Use the draft and publish routes.");
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == form.TableId, ct);
            if (table == null) return Results.NotFound();

            if (patch.ContainsKey("kind") && FormKinds.Normalize(Str(patch, "kind")) != form.Kind)
                return Results.BadRequest(new { errors = new[] { "A form's kind cannot be changed after it is created. Create a new one instead." } });

            if (patch["tableId"] is JsonValue tv2 && tv2.TryGetValue<string>(out var newTable)
                && !string.IsNullOrWhiteSpace(newTable) && newTable != table.Id)
                return Results.BadRequest(new { errors = new[] { "A form cannot be moved to another table." } });
            if (patch.ContainsKey("actions")) form.Actions = FormActions.Serialize(ActionsFrom(patch));
            if (Bool(patch, "isReadOnly") is { } readOnly) form.IsReadOnly = readOnly;
            if (patch.ContainsKey("title")) form.Title = Str(patch, "title");
            if (patch.ContainsKey("description")) form.Description = Str(patch, "description");
            if (patch.ContainsKey("layoutJson")) form.LayoutJson = Str(patch, "layoutJson", "[]");
            if (patch.ContainsKey("configJson")) form.ConfigJson = Str(patch, "configJson", "{}");
            if (Bool(patch, "isPublished") is { } published) form.IsPublished = published;

            var errors = await ValidateDefinitionAsync(db, form, table, ct);
            if (errors.Count > 0) return Results.BadRequest(new { errors });

            if (await FormDraftEndpoints.SaveRevisionAsync(db, form, ctx, true, ct) is { } conflict) return conflict;
            return Results.Ok(ApiDtos.FormDto(form, table));
        });

        app.MapDelete("/api/_admin/forms/{fpid}", async (AppDbContext db, string fpid) =>
        {
            var form = await db.FormConfigs.FirstOrDefaultAsync(f => f.Id == fpid);
            if (form == null) return Results.NotFound();
            db.FormConfigs.Remove(form);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = form.Id });
        });

        app.MapGet("/api/_admin/forms/{fpid}/preview-token", async (AppDbContext db, string fpid) =>
        {
            if (!await db.FormConfigs.AnyAsync(f => f.Id == fpid)) return Results.NotFound();
            return Results.Ok(new { url = $"/preview/{fpid}?token={PreviewAuth.Issue(fpid)}" });
        });

        app.MapGet("/preview/{fpid}", (string fpid, string? token) =>
        {
            if (!PreviewAuth.Verify(fpid, token)) return Results.Unauthorized();
            return Results.Content(
$$"""
<!DOCTYPE html>
<html lang='en'>
<head>
    <meta charset='utf-8'>
    <meta name='viewport' content='width=device-width, initial-scale=1.0'>
    <title>Embed Preview</title>
</head>
<body style="font-family:system-ui; margin:0; padding:1rem;">
    <script src="/embed.js?id={{fpid}}"></script>
</body>
</html>
""", "text/html");
        });

        app.MapGet("/api/forms/{fpid}/schema", async (AppDbContext db, HttpContext ctx, string fpid) =>
        {
            if (await LoadAsync(db, fpid, ctx.RequestAborted) is not { } loaded) return Results.NotFound();
            var (form, table, fields, plan) = loaded;
            return await RenderSchemaAsync(db, form, table, fields, plan, ctx.RequestAborted);
        }).RequireRateLimiting(RateLimit.Schema);

        app.MapGet("/api/forms/{fpid}/reference/{fieldName}", async (AppDbContext db, HttpContext ctx, string fpid, string fieldName, string? q) =>
        {
            if (await LoadAsync(db, fpid, ctx.RequestAborted) is not { } loaded) return Results.NotFound();
            var (form, _, fields, plan) = loaded;
            if (!AcceptsSubmissions(form) || form.IsReadOnly)
                return Results.NotFound();
            var field = fields.FirstOrDefault(f => f.Name == fieldName && plan.Renders(f) && FormPlan.Editable(f));
            if (field is null || FieldValidation.NormalizeType(field.DataType) != "reference") return Results.NotFound();

            var targetId = FieldValidation.RefTableId(field.OptionsJson);
            if (targetId is null || string.IsNullOrWhiteSpace(q)) return Results.Ok(new { rows = Array.Empty<object>() });

            return Results.Ok(new { rows = await ReferenceRowsAsync(db, targetId, q, ctx.RequestAborted) });
        }).RequireRateLimiting(RateLimit.Schema);

        app.MapPost("/api/forms/{fpid}/form", SubmitAsync).WithRequestTimeout(Timeouts.Long).RequireRateLimiting(RateLimit.Submit);

        static async Task<IResult> SubmitAsync(AppDbContext db, HttpClient http, HttpContext ctx, string fpid)
        {
            if (await LoadAsync(db, fpid, ctx.RequestAborted) is not { } loaded) return Results.NotFound();
            var (form, table, fields, plan) = loaded;
            if (!AcceptsSubmissions(form))
                return Results.BadRequest(new { errors = new[] { "This form does not accept submissions." } });
            if (form.IsReadOnly)
                return Results.BadRequest(new { errors = new[] { "This form is read-only." } });

            var inputs = fields.Where(f => plan.Renders(f) && FormPlan.Editable(f)).ToList();
            var (obj, formErrors) = await MultipartRecord.FromRequestAsync(ctx, inputs);
            if (formErrors.Count > 0) return Results.BadRequest(new { errors = formErrors });
            FormPlan.KeepInputs(obj, inputs);
            if (!plan.ApplyConditions(obj, inputs)) return Results.NotFound();

            var outcome = await RecordEngine.PrepareAsync(db, table, fields, obj);
            if (outcome.HasErrors)
                return Results.BadRequest(new { errors = outcome.Errors, invalid = outcome.InvalidFields });
            await MultipartRecord.SaveFilesAsync(ctx, obj);

            if (table.IsProxy)
                return await ForwardAsync(http, table, obj);

            var record = new Record
            {
                TableId = table.Id,
                Id = Ids.NewShortId(12),
                JsonData = obj.ToJsonString(),
                CreatedAt = DateTime.UtcNow
            };
            db.Records.Add(record);
            await db.SaveChangesAsync(ctx.RequestAborted);
            return Results.Ok(new { success = true, recordId = record.Id });
        }

        app.MapGet("/api/forms/{fpid}/child/{childTable}", async (AppDbContext db, HttpContext ctx, string fpid, string childTable, string? refId) =>
        {
            if (await LoadAsync(db, fpid, ctx.RequestAborted) is not { } loaded) return Results.NotFound();
            var (form, table, _, plan) = loaded;
            if (form.Kind != FormKinds.Form ||
                !FormActions.Parse(form.Actions).Contains(FormActions.Lookup)) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(refId)) return Results.BadRequest(new { errors = new[] { "refId is required." } });

            var (child, childFields, block) = await ChildTableBlockAsync(db, table, plan.ChildFor(childTable), ctx.RequestAborted);
            if (child is null || block is null)
                return Results.BadRequest(new { errors = new[] { "This child table is not configured on this form." } });
            if (!await db.Records.AnyAsync(r => r.TableId == table.Id && r.Id == refId, ctx.RequestAborted))
                return Results.NotFound();

            var visible = VisibleChildColumns(childFields, block);

            var page = await QueryEngine.ListAsync(db, child, Array.Empty<FieldDefinition>(), visible.FirstOrDefault(), false, null, 1, QueryEngine.MaxPageSize,
                filters: new[] { new QueryEngine.Filter(block.RefField, "eq", refId) }, ct: ctx.RequestAborted);
            return Results.Ok(new { rows = page.Records.Select(r => { var d = QueryEngine.Project(r, visible); d["id"] = r.Id; return d; }) });
        }).RequireRateLimiting(RateLimit.List);

        app.MapPost("/api/forms/{fpid}/child/{childTable}", async (AppDbContext db, HttpContext ctx, string fpid, string childTable, string? refId) =>
        {
            if (await LoadAsync(db, fpid, ctx.RequestAborted) is not { } loaded) return Results.NotFound();
            var (form, table, _, plan) = loaded;
            if (!AcceptsSubmissions(form)) return Results.BadRequest(new { errors = new[] { "This form does not accept submissions." } });
            if (form.IsReadOnly) return Results.BadRequest(new { errors = new[] { "This form is read-only." } });
            if (string.IsNullOrWhiteSpace(refId)) return Results.BadRequest(new { errors = new[] { "refId is required." } });

            var (child, childFields, block) = await ChildTableBlockAsync(db, table, plan.ChildFor(childTable), ctx.RequestAborted);
            if (child is null || block is null)
                return Results.BadRequest(new { errors = new[] { "This child table is not configured on this form." } });
            if (!await db.Records.AnyAsync(r => r.TableId == table.Id && r.Id == refId, ctx.RequestAborted))
                return Results.BadRequest(new { errors = new[] { "The header record does not exist." } });

            var inputs = VisibleChildColumns(childFields, block).Where(FormPlan.Editable).ToList();
            var (obj, formErrors) = await MultipartRecord.FromRequestAsync(ctx, inputs);
            if (formErrors.Count > 0) return Results.BadRequest(new { errors = formErrors });
            FormPlan.KeepInputs(obj, inputs);
            obj[block.RefField.Name] = refId;

            var outcome = await RecordEngine.PrepareAsync(db, child, childFields, obj);
            if (outcome.HasErrors) return Results.BadRequest(new { errors = outcome.Errors, invalid = outcome.InvalidFields });
            await MultipartRecord.SaveFilesAsync(ctx, obj);

            var record = new Record { TableId = child.Id, Id = Ids.NewShortId(12), JsonData = obj.ToJsonString(), CreatedAt = DateTime.UtcNow };
            db.Records.Add(record);
            await db.SaveChangesAsync(ctx.RequestAborted);
            return Results.Ok(new { success = true, recordId = record.Id });
        }).WithRequestTimeout(Timeouts.Long).RequireRateLimiting(RateLimit.Submit);

        app.MapGet("/api/forms/{fpid}/form", LookupAsync).RequireRateLimiting(RateLimit.Lookup);

        static async Task<IResult> LookupAsync(AppDbContext db, HttpClient http, HttpContext ctx, string fpid, string? q)
        {

            if (await LoadAsync(db, fpid, ctx.RequestAborted) is not { } loaded) return Results.NotFound();
            var (form, table, fields, _) = loaded;
            if (form.Kind != FormKinds.Form || !FormActions.Parse(form.Actions).Contains(FormActions.Lookup))
                return Results.BadRequest(new { errors = new[] { "This form does not support lookup." } });

            var config = QueryEngine.ParseConfig(form.ConfigJson);
            var matchFields = QueryEngine.Resolve(fields, config["matchFields"]);
            if (matchFields.Count == 0)
                return Results.BadRequest(new { errors = new[] { "This lookup has no identifier field configured." } });

            if (string.IsNullOrWhiteSpace(q))
                return Results.BadRequest(new { errors = new[] { "Enter a value to look up." } });

            var notFound = Str(config, "notFoundText", "No matching record was found.");
            var visible = LookupResultFields(form, fields);

            if (table.IsProxy)
            {
                if (!ProxyQuery.CanRead(table))
                    return Results.BadRequest(new { errors = new[] { "This proxy table has no readable GET endpoint." } });

                var (remote, error) = await ProxyQuery.LookupAsync(http, table, matchFields, q);
                if (error is { } upstream) return ApiProblems.Write(ctx, upstream.Problem, upstream.Detail);
                if (remote == null) return Results.NotFound(new { found = false, message = notFound });
                return Results.Ok(new { found = true, proxy = true, Data = ProxyQuery.Project(remote, visible) });
            }

            var record = await QueryEngine.LookupAsync(db, table, matchFields, q);
            if (record == null)
                return Results.NotFound(new { found = false, message = notFound });

            return Results.Ok(new
            {
                found = true,
                record.Id,
                record.CreatedAt,
                Data = QueryEngine.Project(record, visible)
            });
        }

        app.MapGet("/f/{fpid}", PageAsync).RequireRateLimiting(RateLimit.List);

        static async Task<IResult> PageAsync(AppDbContext db, HttpContext ctx, string fpid, string? q, int? page)
        {
            if (await LoadAsync(db, fpid, ctx.RequestAborted) is not { } loaded) return Results.NotFound();
            var (form, table, fields, _) = loaded;

            var body = new System.Text.StringBuilder();
            body.Append($"<h1>{Html.Text(form.Title.Length > 0 ? form.Title : table.Name)}</h1>");
            if (form.Description.Length > 0) body.Append($"<p>{Html.Text(form.Description)}</p>");

            if (form.Kind == FormKinds.List && !table.IsProxy)
                body.Append(await ListTableAsync(db, form, table, fields, q, page, ctx.RequestAborted));

            var origin = ctx.Request.Host.HasValue ? $"{ctx.Request.Scheme}://{ctx.Request.Host}" : "";
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Content(
$$"""
<!DOCTYPE html>
<html lang='en'>
<head>
<meta charset='utf-8'>
<meta name='viewport' content='width=device-width, initial-scale=1'>
<title>{{Html.Text(form.Title.Length > 0 ? form.Title : table.Name)}}</title>
<meta name='description' content='{{Html.Text(Html.Shorten(form.Description, 160))}}'>
</head>
<body style="font-family:system-ui; margin:0; padding:1rem;">
<div id='baseport-ssr'>{{body}}</div>
<script src="{{origin}}/embed.js?id={{Html.Text(fpid)}}"></script>
</body>
</html>
""", "text/html; charset=utf-8");
        }

        static async Task<string> ListTableAsync(AppDbContext db, FormConfig form, TableDefinition table, List<FieldDefinition> fields, string? q, int? page, CancellationToken ct)
        {
            var config = QueryEngine.ParseConfig(form.ConfigJson);
            var columns = ListColumns(form, fields);
            var searchFields = QueryEngine.Resolve(fields, config["searchFields"]);
            if (searchFields.Count == 0) searchFields = columns;

            var sortField = fields.FirstOrDefault(f => f.Name == Str(config, "sortField"));
            var descending = !string.Equals(Str(config, "sortDir", "desc"), "asc", StringComparison.OrdinalIgnoreCase);
            var filters = QueryEngine.ParseFilters(fields, config["filters"]);
            var configured = (int?)(config["pageSize"] as JsonValue)?.GetValue<double?>() ?? 25;
            var effective = configured > 0 ? configured : QueryEngine.MaxPageSize;

            var result = await QueryEngine.ListAsync(db, table, searchFields, sortField, descending, q, page ?? 1, effective, filters, literal: true, ct: ct);

            var head = Html.Row([.. columns.Select(c => $"<th>{Html.Text(string.IsNullOrWhiteSpace(c.Label) ? c.Name : c.Label)}</th>")]);
            var rows = result.Records
                .Select(r => QueryEngine.Project(r, columns))
                .Select(data => Html.Row([.. columns.Select(c => Html.Cell(Html.DisplayValue(data[c.Name])))]));

            return result.Records.Count == 0
                ? "<p>No records.</p>"
                : $"<table><thead>{head}</thead><tbody>{string.Concat(rows)}</tbody></table>";
        }

        app.MapGet("/api/forms/{fpid}/list", ListAsync).RequireRateLimiting(RateLimit.List);

        static async Task<IResult> ListAsync(AppDbContext db, HttpClient http, HttpContext ctx, string fpid, string? q, int? page, int? pageSize)
        {
            if (await LoadAsync(db, fpid, ctx.RequestAborted) is not { } loaded) return Results.NotFound();
            var (form, table, fields, _) = loaded;
            if (form.Kind != FormKinds.List)
                return Results.BadRequest(new { errors = new[] { "This form is not a list." } });

            var config = QueryEngine.ParseConfig(form.ConfigJson);
            var columns = ListColumns(form, fields);
            var searchFields = QueryEngine.Resolve(fields, config["searchFields"]);
            if (searchFields.Count == 0) searchFields = columns;

            var sortName = Str(config, "sortField");
            var sortField = fields.FirstOrDefault(f => f.Name == sortName);
            var descending = !string.Equals(Str(config, "sortDir", "desc"), "asc", StringComparison.OrdinalIgnoreCase);

            var filters = QueryEngine.ParseFilters(fields, config["filters"]);
            var configured = (int?)(config["pageSize"] as JsonValue)?.GetValue<double?>() ?? 25;
            var paged = configured > 0;
            var effective = paged ? Math.Min(pageSize ?? configured, configured) : QueryEngine.MaxPageSize;
            var renderers = config["renderers"] as JsonObject ?? new JsonObject();
            var columnDtos = columns.Select(f => new
            {
                f.Name,
                Label = string.IsNullOrWhiteSpace(f.Label) ? f.Name : f.Label,
                f.DataType,
                f.Currency,
                Render = renderers[f.Name] is JsonValue rv && rv.TryGetValue<string>(out var expr) ? expr : null
            });

            var actions = config["actions"] as JsonArray ?? new JsonArray();
            var actionFieldNames = actions.OfType<JsonObject>()
                .Select(a => (a["hrefExpr"] as JsonValue)?.GetValue<string>())
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .SelectMany(e => JsExpr.Validate(e!, fields.Select(f => f.Name).ToList()).ReferencedFields)
                .ToHashSet();
            var projectionFields = actionFieldNames.Count == 0
                ? columns
                : columns.Concat(fields.Where(f => actionFieldNames.Contains(f.Name) && !columns.Contains(f))).ToList();

            if (table.IsProxy)
            {
                if (!ProxyQuery.CanRead(table))
                    return Results.BadRequest(new { errors = new[] { "This proxy table has no readable GET endpoint." } });

                var (remotePage, error) = await ProxyQuery.ListAsync(http, table, searchFields, q, page ?? 1, effective, filters, sortField, descending);
                if (error is { } upstream) return ApiProblems.Write(ctx, upstream.Problem, upstream.Detail);
                return Results.Ok(new
                {
                    columns = columnDtos,
                    actions,
                    rows = remotePage!.Records.Select(r => new { Data = ProxyQuery.Project(r, projectionFields) }),
                    proxy = true,
                    Paged = paged,
                    Page = Math.Max(1, page ?? 1),
                    PageSize = effective,
                    remotePage.Total,
                    TotalPages = Math.Max(1, (int)Math.Ceiling(remotePage.Total / (double)effective))
                });
            }

            var result = await QueryEngine.ListAsync(db, table, searchFields, sortField, descending, q, page ?? 1, effective, filters, literal: true, ct: ctx.RequestAborted);
            return Results.Ok(new
            {
                columns = columnDtos,
                actions,
                rows = result.Records.Select(r => new { r.Id, r.CreatedAt, Data = QueryEngine.Project(r, projectionFields) }),
                Paged = paged,
                result.Page,
                result.PageSize,
                result.Total,
                result.TotalPages,
                result.HasMore,
                result.CountExact
            });
        }
    }

    internal static async Task<IResult> RenderSchemaAsync(AppDbContext db, FormConfig form, TableDefinition table,
        List<FieldDefinition> fields, FormPlan plan, CancellationToken ct)
    {
        IReadOnlyList<FieldDefinition> visible;
        if (form.Kind == FormKinds.List)
        {
            visible = ListColumns(form, fields);
        }
        else
        {
            var actions = FormActions.Parse(form.Actions);
            var shown = new List<FieldDefinition>();
            if (actions.Contains(FormActions.Submit))
                shown.AddRange(fields.Where(plan.Renders));
            if (actions.Contains(FormActions.Lookup))
                shown.AddRange(LookupResultFields(form, fields).Where(f => !shown.Contains(f)));
            visible = shown;
        }
        var childTables = new List<object>();
        foreach (var childBlock in plan.Children)
        {
            var (child, childFields, block) = await ChildTableBlockAsync(db, table, childBlock, ct);
            if (child is null || block is null) return Results.NotFound();
            var visibleChild = VisibleChildColumns(childFields, block);
            childTables.Add(new
            {
                child.Id,
                child.Name,
                RefField = block.RefField.Name,
                Columns = visibleChild.Select(f => new { f.Name, f.Label, f.DataType, f.Currency })
            });
        }

        var settings = await db.SettingsAsync();
        return Results.Ok(ApiDtos.PublicFormSchema(form, table, visible, childTables,
            settings?.Currency ?? "EUR", settings?.TimeZone ?? "UTC"));
    }

    internal static bool AcceptsSubmissions(FormConfig form) =>
        form.Kind == FormKinds.Form && FormActions.Parse(form.Actions).Contains(FormActions.Submit);

    internal sealed record ReferenceRow(string Id, string Label);

    internal static async Task<List<ReferenceRow>> ReferenceRowsAsync(AppDbContext db, string targetId, string q, CancellationToken ct = default)
    {
        var target = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == targetId, ct);
        var shown = target?.Fields.Where(FormPlan.Readable)
            .OrderBy(f => f.Position).ThenBy(f => f.Id).ToList() ?? [];
        var label = shown.FirstOrDefault(f => f.IsIdentifier) ?? shown.FirstOrDefault();
        if (target is null || label is null) return [];

        var page = await QueryEngine.ListAsync(db, target, [label], null, true, q, 1, 20, literal: true, ct: ct);
        return page.Records.Select(r =>
        {
            var text = QueryEngine.Project(r, [label])[label.Name]?.ToString();
            return new ReferenceRow(r.Id, string.IsNullOrEmpty(text) ? "Record" : text.Length > 40 ? text[..40] : text);
        }).ToList();
    }

    internal sealed record ChildTableBlock(FieldDefinition RefField, IReadOnlyList<string> Columns);

    internal static IReadOnlyList<FieldDefinition> VisibleChildColumns(List<FieldDefinition> fields, ChildTableBlock block)
    {
        var visible = fields.Where(f => f.Name != block.RefField.Name && FormPlan.Readable(f)).ToList();
        return block.Columns.Count == 0 ? visible
            : block.Columns.Select(name => visible.FirstOrDefault(f => f.Name == name)).OfType<FieldDefinition>().ToArray();
    }

    internal static async Task<(TableDefinition? Child, List<FieldDefinition> ChildFields, ChildTableBlock? Block)> ChildTableBlockAsync(
        AppDbContext db, TableDefinition table, FormPlan.Child? block, CancellationToken ct = default)
    {
        if (block is null) return (null, [], null);
        var child = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == block.TableId, ct);
        if (child is null || child.IsProxy) return (null, [], null);
        var fields = child.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();
        var reference = fields.FirstOrDefault(f => f.Name == block.Reference);
        if (reference is null || FieldValidation.NormalizeType(reference.DataType) != "reference"
            || FieldValidation.RefTableId(reference.OptionsJson) != table.Id)
            return (child, fields, null);

        var resolved = new ChildTableBlock(reference, block.Columns);
        var visible = VisibleChildColumns(fields, resolved);
        if (visible.Count == 0 || visible.Count < block.Columns.Count) return (child, fields, null);
        return (child, fields, resolved);
    }

    internal static async Task<IReadOnlyList<string>> ValidateDefinitionAsync(
        AppDbContext db, FormConfig form, TableDefinition table, CancellationToken ct = default)
    {
        IReadOnlyList<string> errors;
        try { errors = FieldValidation.ValidateForm(form, table.Fields); }
        catch (InvalidOperationException ex) when (ex.Source == "System.Text.Json")
        {
            return ["Check the types of the layout and configuration properties."];
        }
        if (errors.Count != 0 || form.Kind == FormKinds.List) return errors;
        if (FormPlan.Read(form.LayoutJson) is not { } plan) return ["Check the layout and child table selections."];
        foreach (var child in plan.Children)
        {
            var (_, _, block) = await ChildTableBlockAsync(db, table, child, ct);
            if (block is null) return ["Check the child table, its reference to this table and the selected columns."];
        }
        return errors;
    }

    private sealed record PublishedForm(FormConfig Form, TableDefinition Table, List<FieldDefinition> Fields, FormPlan Plan);

    private static async Task<PublishedForm?> LoadAsync(AppDbContext db, string fpid, CancellationToken ct)
    {
        var form = await db.FormConfigs.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fpid && f.IsPublished, ct);
        if (form is null || FormPlan.Read(form.LayoutJson) is not { } plan) return null;
        var table = await db.Tables.AsNoTracking().Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == form.TableId, ct);
        if (table is null) return null;
        var fields = table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();

        if (AcceptsSubmissions(form) && (plan.Empty || fields.Count(plan.Renders) != plan.Bindings.Count)) return null;
        if (form.Kind == FormKinds.List)
        {
            // A missing filter must never silently turn a filtered list into an unrestricted one.
            if (FieldValidation.ValidateForm(form, fields).Count != 0) return null;
            fields.RemoveAll(f => !FormPlan.Readable(f));
        }
        else if (FormActions.Parse(form.Actions).Contains(FormActions.Lookup))
        {
            var config = QueryEngine.ParseConfig(form.ConfigJson);
            bool Resolved(string key) => config[key] is JsonArray { Count: > 0 } names
                && names.All(n => n is JsonValue v && v.TryGetValue<string>(out var name)
                    && fields.Any(f => f.Name == name && FormPlan.Readable(f)));
            if (!Resolved("matchFields") || !Resolved("resultFields")) return null;
        }
        return new PublishedForm(form, table, fields, plan);
    }

    private static IReadOnlyList<FieldDefinition> LookupResultFields(FormConfig form, List<FieldDefinition> fields)
    {
        var chosen = QueryEngine.Resolve(fields, QueryEngine.ParseConfig(form.ConfigJson)["resultFields"]);
        return chosen.Where(FormPlan.Readable).ToArray();
    }

    private static IReadOnlyList<FieldDefinition> ListColumns(FormConfig form, List<FieldDefinition> fields)
    {
        var chosen = QueryEngine.Resolve(fields, QueryEngine.ParseConfig(form.ConfigJson)["columns"]);
        return chosen.Where(FormPlan.Readable).ToArray();
    }

    internal static async Task<IResult> ForwardAsync(HttpClient http, TableDefinition table, JsonObject obj)
    {
        if (ProxyTarget.Problem(table.ProxyUrl) is { } blocked)
            return Results.BadRequest(new { errors = new[] { blocked } });

        using var req = new HttpRequestMessage(
            new HttpMethod(string.IsNullOrWhiteSpace(table.ProxyMethod) ? "POST" : table.ProxyMethod),
            table.ProxyUrl);
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36");
        if (Secrets.Unprotect(table.ProxyTokenProtected) is { Length: > 0 } token)
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = JsonContent.Create(obj);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        HttpResponseMessage resp;
        try { resp = await http.SendAsync(req); }
        catch (HttpRequestException ex)
        {
            Serilog.Log.Warning("Proxy write {Table} {Method} {Url} -> {Error}", table.Name, table.ProxyMethod, ProxyLog.Redact(table.ProxyUrl), ex.Message);
            return Results.BadRequest(new { errors = new[] { "The remote service could not be reached." } });
        }
        catch (TaskCanceledException)
        {
            Serilog.Log.Warning("Proxy write {Table} {Method} {Url} -> timed out", table.Name, table.ProxyMethod, ProxyLog.Redact(table.ProxyUrl));
            return Results.BadRequest(new { errors = new[] { "Proxy request timed out." } });
        }

        Serilog.Log.Information("Proxy write {Table} {Method} {Url} -> {Status} in {Elapsed:0}ms",
            table.Name, table.ProxyMethod, ProxyLog.Redact(table.ProxyUrl), (int)resp.StatusCode,
            System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);

        var raw = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            var detail = OpenApiProxy.TryParseError(raw);
            var msg = detail != null
                ? $"Remote API rejected the submission ({resp.StatusCode}). {detail}"
                : $"Remote API rejected the submission ({resp.StatusCode}).";
            return Results.BadRequest(new { errors = new[] { msg } });
        }
        return Results.Ok(new { success = true, proxy = true, status = (int)resp.StatusCode });
    }

    private static IReadOnlyList<string> ActionsFrom(JsonObject body)
    {
        if (body["actions"] is JsonArray arr)
            return FormActions.Parse(string.Join(",", arr.Select(a => a?.GetValue<string>() ?? "")));
        return FormActions.Parse(Str(body, "actions", FormActions.Submit));
    }

    private static string Str(JsonObject o, string key, string fallback = "") =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;

    private static bool? Bool(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
}
