using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.Json.Serialization;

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

        app.MapPost("/api/_admin/forms", async (AppDbContext db, HttpContext ctx, JsonObject body, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var tablePid = Str(body, "tableId");
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == tablePid, ct);
            if (table == null) return Results.BadRequest(new { errors = new[] { "Select a table for this form." } });

            var form = new FormConfig
            {
                TableId = table.Id,
                Id = Ids.NewShortId(12),
                Kind = FormKinds.Normalize(Str(body, "kind")),
                Actions = ActionsFrom(body),
                IsReadOnly = Bool(body, "isReadOnly") ?? false,
                Title = Str(body, "title"),
                Description = Str(body, "description"),
                LayoutJson = Str(body, "layoutJson", "[]"),
                ConfigJson = body.ContainsKey("configJson") ? Str(body, "configJson") : "{}",
                Distribution = Str(body, "distribution", FormDistribution.Standalone),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            if (!FormDistribution.IsKnown(form.Distribution)) return Results.BadRequest(new { errors = new[] { "Make the form available as standalone or apps." } });
            form.Release(Bool(body, "isPublished") ?? true);
            if (await ReviewLegacyAsync(db, ctx, form, table, ct) is { } problem) return problem;
            db.FormConfigs.Add(form);
            form.DraftAuthorId = AdminAuth.UserIdFor(ctx);
            if (await FormDraftEndpoints.SaveRevisionAsync(db, form, ctx, true, ct) is { } conflict) return conflict;
            await tx.CommitAsync(ct);
            return Results.Ok(ApiDtos.FormDto(form, table));
        });

        app.MapGet("/api/_admin/forms/{fpid}", async (AppDbContext db, HttpContext ctx, string fpid) =>
        {
            var form = await db.FormConfigs.FirstOrDefaultAsync(f => f.Id == fpid);
            if (form == null) return Results.NotFound();
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == form.TableId);
            FormDraftEndpoints.SetHeaders(ctx, form);
            return Results.Ok(ApiDtos.FormDto(form, table));
        });

        app.MapPatch("/api/_admin/forms/{fpid}", async (AppDbContext db, HttpContext ctx, string fpid, JsonObject patch, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var form = await db.FormConfigs.FirstOrDefaultAsync(f => f.Id == fpid, ct);
            if (form == null) return Results.NotFound();
            if (form.DraftJson is not null)
                return ApiProblems.Write(ctx, ApiProblem.Conflict, "This form has an editor draft. Use the draft and publish routes.");
            if (FormDraftEndpoints.CheckRevision(ctx, form) is { } refusal) return refusal;
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == form.TableId, ct);
            if (table == null) return Results.NotFound();

            if (patch.ContainsKey("kind") && FormKinds.Normalize(Str(patch, "kind")) != form.Kind)
                return Results.BadRequest(new { errors = new[] { "A form's kind cannot be changed after it is created. Create a new one instead." } });

            if (patch["tableId"] is JsonValue tv2 && tv2.TryGetValue<string>(out var newTable)
                && !string.IsNullOrWhiteSpace(newTable) && newTable != table.Id)
                return Results.BadRequest(new { errors = new[] { "A form cannot be moved to another table." } });
            if (patch.ContainsKey("actions")) form.Actions = ActionsFrom(patch);
            if (Bool(patch, "isReadOnly") is { } readOnly) form.IsReadOnly = readOnly;
            if (patch.ContainsKey("title")) form.Title = Str(patch, "title");
            if (patch.ContainsKey("description")) form.Description = Str(patch, "description");
            if (patch.ContainsKey("layoutJson")) form.LayoutJson = Str(patch, "layoutJson", "[]");
            if (patch.ContainsKey("configJson"))
            {
                var next = Str(patch, "configJson");
                if (FormAccess.DropsAudience(form, next))
                    return Results.BadRequest(new { errors = new[] { FormAccess.AudienceRequired } });
                form.ConfigJson = next;
            }
            if (Bool(patch, "isPublished") is { } published) form.Release(published);

            if (await ReviewLegacyAsync(db, ctx, form, table, ct) is { } problem) return problem;
            form.DraftAuthorId = AdminAuth.UserIdFor(ctx);
            if (await FormDraftEndpoints.SaveRevisionAsync(db, form, ctx, true, ct) is { } conflict) return conflict;
            await tx.CommitAsync(ct);
            return Results.Ok(ApiDtos.FormDto(form, table));
        });

        app.MapDelete("/api/_admin/forms/{fpid}", async (AppDbContext db, HttpContext ctx, string fpid, bool? confirm, CancellationToken ct) =>
        {
            var form = await db.FormConfigs.SingleOrDefaultAsync(f => f.Id == fpid, ct);
            if (form is null) return Results.NotFound();
            if (FormDraftEndpoints.CheckRevision(ctx, form) is { } refusal) return refusal;
            if (confirm != true) return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Confirm deletion with confirm=true.");
            db.FormConfigs.Remove(form);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return FormDraftEndpoints.Stale(ctx); }
            return Results.Ok(new { deleted = form.Id });
        });

        app.MapGet("/api/_admin/forms/{fpid}/preview-token", async (AppDbContext db, string fpid) =>
        {
            if (!await db.FormConfigs.AnyAsync(f => f.Id == fpid && f.Distribution == FormDistribution.Standalone)) return Results.NotFound();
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
<body style="font-family:system-ui; margin:0 auto; max-width:46rem; padding:1.5rem 1rem;">
    <script src="/embed.js?id={{fpid}}"></script>
</body>
</html>
""", "text/html");
        });

        MapOperations(app.MapGroup("/api/forms/{fpid}"), policy => policy);
        var placements = app.MapGroup("/api/portal/apps/{appId}/screens/{screenId}/placements/{fpid}").AddEndpointFilter(PortalAccess.CheckAsync);
        MapOperations(placements, _ => RateLimit.Portal);
        placements.MapPost("/context", ContextAsync).RequireRateLimiting(RateLimit.Portal);

        static void MapOperations(RouteGroupBuilder group, Func<string, string> limit)
        {
            group.MapGet("/schema", SchemaAsync).RequireRateLimiting(limit(RateLimit.Schema));
            group.MapGet("/reference/{fieldName}", ReferenceAsync).RequireRateLimiting(limit(RateLimit.Schema));
            group.MapGet("/form/{recordId}", FormEdits.ViewAsync).RequireRateLimiting(limit(RateLimit.Lookup));
            group.MapPatch("/form/{recordId}", FormEdits.UpdateAsync).WithRequestTimeout(Timeouts.Long).RequireRateLimiting(limit(RateLimit.Submit));
            group.MapPost("/quote", QuoteAsync).RequireRateLimiting(limit(RateLimit.List));
            group.MapPost("/form/{recordId}/quote", FormEdits.QuoteAsync).RequireRateLimiting(limit(RateLimit.List));
            group.MapPost("/submissions", CompleteAsync).WithRequestTimeout(Timeouts.Long).RequireRateLimiting(limit(RateLimit.Submit));
            group.MapGet("/attachments/{attachmentId}", AttachmentAsync).RequireRateLimiting(limit(RateLimit.Lookup));
            group.MapGet("/list", ListAsync).RequireRateLimiting(limit(RateLimit.List));
        }

        static async Task<IResult> SchemaAsync(AppDbContext db, HttpContext ctx, string fpid)
        {
            if (await LoadAsync(db, fpid, ctx) is not { } loaded) return Results.NotFound();
            var (form, table, fields, plan) = loaded;
            return await RenderSchemaAsync(db, form, table, fields, plan, ctx.RequestAborted, loaded.Placement != null);
        }

        static async Task<IResult> ReferenceAsync(AppDbContext db, HttpContext ctx, string fpid, string fieldName, string? q, string? component)
        {
            if (await LoadAsync(db, fpid, ctx) is not { } loaded) return Results.NotFound();
            var (_, table, fields, plan) = loaded;
            if (!loaded.Methods.Submit && !loaded.Methods.Update)
                return Results.NotFound();
            var field = fields.FirstOrDefault(f => f.Name == fieldName && plan.Renders(f) && FormPlan.Editable(f));
            if (component != null)
            {
                var (_, childFields, block) = await ChildTableBlockAsync(db, table, plan.Children.FirstOrDefault(c => c.ComponentId == component), ctx.RequestAborted);
                field = block == null ? null : VisibleChildColumns(childFields, block).FirstOrDefault(f => f.Name == fieldName && FormPlan.Editable(f));
            }
            if (field is null || field.Id == loaded.Placement?.Subject || FieldValidation.NormalizeType(field.DataType) != "reference") return Results.NotFound();

            var targetId = FieldValidation.RefTableId(field.OptionsJson);
            if (targetId is null || string.IsNullOrWhiteSpace(q)) return Results.Ok(new { rows = Array.Empty<object>() });

            var contract = FormContract.Read(loaded.Form.ContractJson);
            var label = contract?.LabelOf(field);
            if ((contract != null || component != null) && label == null) return Results.NotFound();
            return Results.Ok(new { rows = await ReferenceRowsAsync(db, targetId, q, ctx.RequestAborted, loaded.Caller, label) });
        }

        app.MapGet("/api/_admin/attachments/{attachmentId}", DownloadAsync);

        app.MapPost("/api/forms/{fpid}/form", SubmitAsync).WithRequestTimeout(Timeouts.Long).RequireRateLimiting(RateLimit.Submit);

        static async Task<IResult> SubmitAsync(AppDbContext db, HttpClient http, HttpContext ctx, string fpid)
        {
            if (await LoadAsync(db, fpid, ctx) is not { } loaded) return Results.NotFound();
            if (StaleRevision(ctx, loaded.Form) is { } stale) return stale;
            if (!loaded.Methods.Submit) return MethodRefused(ctx, loaded.Methods);
            if (loaded.Plan.RequiresSubmission || RecordPolicy.NeedsSubmission(loaded.Form, loaded.Fields.Where(loaded.Plan.Renders)))
                return ApiProblems.Write(ctx, ApiProblem.Conflict, "Submit this form and its rows together.");

            var inputs = loaded.Fields.Where(f => loaded.Plan.Renders(f) && FormPlan.Editable(f)).ToList();
            var (obj, formErrors) = await MultipartRecord.FromRequestAsync(ctx, inputs);
            if (formErrors.Count > 0) return Results.BadRequest(new { errors = formErrors });

            var ct = ctx.RequestAborted;
            if (loaded.Caller.Id is not null) db.ChangeTracker.Clear();
            await using var tx = loaded.Table.IsProxy ? null : await db.Database.BeginTransactionAsync(ct);
            if (await LoadAsync(db, fpid, ctx) is not { } current || current.Caller != loaded.Caller) return Results.NotFound();
            if (current.Form.PublishedRevision != loaded.Form.PublishedRevision || current.Table.IsProxy != loaded.Table.IsProxy)
                return RevisionConflict(ctx);
            var (_, table, fields, plan) = current;
            if (!table.IsProxy && await FormSubmission.LimitRefusalAsync(db, ctx, current.Form, ct) is { } full) return full;
            inputs = fields.Where(f => plan.Renders(f) && FormPlan.Editable(f) && f.Name != table.ScopeField).ToList();
            FormPlan.KeepInputs(obj, inputs);
            if (!plan.ApplyConditions(obj, inputs)) return Results.NotFound();

            current.Policy?.Stamp(obj, current.Caller);
            if (await FormSubmission.PrepareSubmissionAsync(db, ctx, table, fields, obj, loaded.Caller) is { } refusal) return refusal;

            if (table.IsProxy)
                return await ForwardAsync(ctx, http, table, obj);

            var id = Ids.NewShortId(12);
            // Flat embeds have no retry key. Count each committed submission once.
            db.SubmissionReceipts.Add(new SubmissionReceipt
            {
                FormId = fpid,
                PublishedRevision = current.Form.PublishedRevision,
                RecordId = id,
                ActorId = current.Caller.Id,
                KeyHash = "flat:" + id,
                Digest = "",
                RowIdsJson = "[]"
            });
            await FormSubmission.SaveRecordAsync(db, current.Form, table, id, obj, ct, current.Caller.Id);
            await tx!.CommitAsync(ct);
            return Results.Ok(new
            {
                success = true,
                recordId = id,
                childToken = FormAccess.ChildToken(ctx, loaded.Form, plan, loaded.Caller, id)
            });
        }

        app.MapGet("/api/forms/{fpid}/child/{childTable}", async (AppDbContext db, HttpContext ctx, string fpid, string childTable, string? refId) =>
        {
            if (await LoadAsync(db, fpid, ctx) is not { } loaded) return Results.NotFound();
            var (_, table, _, plan) = loaded;
            if (plan.ChildFor(childTable) is not { } childPlan) return Results.NotFound();
            if (!loaded.Methods.Lookup) return MethodRefused(ctx, loaded.Methods);
            if (string.IsNullOrWhiteSpace(refId)) return Results.BadRequest(new { errors = new[] { "refId is required." } });

            if (!FormAccess.AllowsChild(ctx, loaded.Form, loaded.Caller, refId)) return Results.NotFound();
            var (child, childFields, block) = await ChildTableBlockAsync(db, table, childPlan, ctx.RequestAborted);
            if (child is null || block is null)
                return Results.BadRequest(new { errors = new[] { "This child table is not configured on this form." } });
            if (!await db.Records.AnyAsync(r => r.TableId == table.Id && r.Id == refId, ctx.RequestAborted)
                || !await RecordAccess.AllowsAsync(db, table, loaded.Fields, Permission.Read, loaded.Caller, refId))
                return Results.NotFound();

            var visible = VisibleChildColumns(childFields, block);

            if (block.RefField.IsGuarded) return Results.NotFound();
            var sort = visible.FirstOrDefault(f => !f.IsGuarded);
            var page = await ReadPageAsync(db, child, childFields, loaded.Caller, [], sort, false, null, 1, QueryEngine.MaxPageSize,
                [new(block.RefField, "eq", refId)], ctx.RequestAborted);
            return Results.Ok(new { rows = page.Records.Select(r => { var d = QueryEngine.Project(r, visible); d["_id"] = r.Id; return d; }) });
        }).RequireRateLimiting(RateLimit.List);

        app.MapPost("/api/forms/{fpid}/child/{childTable}", async (AppDbContext db, HttpContext ctx, string fpid, string childTable, string? refId) =>
        {
            if (await LoadAsync(db, fpid, ctx) is not { } loaded) return Results.NotFound();
            var (_, table, _, plan) = loaded;
            if (plan.ChildFor(childTable) is not { } childPlan) return Results.NotFound();
            if (!loaded.Methods.Submit) return MethodRefused(ctx, loaded.Methods);
            // Rows sent here have no receipt, so a limited form cannot count them.
            if (loaded.Policy != null || plan.RequiresSubmission || QueryEngine.ParseConfig(loaded.Form.ConfigJson).ContainsKey(FormSubmission.HourlyLimit)) return ApiProblems.Write(ctx, ApiProblem.Conflict, "Submit this form and its rows together.");
            if (string.IsNullOrWhiteSpace(refId)) return Results.BadRequest(new { errors = new[] { "refId is required." } });

            if (!FormAccess.AllowsChild(ctx, loaded.Form, loaded.Caller, refId)) return Results.NotFound();
            var (child, childFields, block) = await ChildTableBlockAsync(db, table, childPlan, ctx.RequestAborted);
            if (child is null || block is null)
                return Results.BadRequest(new { errors = new[] { "This child table is not configured on this form." } });
            if (!await db.Records.AnyAsync(r => r.TableId == table.Id && r.Id == refId, ctx.RequestAborted)
                || !await RecordAccess.AllowsAsync(db, table, loaded.Fields, Permission.Read, loaded.Caller, refId))
                return Results.NotFound();

            var inputs = VisibleChildColumns(childFields, block).Where(FormPlan.Editable).ToList();
            var (obj, formErrors) = await MultipartRecord.FromRequestAsync(ctx, inputs);
            if (formErrors.Count > 0) return Results.BadRequest(new { errors = formErrors });
            FormPlan.KeepInputs(obj, inputs);
            if (StaleRevision(ctx, loaded.Form) is { } stale) return stale;
            if (loaded.Caller.Id is not null) db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ctx.RequestAborted);
            if (await LoadAsync(db, fpid, ctx) is not { } current || current.Caller != loaded.Caller) return Results.NotFound();
            if (current.Form.PublishedRevision != loaded.Form.PublishedRevision) return RevisionConflict(ctx);
            (child, childFields, block) = await ChildTableBlockAsync(db, current.Table, current.Plan.ChildFor(childTable), ctx.RequestAborted);
            if (child == null || block == null || !await db.Records.AnyAsync(r => r.TableId == table.Id && r.Id == refId, ctx.RequestAborted)
                || !await RecordAccess.AllowsAsync(db, current.Table, current.Fields, Permission.Read, current.Caller, refId)) return Results.NotFound();
            obj[block.RefField.Name] = refId;

            if (await FormSubmission.PrepareSubmissionAsync(db, ctx, child, childFields, obj, current.Caller) is { } refusal) return refusal;

            var id = Ids.NewShortId(12);
            await FormSubmission.SaveRecordAsync(db, current.Form, child, id, obj, ctx.RequestAborted, current.Caller.Id);
            await tx.CommitAsync(ctx.RequestAborted);
            return Results.Ok(new { success = true, recordId = id });
        }).WithRequestTimeout(Timeouts.Long).RequireRateLimiting(RateLimit.Submit);

        app.MapGet("/api/forms/{fpid}/form", LookupAsync).RequireRateLimiting(RateLimit.Lookup);

        static async Task<IResult> LookupAsync(AppDbContext db, HttpClient http, HttpContext ctx, string fpid, string? q)
        {

            if (await LoadAsync(db, fpid, ctx) is not { } loaded) return Results.NotFound();
            var (form, table, fields, _) = loaded;
            if (!loaded.Methods.Lookup) return MethodRefused(ctx, loaded.Methods);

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
                var (remote, error) = await ProxyQuery.LookupAsync(http, table, matchFields, q, ctx.RequestAborted);
                if (error is { } upstream) return ApiProblems.Write(ctx, upstream.Problem, upstream.Detail);
                if (remote == null) return Results.NotFound(new { found = false, message = notFound });
                return Results.Ok(new { found = true, proxy = true, Data = ProxyQuery.Project(remote, visible) });
            }

            var record = await QueryEngine.LookupAsync(db, table, matchFields, q, fields, loaded.Caller, ctx.RequestAborted);
            if (record == null)
                return Results.NotFound(new { found = false, message = notFound });

            record = (await RecordAccess.RedactAsync(db, table, fields, loaded.Caller, [record], ctx.RequestAborted))[0];
            var data = QueryEngine.Project(record, visible);
            return Results.Ok(new
            {
                labels = await LabelsAsync(db, loaded, visible, [data], ctx.RequestAborted),
                childToken = FormAccess.ChildToken(ctx, form, loaded.Plan, loaded.Caller, record.Id),
                found = true,
                record.Id,
                record.CreatedAt,
                Data = data
            });
        }

        app.MapGet("/f/{fpid}", PageAsync).RequireRateLimiting(RateLimit.List);

        static async Task<IResult> PageAsync(AppDbContext db, HttpContext ctx, string fpid, string? q, int? page)
        {
            var record = ctx.Request.Query["record"].ToString();
            if (record.Length > 0 && !FormAccess.IsId(record) || await LoadAsync(db, fpid, ctx) is not { } loaded || record.Length > 0 && (!loaded.Methods.View ||
                !await RecordAccess.AllowsAsync(db, loaded.Table, loaded.Fields, Permission.Read, loaded.Caller, record)))
                return await UnavailableAsync();
            var (form, table, fields, _) = loaded;

            var body = new System.Text.StringBuilder();
            body.Append($"<h1>{Html.Text(form.Title.Length > 0 ? form.Title : table.Name)}</h1>");
            if (form.Description.Length > 0) body.Append($"<p>{Html.Text(form.Description)}</p>");

            if (form.Kind == FormKinds.List && !table.IsProxy)
                body.Append(await ListTableAsync(db, loaded, q, page, ctx.RequestAborted));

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
<body style="font-family:system-ui; margin:0 auto; max-width:46rem; padding:1.5rem 1rem;">
<div id='baseport-ssr'>{{body}}</div>
<script src="{{origin}}/embed.js?id={{Html.Text(fpid)}}" data-record="{{Html.Text(record)}}"></script>
</body>
</html>
""", "text/html; charset=utf-8");

            // A missing form, a private form and a refused record have the same page and status.
            async Task<IResult> UnavailableAsync()
            {
                if (!ctx.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase)) return Results.NotFound();
                var link = FormAccess.IsId(fpid) && await db.SettingsAsync() is { PublicAuthEnabled: true }
                    ? $"<p><a href=\"/auth/login?form={fpid}{(FormAccess.IsId(record) ? "&amp;record=" + record : "")}\">Sign in to try again</a></p>" : "";
                return Results.Content($"""
                    <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
                    <title>Not available</title></head><body style="font-family:system-ui; margin:0 auto; max-width:46rem; padding:1.5rem 1rem;">
                    <h1>Not available</h1><p>This page does not exist or is not shared with you.</p>{link}</body></html>
                    """, "text/html; charset=utf-8", statusCode: 404);
            }
        }

        static async Task<string> ListTableAsync(AppDbContext db, PublishedForm loaded, string? q, int? page, CancellationToken ct)
        {
            var (form, table, fields, _) = loaded;
            var config = QueryEngine.ParseConfig(form.ConfigJson);
            var columns = ListColumns(form, fields);
            var searchFields = QueryEngine.Resolve(fields, config["searchFields"]);
            if (searchFields.Count == 0) searchFields = columns;

            var sortField = fields.FirstOrDefault(f => f.Name == Str(config, "sortField"));
            var descending = !string.Equals(Str(config, "sortDir", "desc"), "asc", StringComparison.OrdinalIgnoreCase);
            var filters = QueryEngine.ParseFilters(fields, config["filters"]);
            var configured = (int?)(config["pageSize"] as JsonValue)?.GetValue<double?>() ?? 25;
            var effective = configured > 0 ? configured : QueryEngine.MaxPageSize;

            var result = await ReadPageAsync(db, table, table.Fields.ToList(), loaded.Caller, searchFields, sortField, descending, q, page ?? 1, effective, filters, ct);

            var head = Html.Row([.. columns.Select(c => $"<th>{Html.Text(string.IsNullOrWhiteSpace(c.Label) ? c.Name : c.Label)}</th>")]);
            var records = result.Records.Select(r => QueryEngine.Project(r, columns)).ToArray();
            var labels = await LabelsAsync(db, loaded, columns, records, ct);
            var rows = records.Select(data => Html.Row([.. columns.Select(c =>
            {
                var text = Html.DisplayValue(data[c.Name]);
                return Html.Cell(labels.GetValueOrDefault(text, text));
            })]));

            return result.Records.Count == 0
                ? "<p>No records.</p>"
                : $"<table><thead>{head}</thead><tbody>{string.Concat(rows)}</tbody></table>";
        }

        static async Task<IResult> ListAsync(AppDbContext db, HttpClient http, HttpContext ctx, string fpid, string? q, int? page, int? pageSize)
        {
            if (await LoadAsync(db, fpid, ctx) is not { } loaded) return Results.NotFound();
            var (form, table, fields, _) = loaded;
            if (!loaded.Methods.List) return Results.NotFound();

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
                var (remotePage, error) = await ProxyQuery.ListAsync(http, table, searchFields, q, page ?? 1, effective, filters, sortField, descending, ctx.RequestAborted);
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

            var result = await ReadPageAsync(db, table, table.Fields.ToList(), loaded.Caller, searchFields, sortField, descending, q, page ?? 1, effective, filters, ctx.RequestAborted);
            var rows = result.Records.Select(r => new { r.Id, r.CreatedAt, Data = QueryEngine.Project(r, projectionFields) }).ToArray();
            return Results.Ok(new
            {
                columns = columnDtos,
                actions,
                rows,
                labels = await LabelsAsync(db, loaded, columns, rows.Select(r => r.Data), ctx.RequestAborted),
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
        List<FieldDefinition> fields, FormPlan plan, CancellationToken ct, bool placed = false)
    {
        IReadOnlyList<FieldDefinition> visible;
        if (form.Kind == FormKinds.List)
        {
            visible = ListColumns(form, fields);
        }
        else
        {
            var methods = FormMethods.For(form);
            var shown = new List<FieldDefinition>();
            if (methods.Submit || methods.View)
                shown.AddRange(fields.Where(plan.Renders));
            if (methods.Lookup)
                shown.AddRange(LookupResultFields(form, fields).Where(f => !shown.Contains(f)));
            visible = shown;
        }
        var contract = FormContract.Read(form.ContractJson);
        var childTables = new List<object>();
        foreach (var childBlock in plan.Children)
        {
            var (child, childFields, block) = await ChildTableBlockAsync(db, table, childBlock, ct);
            if (child is null || block is null) return Results.NotFound();
            var visibleChild = VisibleChildColumns(childFields, block);
            childTables.Add(new
            {
                childBlock.ComponentId,
                child.Id,
                child.Name,
                RefField = block.RefField.Name,
                childBlock.Min,
                childBlock.Max,
                Form = block.Form == null ? null : ApiDtos.RelatedFormSchema(block.Form, visibleChild),
                Columns = visibleChild.Select(f => new
                {
                    f.Name,
                    f.Label,
                    f.DataType,
                    f.Currency,
                    IsSearchable = contract?.LabelOf(f) != null,
                    Options = FieldValidation.NormalizeType(f.DataType) == "select" ? FieldValidation.ParseOptions(f.OptionsJson) : [],
                    IsRequired = FormContract.NeedsInput(f),
                    IsReadOnly = !FormPlan.Editable(f) || f.Name == child.ScopeField
                })
            });
        }

        var settings = await db.SettingsAsync();
        return Results.Ok(ApiDtos.PublicFormSchema(form, table, visible, childTables,
            settings?.Currency ?? "EUR", settings?.TimeZone ?? "UTC", plan.ConditionInputs(), await FilePoliciesAsync(db, form, ct), placed));
    }

    private static async Task<Dictionary<string, FilePolicy>> FilePoliciesAsync(AppDbContext db, FormConfig form, CancellationToken ct)
    {
        var policies = new Dictionary<string, FilePolicy>();
        foreach (var binding in FormContract.Read(form.ContractJson)?.Bindings.Where(b => b.Storage != null) ?? [])
            if (await FormFiles.PolicyAsync(db, binding.Storage!, ct) is { } policy) policies[binding.FieldId] = policy;
        return policies;
    }

    internal static IResult RevisionConflict(HttpContext ctx) =>
        ApiProblems.Write(ctx, ApiProblem.Conflict, "This form changed. Reload it and review your answers.");

    private static IResult? StaleRevision(HttpContext ctx, FormConfig form) =>
        ctx.Request.Headers.TryGetValue("X-Form-Revision", out var revision) && revision.ToString() != form.PublishedRevision
            ? RevisionConflict(ctx) : null;

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ContextRequest(string Source, string Record);

    private static async Task<IResult> ContextAsync(AppDbContext db, HttpContext ctx, string fpid, ContextRequest body, CancellationToken ct)
    {
        if (await LoadAsync(db, fpid, ctx) is not { Methods.Submit: true, Placement: { Subject: not null } placement } loaded ||
            body.Source != placement.OpenFrom || body.Record == null || !FormAccess.IsId(body.Record) ||
            loaded.Fields.Find(f => f.Id == placement.Subject) is not { } field ||
            !await PortalSubject.IsListedAsync(db, ctx, placement.OpenFrom!, body.Record)) return Results.NotFound();
        var labels = await ReferenceLabelsAsync(db, FormContract.Read(loaded.Form.ContractJson)!, loaded.Caller, [(field, body.Record)], ct);
        return Results.Ok(new
        {
            token = PortalSubject.Issue(ctx, loaded.Caller.Id!, placement, body.Record),
            field = field.Name,
            record = body.Record,
            label = labels.GetValueOrDefault(body.Record, "Selected record")
        });
    }

    private static async Task<IResult> CompleteAsync(AppDbContext db, HttpContext ctx, string fpid, CancellationToken ct)
    {
        if (await LoadAsync(db, fpid, ctx) is not { } initial || initial.Table.IsProxy) return Results.NotFound();
        if (!initial.Methods.Submit) return MethodRefused(ctx, initial.Methods);
        var (request, error) = await SubmissionRequest.ReadAsync(ctx, initial, ct);
        if (request is null) return error!;

        // SQLite's immediate transaction serializes the receipt check and the insert across connections.
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var installed = new List<FormAttachment>();
        try
        {
            if (await LoadAsync(db, fpid, ctx) is not { } current || current.Caller != initial.Caller) return Results.NotFound();
            if (current.Form.PublishedRevision != request.Revision || current.Form.PublishedRevision != initial.Form.PublishedRevision ||
                current.Placement?.ReleaseId != initial.Placement?.ReleaseId)
                return RevisionConflict(ctx);
            if (current.Table.IsProxy || !current.Methods.Submit) return Results.NotFound();
            var subject = current.Placement?.Subject is { } id ? current.Fields.Find(f => f.Id == id)?.Name : null;
            if (current.Placement is { Subject: not null } placement)
            {
                if (subject == null || placement.Selected is not { } selected)
                    return ApiProblems.Write(ctx, ApiProblem.Conflict, "This selection expired. Close the form and select the row again.");
                if (!await PortalSubject.IsListedAsync(db, ctx, placement.OpenFrom!, selected)) return Results.NotFound();
                request.Parent[subject] = selected;
            }
            var result = await FormSubmission.SaveAsync(db, ctx, current, request, installed, ct);
            if (result.Error is not null) return result.Error;
            ct.ThrowIfCancellationRequested();
            // An interrupted commit may still have succeeded, so from here only the sweep removes objects.
            installed.Clear();
            await tx.CommitAsync(ct);
            FileStore.AddedPrivate(result.AddedBytes);
            var receipt = result.Receipt!;
            var order = current.Pricing == null ? null : await OrderPricing.ForReceiptAsync(db, receipt.Id, ct);
            return Results.Ok(new { success = true, receiptId = receipt.Id, receipt.RecordId, receipt.PublishedRevision, order });
        }
        finally
        {
            // Explicit rollback also discards realtime events held by RecordChangeInterceptor.
            if (db.Database.CurrentTransaction is not null) await tx.RollbackAsync(CancellationToken.None);
            FormFiles.Discard(installed);
        }
    }

    private static async Task<IResult> QuoteAsync(AppDbContext db, HttpContext ctx, string fpid, CancellationToken ct)
    {
        if (await LoadAsync(db, fpid, ctx) is not { Methods.Submit: true, Pricing: { } pricing } loaded) return Results.NotFound();
        if (!ctx.Request.HasJsonContentType()) return ApiProblems.Write(ctx, ApiProblem.UnsupportedMediaType, "Request a quote without files.");
        var (request, error) = await SubmissionRequest.ReadAsync(ctx, loaded, ct);
        if (request is null) return error!;
        if (loaded.Form.PublishedRevision != request.Revision) return RevisionConflict(ctx);
        var (amounts, problem) = await pricing.PriceAsync(db, loaded.Plan, loaded.Caller, pricing.Requests(request.Children), ct);
        return amounts == null ? OrderPricing.Write(ctx, problem!, pricing.Component) : Results.Ok(pricing.Quote(ctx, loaded.Form, loaded.Caller, amounts));
    }

    private static async Task<IResult> AttachmentAsync(AppDbContext db, HttpContext ctx, string fpid, string attachmentId, CancellationToken ct)
    {
        if (await LoadAsync(db, fpid, ctx) is not { } form || form.Caller.Id is null || form.Table.IsProxy) return Results.NotFound();
        var file = await db.FormAttachments.AsNoTracking().Where(a => a.Id == attachmentId && a.FormId == form.Form.Id && a.OwnerId == form.Caller.Id)
            .Select(a => new { a.RecordId, a.FieldId }).SingleOrDefaultAsync(ct);
        if (file is null || form.Fields.FirstOrDefault(f => f.Id == file.FieldId && form.Plan.Renders(f) &&
            FormPlan.Readable(f) && FieldValidation.NormalizeType(f.DataType) == "file") is not { } field) return Results.NotFound();
        var record = await db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == file.RecordId && r.TableId == form.Table.Id, ct);
        if (record is null || !await RecordAccess.AllowsAsync(db, form.Table, form.Fields, Permission.Read, form.Caller, record.Id))
            return Results.NotFound();
        var visible = await RecordAccess.RedactRowAsync(db, form.Table, form.Fields, form.Caller, JsonNode.Parse(record.JsonData)!.AsObject());
        if (!form.Plan.ApplyConditions(visible, []) || visible[field.Name]?.ToString() != FormAttachment.PathFor(form.Form.Id, attachmentId)) return Results.NotFound();
        return await DownloadAsync(db, ctx, attachmentId, ct);
    }

    internal static async Task<IResult> DownloadAsync(AppDbContext db, HttpContext ctx, string attachmentId, CancellationToken ct)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        var file = await db.FormAttachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == attachmentId, ct);
        if (file is null) return Results.NotFound();
        AuditLogMiddleware.Note(ctx, $"Attachment {attachmentId} downloaded");
        if (file.ObjectKey is null) return Results.File(file.Content, "application/octet-stream", file.Name);
        var path = FileStore.PrivatePath(file.BucketId!, file.ObjectKey);
        if (File.Exists(path)) return Results.File(path, "application/octet-stream", file.Name);
        Serilog.Log.Error("Attachment {AttachmentId} has no stored object", attachmentId);
        AuditLogMiddleware.Note(ctx, $"Attachment {attachmentId} is missing from storage");
        return Results.NotFound();
    }

    private static async Task<QueryEngine.ListPage> ReadPageAsync(AppDbContext db, TableDefinition table,
        List<FieldDefinition> fields, AccessCaller caller, IReadOnlyList<FieldDefinition> search, FieldDefinition? sort,
        bool descending, string? q, int page, int size, IReadOnlyList<QueryEngine.Filter> filters, CancellationToken ct)
    {
        var result = await QueryEngine.ListAsync(db, table, search, sort, descending, q, page, size, filters,
            fields, caller, literal: true, ct: ct);
        return result with { Records = await RecordAccess.RedactAsync(db, table, fields, caller, result.Records, ct) };
    }

    private static IResult MethodRefused(HttpContext ctx, FormMethods methods)
    {
        if (!methods.Submit && !methods.Lookup) return Results.NotFound();
        ctx.Response.Headers.Allow = methods.Submit ? "POST" : "GET";
        return ApiProblems.Write(ctx, ApiProblem.MethodNotAllowed, "This action is not enabled on the form.");
    }

    internal sealed record ReferenceRow(string Id, string Label);

    internal static async Task<List<ReferenceRow>> ReferenceRowsAsync(AppDbContext db, string targetId, string q, CancellationToken ct = default, AccessCaller caller = default, string? labelId = null)
    {
        var target = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == targetId, ct);
        var shown = target?.Fields.Where(f => FormPlan.Readable(f) && !f.IsGuarded)
            .OrderBy(f => f.Position).ThenBy(f => f.Id).ToList() ?? [];
        var label = labelId == null ? shown.FirstOrDefault(f => f.IsIdentifier) ?? shown.FirstOrDefault() : shown.FirstOrDefault(f => f.Id == labelId);
        if (target is null || label is null) return [];

        var page = await QueryEngine.ListAsync(db, target, [label], null, true, q, 1, 20, accessFields: target.Fields.ToList(), access: caller, literal: true, ct: ct);
        return page.Records.Select(r =>
        {
            var text = QueryEngine.Project(r, [label])[label.Name]?.ToString();
            return new ReferenceRow(r.Id, string.IsNullOrEmpty(text) ? "Record" : text.Length > 40 ? text[..40] : text);
        }).ToList();
    }

    // Visitors see labels of the records they may read. The stored answer stays the opaque ID.
    internal static async Task<Dictionary<string, string>> ReferenceLabelsAsync(AppDbContext db, FormContract contract, AccessCaller caller,
        IEnumerable<(FieldDefinition Field, string Id)> references, CancellationToken ct)
    {
        var labels = new Dictionary<string, string>();
        foreach (var group in references.GroupBy(r => r.Field.Id))
        {
            var field = group.First().Field;
            if (contract.LabelOf(field) is not { } labelId || FieldValidation.RefTableId(field.OptionsJson) is not { } targetId ||
                await db.Tables.AsNoTracking().Include(t => t.Fields).SingleOrDefaultAsync(t => t.Id == targetId, ct) is not { } target ||
                target.Fields.Find(f => f.Id == labelId) is not { } label) continue;
            var args = new List<object> { targetId };
            var ids = string.Join(", ", group.Select(r => r.Id).Distinct().Select(id => { args.Add(id); return $"{{{args.Count - 1}}}"; }));
            var access = RecordAccess.ListClause(target, target.Fields, "r", caller, args) is { } clause ? $" AND ({clause})" : "";
            var sql = $"SELECT r.* FROM \"_records\" r WHERE r.\"TableId\" = {{0}} AND r.\"Id\" IN ({ids}){access}";
            foreach (var record in await db.Records.FromSqlRaw(sql, args.ToArray()).AsNoTracking().ToListAsync(ct))
                if (QueryEngine.Project(record, [label])[label.Name]?.ToString() is { Length: > 0 } text)
                    labels[record.Id] = text;
        }
        return labels;
    }

    private static async Task<Dictionary<string, string>> LabelsAsync(AppDbContext db, PublishedForm loaded,
        IReadOnlyList<FieldDefinition> shown, IEnumerable<JsonObject> rows, CancellationToken ct)
    {
        var references = shown.Where(f => FieldValidation.NormalizeType(f.DataType) == "reference").ToArray();
        if (references.Length == 0 || FormContract.Read(loaded.Form.ContractJson) is not { } contract) return [];
        return await ReferenceLabelsAsync(db, contract, loaded.Caller,
            rows.SelectMany(row => references.Select(f => (f, row[f.Name]?.ToString() ?? ""))).Where(r => r.Item2.Length > 0), ct);
    }

    internal sealed record ChildTableBlock(FieldDefinition RefField, IReadOnlyList<string> Columns, RelatedForm? Form = null);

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
        if (block.Form != null)
        {
            if (await RelatedForm.LoadAsync(db, block.Form, block.Release!, ct) is not { } form || form.Table.Id != block.TableId ||
                FieldValidation.RefTableId(form.Parent.OptionsJson) != table.Id) return (null, [], null);
            var ordered = form.Table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();
            return (form.Table, ordered, new(form.Parent, form.Plan.Bindings.Keys.ToArray(), form));
        }
        var child = await db.Tables.AsNoTracking().Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == block.TableId, ct);
        if (child is null || child.IsProxy) return (null, [], null);
        var fields = child.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();
        var reference = fields.FirstOrDefault(f => f.Name == block.Reference);
        if (reference is null || reference.Name == child.ScopeField || FieldValidation.NormalizeType(reference.DataType) != "reference"
            || FieldValidation.RefTableId(reference.OptionsJson) != table.Id)
            return (child, fields, null);

        var resolved = new ChildTableBlock(reference, block.Columns);
        var visible = VisibleChildColumns(fields, resolved);
        if (visible.Count == 0 || visible.Count < block.Columns.Count) return (child, fields, null);
        return (child, fields, resolved);
    }

    private static async Task<IResult?> ReviewLegacyAsync(AppDbContext db, HttpContext ctx, FormConfig form,
        TableDefinition table, CancellationToken ct)
    {
        // Check before normalizing legacy actions, since an empty parsed set defaults to submit.
        if (form.Kind == FormKinds.Form && FormMethods.For(form) == default)
            return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Select a supported form action. Read-only forms require lookup or view.");
        FormDocument document;
        try { document = FormDocument.Published(form); }
        catch (JsonException) { return FormDraftEndpoints.InvalidDocument(ctx); }
        if (!document.IsWellFormed(form.Kind)) return FormDraftEndpoints.InvalidDocument(ctx);
        var review = await FormDraftEndpoints.CheckAsync(db, form, table, document, ct);
        if (review.Diagnostics.Count != 0) return FormDraftEndpoints.InvalidReview(ctx, review, legacy: true);
        review.Document.ApplyTo(form);
        return null;
    }

    internal static async Task<IReadOnlyList<FormDiagnostic>> ValidateDefinitionAsync(
        AppDbContext db, FormConfig form, TableDefinition table, CancellationToken ct = default)
    {
        var methods = FormMethods.For(form);
        if (methods == default)
            return [new("actions.invalid", form.Id, "actions", "Select a supported form action. Read-only forms require lookup or view.")];
        IReadOnlyList<string> errors;
        try { errors = FieldValidation.ValidateForm(form, table.Fields); }
        catch (InvalidOperationException ex) when (ex.Source == "System.Text.Json")
        {
            return [new("definition.type", form.Id, "document", "Check the types of the layout and configuration properties.")];
        }
        if (errors.Count != 0)
            return errors.Select(message => new FormDiagnostic("definition.invalid", form.Id, "document", message)).ToArray();
        if (methods.ProxyProblem(table) is { } problem)
            return [new("proxy.operation", form.Id, "contract.destinations", problem)];
        if (RelatedForm.Problem(form, table) is { } relatedProblem)
            return [new("related.invalid", form.Id, "config." + RelatedForm.ParentField, relatedProblem)];
        if (FormAccess.Problem(form, table, out var authenticated) is { } accessProblem)
            return [new("access.invalid", form.Id, "config", accessProblem)];
        if (authenticated && await db.SettingsAsync() is not { PublicAuthEnabled: true })
            return [new("auth.disabled", form.Id, "config.audience", "Enable public authentication before publishing a signed-in form.")];
        if (methods.List) return [];
        if (FormPlan.Read(form.LayoutJson) is not { } plan)
            return [new("layout.invalid", form.Id, "layout.rows", "Check the layout and child table selections.")];
        if (plan.ConfigureFields(table, contract: FormContract.Read(form.ContractJson)) is { } issue) return [issue];
        foreach (var child in plan.Children)
        {
            if (child.Condition is { } condition && !JsExpr.Validate(condition, plan.Bindings.Keys.ToArray(), condition: true).Valid)
                return [new("child.condition", child.ComponentId, "showIf", "Use only fields from this form in the child table condition.")];
            if (table.IsProxy)
                return [new("child.proxy", child.ComponentId, "table", "A proxy submission cannot create a local parent for child rows.")];
            var (target, targetFields, block) = await ChildTableBlockAsync(db, table, child, ct);
            if (target is null || block is null)
                return [new("child.invalid", child.ComponentId, "refField", "Check the child table, its reference to this table and the selected columns.")];
            if (RecordPolicy.For(form) != null && VisibleChildColumns(targetFields, block).Any(f =>
                FormPlan.Editable(f) && FieldValidation.NormalizeType(f.DataType) == "reference" &&
                FieldValidation.RefTableId(f.OptionsJson) is { } id && (id == table.Id || plan.Children.Any(c => c.TableId == id))))
                return [new("child.reference", child.ComponentId, "columns", "An owned form cannot offer its own records or lines as reference choices.")];
            if (!authenticated && target.ScopeField.Length > 0)
                return [new("child.scope", child.ComponentId, "config.audience", "Customer-scoped child rows require an authenticated form.")];
            if (!authenticated && methods.Lookup && VisibleChildColumns(targetFields, block).FirstOrDefault(f => f.IsSensitive) is { } shown)
                return [new("child.sensitive", child.ComponentId, "columns", FormAccess.SensitiveProblem(shown))];
            if ((methods.Lookup || methods.View) && block.RefField.IsGuarded)
                return [new("child.readRule", child.ComponentId, "refField", "Could not look up rows by a restricted reference. Select another reference.")];
        }
        return await OrderPricing.CheckAsync(db, form, table, plan, ct) is { } pricing ? [pricing] : [];
    }

    internal sealed record PublishedForm(FormConfig Form, TableDefinition Table, List<FieldDefinition> Fields, FormPlan Plan)
    {
        internal AccessCaller Caller { get; init; }
        internal PortalAccess.Placement? Placement { get; init; }
        internal string Scope => Placement?.Scope ?? Form.Id;
        internal FormMethods Methods { get; } = FormMethods.For(Form);
        internal RecordPolicy? Policy { get; } = RecordPolicy.For(Form);
        internal OrderPricing? Pricing { get; } = OrderPricing.For(Form);
    }

    internal static async Task<PublishedForm?> LoadAsync(AppDbContext db, string fpid, HttpContext ctx)
    {
        var ct = ctx.RequestAborted;
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Items[AdminAuth.ResolvedKey] = "";
        var placed = ctx.Request.RouteValues.ContainsKey("appId");
        var placement = placed ? await PortalAccess.PlacementAsync(db, ctx, fpid, ct) : null;
        var form = placed ? placement?.Form : await db.FormConfigs.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fpid && f.IsPublished &&
            f.Distribution == FormDistribution.Standalone, ct);
        if (form is null || FormPlan.Read(form.LayoutJson) is not { } plan) return null;
        var table = await db.Tables.AsNoTracking().Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == form.TableId, ct);
        if (table is null) return null;
        var fields = table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();

        if (FormAccess.Problem(form, table, out var authenticated) is not null) return null;
        var loaded = new PublishedForm(form, table, fields, plan);
        if (loaded.Methods == default || loaded.Methods.ProxyProblem(table) is not null) return null;
        if (form.ContractJson != null)
        {
            try
            {
                if (FormContract.Read(form.ContractJson) is not { } contract || contract.Operations != loaded.Methods ||
                    contract.Audience != (authenticated ? "authenticated" : "public") ||
                    !await contract.IsCurrentAsync(db, table, ct)) return null;
            }
            catch (JsonException) { return null; }
        }
        else if (placed || await db.FormReleases.AnyAsync(r => r.FormId == form.Id && r.PublishedRevision == form.PublishedRevision, ct))
            return null;
        if (placement != null)
        {
            if (!authenticated || table.IsProxy) return null;
            placement.Narrow(form);
            loaded = new PublishedForm(form, table, fields, plan) { Placement = placement };
            if (loaded.Methods == default) return null;
        }
        if ((loaded.Methods.Submit || loaded.Methods.View) && (plan.Empty || fields.Count(plan.Renders) != plan.Bindings.Count)) return null;
        if (loaded.Methods.List)
        {
            // A missing filter must never silently turn a filtered list into an unrestricted one.
            if (FieldValidation.ValidateForm(form, fields).Count != 0) return null;
            fields.RemoveAll(f => !FormPlan.Readable(f));
        }
        else if (loaded.Methods.Lookup)
        {
            var config = QueryEngine.ParseConfig(form.ConfigJson);
            bool Resolved(string key) => config[key] is JsonArray { Count: > 0 } names
                && names.All(n => n is JsonValue v && v.TryGetValue<string>(out var name)
                    && fields.Any(f => f.Name == name && FormPlan.Readable(f)));
            if (!Resolved("matchFields") || !Resolved("resultFields")) return null;
        }
        if (!loaded.Methods.List && plan.ConfigureFields(table, apply: true) != null) return null;
        if (await FormAccess.ResolveAsync(db, ctx, authenticated) is not { } caller) return null;
        if (loaded.Policy != null)
        {
            if (caller.Id == null || form.ContractJson == null) return null;
            loaded.Policy.Restrict(table);
        }
        return loaded with { Caller = caller };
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

    internal static async Task<IResult> ForwardAsync(HttpContext ctx, HttpClient http, TableDefinition table, JsonObject obj)
    {
        if (ProxyTarget.Problem(table.ProxyUrl) is { } blocked)
        {
            Serilog.Log.Warning("Proxy write {Table} refused: {Error}", table.Name, blocked);
            return Unreachable();
        }

        using var req = new HttpRequestMessage(
            new HttpMethod(string.IsNullOrWhiteSpace(table.ProxyMethod) ? "POST" : table.ProxyMethod),
            table.ProxyUrl);
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.UserAgent.ParseAdd(OpenApiProxy.BrowserUserAgent);
        if (Secrets.Unprotect(table.ProxyTokenProtected) is { Length: > 0 } token)
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = JsonContent.Create(obj);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        string raw;
        int status;
        try
        {
            using var resp = await http.SendAsync(req, ctx.RequestAborted);
            status = (int)resp.StatusCode;
            raw = await resp.Content.ReadAsStringAsync(ctx.RequestAborted);
        }
        catch (HttpRequestException ex)
        {
            Serilog.Log.Warning("Proxy write {Table} {Method} {Url} -> {Error}", table.Name, table.ProxyMethod, ProxyLog.Redact(table.ProxyUrl), ex.Message);
            return Unreachable();
        }
        catch (TaskCanceledException) when (!ctx.RequestAborted.IsCancellationRequested)
        {
            Serilog.Log.Warning("Proxy write {Table} {Method} {Url} -> timed out", table.Name, table.ProxyMethod, ProxyLog.Redact(table.ProxyUrl));
            return ApiProblems.Write(ctx, ApiProblem.GatewayTimeout, "The remote service took too long. Check whether it was received before retrying.");
        }

        Serilog.Log.Information("Proxy write {Table} {Method} {Url} -> {Status} in {Elapsed:0}ms",
            table.Name, table.ProxyMethod, ProxyLog.Redact(table.ProxyUrl), status,
            System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);

        // Only these answers are about the visitor's input. Others describe the connection or its credential.
        if (status is 400 or 409 or 422)
            return Results.BadRequest(new { errors = new[] { $"The remote service rejected the submission. {Html.Shorten(OpenApiProxy.TryParseError(raw) ?? "", 300)}".Trim() } });
        if (status is < 200 or > 299)
            return ApiProblems.Write(ctx, ApiProblem.BadGateway, "The remote service could not accept the submission. Try again later.");
        return Results.Ok(new { success = true, proxy = true, status });

        IResult Unreachable() => ApiProblems.Write(ctx, ApiProblem.BadGateway, "The remote service could not be reached.");
    }

    private static string ActionsFrom(JsonObject body)
    {
        if (!body.ContainsKey("actions")) return FormActions.Submit;
        var raw = body["actions"] is JsonArray array
            ? string.Join(",", array.Select(a => a is JsonValue v && v.TryGetValue<string>(out var name) ? name : ""))
            : Str(body, "actions");
        return raw.Trim().ToLowerInvariant();
    }

    private static string Str(JsonObject o, string key, string fallback = "") =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;

    private static bool? Bool(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
}
