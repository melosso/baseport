using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Baseport;

public static class TableEndpoints
{
    public static void MapTableEndpoints(this WebApplication app)
    {
        app.MapGet("/api/_admin/tables", async (AppDbContext db) =>
        {
            var tables = await db.Tables.Include(t => t.Fields).ToListAsync();
            var formCounts = await db.FormConfigs.GroupBy(f => f.TableId).Select(g => new { TableId = g.Key, Count = g.Count() }).ToListAsync();
            var recordCounts = await db.Records.GroupBy(r => r.TableId).Select(g => new { TableId = g.Key, Count = g.Count() }).ToListAsync();
            return Results.Ok(tables.Select(t => ApiDtos.TableDto(
                t,
                formCounts.FirstOrDefault(f => f.TableId == t.Id)?.Count ?? 0,
                recordCounts.FirstOrDefault(r => r.TableId == t.Id)?.Count ?? 0)));
        });

        app.MapPost("/api/_admin/tables", async (AppDbContext db, TableDefinition table, CancellationToken token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var errs = await CreateProblemsAsync(db, table);
            if (errs.Count > 0) return Results.BadRequest(new { errors = errs });
            table.Id = Ids.NewShortId(12);
            table.CreatedAt = table.UpdatedAt = DateTime.UtcNow;

            var position = 0;
            foreach (var field in table.Fields)
            {
                field.Id = Ids.NewShortId(12);
                field.TableId = table.Id;
                field.Position = position++;
            }

            db.Tables.Add(table);
            await db.SaveChangesAsync(token);
            await RecordIndexes.SyncAsync(db, table);
            await tx.CommitAsync(CancellationToken.None);
            return Results.Ok(ApiDtos.TableDto(table));
        });

        app.MapPatch("/api/_admin/tables/{publicId}", async (AppDbContext db, HttpContext ctx, string publicId, JsonObject patch, CancellationToken token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == publicId);
            if (table == null) return Results.NotFound();
            var (wasApiName, wasEnabled) = (table.ApiName, table.ApiEnabled);

            if (patch["name"] is JsonValue nv && nv.TryGetValue<string>(out var name)) table.Name = name;
            if (patch["description"] is JsonValue dv && dv.TryGetValue<string>(out var desc)) table.Description = desc;
            if (patch["apiName"] is JsonValue anv && anv.TryGetValue<string>(out var apiName)) table.ApiName = apiName;
            if (patch["apiEnabled"] is JsonValue av && av.TryGetValue<bool>(out var api)) table.ApiEnabled = api;
            if (patch["apiDocsEnabled"] is JsonValue adev && adev.TryGetValue<bool>(out var apiDocs)) table.ApiDocsEnabled = apiDocs;

            if (patch["apiDisplayName"] is JsonValue dnv && dnv.TryGetValue<string>(out var displayName)) table.ApiDisplayName = displayName;
            if (patch["apiNamespace"] is JsonValue nsv && nsv.TryGetValue<string>(out var ns)) table.ApiNamespace = ns;
            if (patch["apiDocumentation"] is JsonValue docv && docv.TryGetValue<string>(out var documentation)) table.ApiDocumentation = documentation;
            if (patch["apiMethods"] is JsonArray methods)
                table.ApiMethods = ApiMethods.Serialize(methods.Select(m => m?.GetValue<string>() ?? ""));

            if (patch["scopeField"] is JsonValue sfv && sfv.TryGetValue<string>(out var scopeField))
            {
                scopeField = scopeField.Trim();
                if (table.IsProxy && scopeField.Length > 0)
                    return Results.BadRequest(new { errors = new[] { "A proxy table stores nothing here, so it cannot be scoped per customer." } });
                if (RecordAccess.ScopeProblem(scopeField, table.Fields.ToList()) is { } scopeProblem)
                    return Results.BadRequest(new { errors = new[] { scopeProblem } });
                table.ScopeField = scopeField;
            }

            foreach (var (key, permission) in RecordAccess.RuleKeys)
            {
                if (patch[key] is not JsonValue rv || !rv.TryGetValue<string>(out var rule)) continue;
                RecordAccess.Assign(table, permission, rule.Trim());
            }
            if (await RecordAccess.TableRulesProblemAsync(db, table) is { } ruleProblem)
                return Results.BadRequest(new { errors = new[] { ruleProblem } });

            if (table.IsProxy)
            {
                if (patch["proxyUrl"] is JsonValue pu && pu.TryGetValue<string>(out var url)) table.ProxyUrl = url.Trim();
                if (patch["proxyReadUrl"] is JsonValue pr && pr.TryGetValue<string>(out var readUrl)) table.ProxyReadUrl = readUrl.Trim();
                if (patch["proxyMethod"] is JsonValue pm && pm.TryGetValue<string>(out var method)) table.ProxyMethod = method.Trim().ToUpperInvariant();

                if (patch["proxyToken"] is JsonValue pt && pt.TryGetValue<string>(out var proxyToken) && !string.IsNullOrWhiteSpace(proxyToken))
                    table.ProxyTokenProtected = Secrets.Protect(proxyToken.Trim());
                if (patch["clearProxyToken"] is JsonValue ct && ct.TryGetValue<bool>(out var clear) && clear)
                    table.ProxyTokenProtected = "";
            }

            var others = await db.Tables.Where(t => t.Id != publicId).Select(t => t.Name).ToListAsync();
            List<string> errs = [.. FieldValidation.ValidateTable(table, others)];

            if (table.IsProxy && (patch.ContainsKey("proxyReadUrl") || patch.ContainsKey("proxyMethod") || patch.ContainsKey("proxyUrl")))
            {
                var published = await db.FormConfigs.AsNoTracking().Where(f => f.TableId == table.Id && f.IsPublished)
                    .Select(f => new FormConfig { Kind = f.Kind, Actions = f.Actions, IsReadOnly = f.IsReadOnly, Title = f.Title, ConfigJson = f.ConfigJson })
                    .ToListAsync(ctx.RequestAborted);
                foreach (var form in published)
                    if ((FormMethods.For(form).ProxyProblem(table) ?? FormAccess.Problem(form, table, out _)) is { } problem)
                        errs.Add($"Published form '{form.Title}' depends on this endpoint. {problem} Change or unpublish the form first.");
            }

            // Tables that already share a name can still be edited and unpublished.
            if ((table.ApiName != wasApiName || table.ApiEnabled && !wasEnabled) && await ApiNameTakenAsync(db, table) is { } taken)
                errs.Add(taken);
            if (errs.Count > 0) return Results.BadRequest(new { errors = errs });

            table.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(token);
            if (await FormContract.ConflictAsync(db, table.Id, token) is { } dependency)
                return Results.Conflict(new { errors = new[] { dependency } });
            await tx.CommitAsync(token);
            return Results.Ok(ApiDtos.TableDto(table));
        });

        app.MapPost("/api/_admin/tables/{publicId}/fields", async (AppDbContext db, string publicId, FieldDefinition field, CancellationToken token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == publicId);
            if (table == null) return Results.NotFound();
            var others = table.Fields.Select(f => f.Name).ToList();

            if (FieldValidation.ReservedNameProblem(table, field.Name) is { } reserved)
                return Results.BadRequest(new { errors = new[] { reserved } });
            var errs = FieldValidation.ValidateFieldDefinition(field, others, others.Append(field.Name).ToList(), tpid => db.Tables.Any(t => t.Id == tpid && !t.IsProxy));
            if (errs.Count > 0) return Results.BadRequest(new { errors = errs });
            field.ReadRule = field.ReadRule.Trim();
            field.WriteRule = field.WriteRule.Trim();
            if ((await RecordAccess.FieldRuleProblemAsync(db, table, table.Fields.Append(field).ToList(), field) ?? RecordAccess.SensitiveProblem([.. table.Fields, field])) is { } newRuleProblem)
                return Results.BadRequest(new { errors = new[] { newRuleProblem } });
            var conflicts = await RecordEngine.ConstraintErrorsAsync(db, table, field);
            if (conflicts.Count > 0) return Results.Conflict(new { errors = conflicts });
            field.TableId = table.Id;
            field.Id = Ids.NewShortId(12);
            field.Position = table.Fields.Count == 0 ? 0 : table.Fields.Max(f => f.Position) + 1;
            db.Fields.Add(field);
            table.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(token);
            if (await FormContract.ConflictAsync(db, table.Id, token) is { } dependency)
                return Results.Conflict(new { errors = new[] { dependency } });

            await RecordIndexes.SyncAsync(db, table);
            await RecordEngine.ReconcileComputedAsync(db, table, new[] { field.Name });
            await tx.CommitAsync(CancellationToken.None);
            return Results.Ok(ApiDtos.FieldDto(field));
        });

        app.MapPut("/api/_admin/tables/{publicId}/fields/order", async (AppDbContext db, string publicId, JsonArray order) =>
        {
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == publicId);
            if (table == null) return Results.NotFound();

            var wanted = order.Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList();
            var unknown = wanted.Where(pid => table.Fields.All(f => f.Id != pid)).ToList();
            if (unknown.Count > 0) return Results.BadRequest(new { errors = new[] { "The order contains fields that are not on this table." } });

            var position = 0;

            foreach (var pid in wanted)
                table.Fields.First(f => f.Id == pid).Position = position++;

            foreach (var f in table.Fields.Where(f => !wanted.Contains(f.Id)).OrderBy(f => f.Position).ThenBy(f => f.Id))
                f.Position = position++;

            table.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(ApiDtos.TableDto(table));
        });

        app.MapPatch("/api/_admin/tables/{publicId}/fields/{fpid}", async (AppDbContext db, string publicId, string fpid, JsonObject patch, CancellationToken token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == publicId);
            if (table == null) return Results.NotFound();
            var field = table.Fields.FirstOrDefault(f => f.Id == fpid);
            if (field == null) return Results.NotFound();

            var wasType = FieldValidation.NormalizeType(field.DataType);
            var wasName = field.Name;

            if (patch["name"] is JsonValue nv && nv.TryGetValue<string>(out var name)) field.Name = name;
            if (patch["label"] is JsonValue lv && lv.TryGetValue<string>(out var label)) field.Label = label;
            if (patch["helpText"] is JsonValue htv && htv.TryGetValue<string>(out var help)) field.HelpText = help;
            if (patch["dataType"] is JsonValue tv && tv.TryGetValue<string>(out var dt)) field.DataType = dt;
            if (patch["expression"] is JsonValue ev && ev.TryGetValue<string>(out var expr)) field.Expression = expr;
            if (patch["optionsJson"] is JsonValue ov && ov.TryGetValue<string>(out var opts)) field.OptionsJson = opts;
            if (patch["defaultValue"] is JsonValue dvv && dvv.TryGetValue<string>(out var def)) field.DefaultValue = def;
            if (patch["currency"] is JsonValue cv && cv.TryGetValue<string>(out var currency)) field.Currency = currency;
            if (patch["isRequired"] is JsonValue rv && rv.TryGetValue<bool>(out var req)) field.IsRequired = req;
            if (patch["pattern"] is JsonValue pv && pv.TryGetValue<string>(out var pat)) field.Pattern = pat;
            if (patch["validationExpr"] is JsonValue vev && vev.TryGetValue<string>(out var vexpr)) field.ValidationExpr = vexpr;
            if (patch["validationMessage"] is JsonValue vmv && vmv.TryGetValue<string>(out var vmsg)) field.ValidationMessage = vmsg;
            if (patch["isHidden"] is JsonValue hv && hv.TryGetValue<bool>(out var hidden)) field.IsHidden = hidden;
            if (patch["isUnique"] is JsonValue uv && uv.TryGetValue<bool>(out var unique)) field.IsUnique = unique;
            if (patch["isIdentifier"] is JsonValue iv && iv.TryGetValue<bool>(out var ident)) field.IsIdentifier = ident;
            if (patch["isSensitive"] is JsonValue sev && sev.TryGetValue<bool>(out var sensitive)) field.IsSensitive = sensitive;
            if (patch["readRule"] is JsonValue rrv && rrv.TryGetValue<string>(out var readRule)) field.ReadRule = readRule.Trim();
            if (patch["transitions"] is JsonValue trv && trv.TryGetValue<string>(out var transitions)) field.Transitions = transitions.Trim();
            if (patch["writeRule"] is JsonValue wrv && wrv.TryGetValue<string>(out var writeRule)) field.WriteRule = writeRule.Trim();

            if (patch.ContainsKey("min")) field.Min = (patch["min"] as JsonValue)?.TryGetValue<double>(out var lo) == true ? lo : null;
            if (patch.ContainsKey("max")) field.Max = (patch["max"] as JsonValue)?.TryGetValue<double>(out var hi) == true ? hi : null;
            if (patch.ContainsKey("scale")) field.Scale = (patch["scale"] as JsonValue)?.TryGetValue<int>(out var sc) == true ? sc : null;

            if (field.Name != wasName) await RenameReferencesAsync(db, table, wasName, field.Name, token);

            var others = table.Fields.Where(f => f.Id != fpid).Select(f => f.Name).ToList();
            var all = table.Fields.Select(f => f.Name).ToList();
            if (field.Name != wasName && FieldValidation.ReservedNameProblem(table, field.Name) is { } reserved)
                return Results.BadRequest(new { errors = new[] { reserved } });
            var errs = FieldValidation.ValidateFieldDefinition(field, others, all, tpid => db.Tables.Any(t => t.Id == tpid && !t.IsProxy));
            if (errs.Count > 0) return Results.BadRequest(new { errors = errs });
            if ((await RecordAccess.FieldRuleProblemAsync(db, table, table.Fields.ToList(), field) ?? RecordAccess.SensitiveProblem(table.Fields)) is { } fieldRuleProblem)
                return Results.BadRequest(new { errors = new[] { fieldRuleProblem } });
            if (wasName == table.ScopeField)
            {
                table.ScopeField = field.Name;
                if (RecordAccess.ScopeProblem(table.ScopeField, table.Fields.ToList()) is { } scopeProblem)
                    return Results.BadRequest(new { errors = new[] { scopeProblem } });
            }
            var conflicts = await RecordEngine.ConstraintErrorsAsync(db, table, field, wasName);
            if (conflicts.Count > 0) return Results.Conflict(new { errors = conflicts });

            table.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(token);
            if (await FormContract.ConflictAsync(db, table.Id, token) is { } dependency)
                return Results.Conflict(new { errors = new[] { dependency } });

            // Before the commit: the stored values move with the name, or neither changes.
            await RecordEngine.RenameFieldDataAsync(db, table, wasName, field.Name);

            var stale = FieldValidation.NormalizeType(field.DataType) != wasType
                ? new[] { field.Name }
                : Array.Empty<string>();
            await RecordIndexes.SyncAsync(db, table);
            await RecordEngine.ReconcileComputedAsync(db, table, stale);
            await tx.CommitAsync(CancellationToken.None);
            return Results.Ok(ApiDtos.FieldDto(field));
        });

        app.MapDelete("/api/_admin/tables/{publicId}/fields/{fpid}", async (AppDbContext db, string publicId, string fpid, CancellationToken token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == publicId);
            if (table == null) return Results.NotFound();
            var field = table.Fields.FirstOrDefault(f => f.Id == fpid);
            if (field == null) return Results.NotFound();

            var all = table.Fields.Select(f => f.Name).ToList();
            var blocked = new List<string>();
            foreach (var other in table.Fields.Where(f => f.Id != fpid))
            {
                if (JsExpr.Validate(other.Expression, all).ReferencedFields.Contains(field.Name)
                    || JsExpr.Validate(other.ValidationExpr, all).ReferencedFields.Contains(field.Name)
                    || FieldValidation.NormalizeType(other.DataType) == "slug" && FieldValidation.SlugSourceField(other.OptionsJson) == field.Name)
                    blocked.Add($"{other.Name} references '{field.Name}'.");
                if (RecordAccess.Names(other.ReadRule, field.Name) || RecordAccess.Names(other.WriteRule, field.Name))
                    blocked.Add($"An access rule of {other.Name} references '{field.Name}'.");
            }
            foreach (var (_, permission) in RecordAccess.RuleKeys)
                if (RecordAccess.Names(RecordAccess.RuleFor(table, permission), field.Name))
                    blocked.Add($"The {permission.ToString().ToLowerInvariant()} rule of this table references '{field.Name}'.");
            foreach (var clone in await db.Clones.Where(c => c.TableId == table.Id && c.KeyField == field.Name).Select(c => c.Name).ToListAsync(token))
                blocked.Add($"The import '{clone}' uses '{field.Name}' as its key.");
            foreach (var form in await FormFields.UsedByAsync(db, table, field, token))
                blocked.Add($"The form '{form}' uses '{field.Name}'. Remove it from the form first.");
            if (field.Name == table.ScopeField)
                blocked.Add($"'{field.Name}' scopes this endpoint per customer. Clear the scope first.");
            if (blocked.Count > 0) return Results.Conflict(new { errors = blocked });

            db.Fields.Remove(field);
            table.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(token);
            if (await FormContract.ConflictAsync(db, table.Id, token) is { } dependency)
                return Results.Conflict(new { errors = new[] { dependency } });

            await RecordIndexes.DropForAsync(db, new[] { field });
            await RecordEngine.DropFieldDataAsync(db, table, field.Name);
            await tx.CommitAsync(CancellationToken.None);
            return Results.Ok(new { deleted = field.Id });
        });

        app.MapDelete("/api/_admin/tables/{publicId}", async (AppDbContext db, string publicId, CancellationToken token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == publicId);
            if (table == null) return Results.NotFound();
            if (await db.FormConfigs.AnyAsync(f => f.TableId == table.Id, token))
                return Results.Conflict(new { errors = new[] { "Delete this table’s forms and drafts explicitly before removing the table." } });
            db.Clones.RemoveRange(db.Clones.Where(c => c.TableId == table.Id));
            db.Tables.Remove(table);
            await db.SaveChangesAsync(token);
            if (await FormContract.ConflictAsync(db, table.Id, token) is { } dependency)
                return Results.Conflict(new { errors = new[] { dependency } });
            await tx.CommitAsync(token);
            await RecordIndexes.DropForAsync(db, table.Fields);
            return Results.Ok(new { deleted = table.Id });
        });

        app.MapPost("/api/_admin/proxy/operations", async (HttpClient http, JsonObject body) =>
        {
            var specUrl = body["specUrl"] is JsonValue sv && sv.TryGetValue<string>(out var s) ? s.Trim() : "";
            if (!Uri.TryCreate(specUrl, UriKind.Absolute, out var _)) return Results.BadRequest(new { errors = new[] { "A valid spec URL is required." } });
            var (ops, serverUrl, err) = await OpenApiProxy.FetchOperationsAsync(http, specUrl);
            if (err != null) return Results.BadRequest(new { errors = new[] { err } });
            return Results.Ok(new { serverUrl, operations = ops });
        }).WithRequestTimeout(Timeouts.Long);

        app.MapPost("/api/_admin/proxy/create", async (AppDbContext db, HttpClient http, JsonObject body) =>
        {
            var name = body["name"] is JsonValue nv && nv.TryGetValue<string>(out var n) ? n.Trim() : "";
            var specUrl = body["specUrl"] is JsonValue sv && sv.TryGetValue<string>(out var s) ? s.Trim() : "";
            var path = body["path"] is JsonValue pv && pv.TryGetValue<string>(out var p) ? p : "";
            var method = body["method"] is JsonValue mv && mv.TryGetValue<string>(out var m) ? m.Trim().ToUpperInvariant() : "POST";
            var token = body["token"] is JsonValue tv && tv.TryGetValue<string>(out var tok) ? tok.Trim() : "";
            var pathParams = body["pathParams"] as JsonObject ?? new JsonObject();

            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { errors = new[] { "Table name is required." } });
            if (!Uri.TryCreate(specUrl, UriKind.Absolute, out var _)) return Results.BadRequest(new { errors = new[] { "A valid spec URL is required." } });

            var (ops, baseUrl, err) = await OpenApiProxy.FetchOperationsAsync(http, specUrl);
            if (err != null) return Results.BadRequest(new { errors = new[] { err } });
            var op = ops.FirstOrDefault(o => o.Path == path && o.Method == method);
            if (op == null) return Results.BadRequest(new { errors = new[] { "Selected operation was not found in the spec." } });
            var target = OpenApiProxy.SubstitutePath(op, pathParams);
            if (target.Contains('{')) return Results.BadRequest(new { errors = new[] { "Enter a value for every path parameter." } });
            var fullUrl = baseUrl + target;

            var readOp = ops.FirstOrDefault(o => o.Path == path && o.Method == "GET") ?? (method == "GET" ? op : null);
            var readUrl = readOp is null ? "" : fullUrl;

            var table = new TableDefinition
            {
                Id = Ids.NewShortId(12),
                Name = name,
                IsProxy = true,
                ProxyUrl = fullUrl,
                ProxyMethod = method,
                ProxyTokenProtected = token.Length > 0 ? Secrets.Protect(token) : "",
                ProxyReadUrl = readUrl,
                ProxyQueryJson = JsonSerializer.Serialize(readOp?.QueryParams ?? new List<string>()),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            var props = op.Props;
            string? sampleError = null;
            var inferredFromSample = false;
            if (props.Count == 0 && !string.IsNullOrEmpty(readUrl))
            {
                (props, sampleError) = await OpenApiProxy.SampleFieldsAsync(http, readUrl, token);
                inferredFromSample = props.Count > 0;
            }
            if (props.Count == 0)
                return Results.BadRequest(new { errors = new[] { sampleError ?? "The spec declares no fields for this operation and no sample record could be read. Import cannot infer a schema." } });

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var position = 0;
            foreach (var prop in props)
            {
                // OData annotations such as @odata.etag describe the record and are not part of it.
                if (prop.Name.Contains('@') || !used.Add(prop.Name)) continue;
                table.Fields.Add(new FieldDefinition
                {
                    Id = Ids.NewShortId(12),
                    Name = prop.Name,
                    DataType = OpenApiProxy.MapFieldType(prop),
                    OptionsJson = prop.EnumValues.Count > 0 ? JsonSerializer.Serialize(prop.EnumValues) : "[]",
                    IsRequired = prop.Required,
                    Position = position++
                });
            }
            var names = await db.Tables.Select(t => t.Name).ToListAsync();
            var tableErrors = FieldValidation.ValidateTable(table, names);
            if (tableErrors.Count > 0) return Results.BadRequest(new { errors = tableErrors });

            db.Tables.Add(table);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                Table = ApiDtos.TableDto(table),
                InferredFromSample = inferredFromSample,
                FieldCount = table.Fields.Count
            });
        }).WithRequestTimeout(Timeouts.Long);

        app.MapPost("/api/_admin/tables/import", async (AppDbContext db, HttpContext ctx) =>
        {
            if (!ctx.Request.HasFormContentType) return Results.BadRequest(new { errors = new[] { "Upload the file as multipart/form-data." } });
            var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
            var file = form.Files["file"];
            if (file is null || file.Length == 0) return Results.BadRequest(new { errors = new[] { "Choose a file to import." } });

            var (rows, parseError) = await ReadUploadAsync(file, ctx.RequestAborted);
            if (parseError != null) return Results.BadRequest(new { errors = new[] { parseError } });

            var props = DefinitionImport.InferFields(rows);
            if (props.Count == 0) return Results.BadRequest(new { errors = new[] { "The file has no columns to import." } });

            var name = form["name"].ToString().Trim();
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(file.FileName).Trim();
            var withRecords = form["withRecords"].ToString() is "true" or "1";

            var table = new TableDefinition { Id = Ids.NewShortId(12), Name = name, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            foreach (var field in DefinitionImport.ToFields(props))
            {
                field.Id = Ids.NewShortId(12);
                field.TableId = table.Id;
                table.Fields.Add(field);
            }

            var existing = await db.Tables.Select(t => t.Name).ToListAsync();
            List<string> tableErrors = [.. FieldValidation.ValidateTable(table, existing)];
            tableErrors.AddRange(FieldErrors(db, table));

            if (form["preview"].ToString() is "true" or "1")
                return Results.Ok(new
                {
                    Preview = true,
                    table.Name,
                    RowCount = rows.Count,
                    Fields = table.Fields.OrderBy(f => f.Position).Select(f => new { f.Name, f.Label, f.DataType, f.IsRequired, f.OptionsJson }),
                    Sample = rows.Take(5).Select(r => DefinitionImport.MapRow(r, table.Fields)),
                    Errors = tableErrors
                });

            if (tableErrors.Count > 0) return Results.BadRequest(new { errors = tableErrors });

            var records = new List<Record>();
            if (withRecords)
            {
                var (prepared, rowErrors) = await DefinitionImport.PrepareRowsAsync(db, table, table.Fields.ToList(), rows);
                if (rowErrors.Count > 0) return Results.BadRequest(new { errors = RowErrorText(rowErrors) });
                records.AddRange(prepared.Select(obj => new Record
                {
                    TableId = table.Id,
                    Id = Ids.NewShortId(12),
                    JsonData = obj.ToJsonString(),
                    CreatedAt = DateTime.UtcNow
                }));
            }

            db.Tables.Add(table);
            db.Records.AddRange(records);
            await db.SaveChangesAsync();
            await RecordIndexes.SyncAsync(db, table);
            return Results.Ok(new { Table = ApiDtos.TableDto(table), FieldCount = table.Fields.Count, RecordCount = records.Count });
        }).WithRequestTimeout(Timeouts.Long);

        app.MapPost("/api/_admin/tables/{publicId}/records/import", async (AppDbContext db, HttpContext ctx, string publicId) =>
        {
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == publicId);
            if (table == null) return Results.NotFound();
            if (table.IsProxy) return Results.BadRequest(new { errors = new[] { "Proxy tables store nothing locally and cannot be written to." } });
            if (!ctx.Request.HasFormContentType) return Results.BadRequest(new { errors = new[] { "Upload the file as multipart/form-data." } });

            var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
            var file = form.Files["file"];
            if (file is null || file.Length == 0) return Results.BadRequest(new { errors = new[] { "Choose a file to import." } });

            var (rows, parseError) = await ReadUploadAsync(file, ctx.RequestAborted);
            if (parseError != null) return Results.BadRequest(new { errors = new[] { parseError } });

            var fields = table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();

            var matched = DefinitionImport.ColumnMap.For(rows, fields.Where(f => !FieldTypes.Of(f).Computed).ToList()).MatchedFields;
            if (matched.Count == 0)
            {
                var headers = rows[0].Select(kv => kv.Key).Take(8);
                return Results.BadRequest(new { errors = new[] { $"None of the file's columns ({string.Join(", ", headers)}) match a field on this table." } });
            }

            var (prepared, rowErrors) = await DefinitionImport.PrepareRowsAsync(db, table, fields, rows);
            if (rowErrors.Count > 0) return Results.BadRequest(new { errors = RowErrorText(rowErrors) });

            var now = DateTime.UtcNow;
            db.Records.AddRange(prepared.Select(obj => new Record
            {
                TableId = table.Id,
                Id = Ids.NewShortId(12),
                JsonData = obj.ToJsonString(),
                CreatedAt = now
            }));
            await db.SaveChangesAsync();
            return Results.Ok(new { Imported = prepared.Count, Fields = matched });
        }).WithRequestTimeout(Timeouts.Long);

        app.MapPost("/api/_admin/validate-expression", async (AppDbContext db, JsonObject body) =>
        {
            if (body["expression"] is not JsonValue ev || !ev.TryGetValue<string>(out var expr))
                return Results.BadRequest(new { valid = false, errors = new[] { "expression is required." }, referencedFields = Array.Empty<string>(), sampleOutput = "" });
            var fields = new List<string>();
            if (body["fieldNames"] is JsonArray arr)
                foreach (var item in arr)
                    if (item is JsonValue fj && fj.TryGetValue<string>(out var name)) fields.Add(name);
            var r = JsExpr.Validate(expr, fields);
            if (!r.Valid)
                return Results.Ok(new { valid = false, errors = r.Errors, referencedFields = r.ReferencedFields, sampleOutput = "" });

            if (body["sample"] is JsonObject sample)
            {
                try
                {
                    var value = JsExpr.Evaluate(expr, key => sample[key]);
                    return Results.Ok(new { valid = true, sampleOutput = JsExpr.FormatSample(value), visible = JsExpr.AsBool(value) });
                }
                catch (Exception ex) when (ex is FormatException or ArgumentException or ArithmeticException)
                {
                    return Results.Ok(new { valid = false, sampleOutput = "", visible = false });
                }
            }

            var sampleOutput = "";
            if (body["tableId"] is JsonValue tv && tv.TryGetValue<string>(out var tpid) && r.ReferencedFields.Count > 0)
            {
                var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == tpid);
                if (table != null)
                {
                    var byName = table.Fields.ToDictionary(f => f.Name, f => f);
                    var samples = new Dictionary<string, JsonNode?>();
                    foreach (var fn in r.ReferencedFields)
                        samples[fn] = byName.TryGetValue(fn, out var f) ? JsExpr.SampleValue(f.DataType, f.OptionsJson) : JsonValue.Create("Sample");
                    try
                    {
                        var val = JsExpr.Evaluate(expr, name => samples.TryGetValue(name, out var v) ? v : null);
                        sampleOutput = JsExpr.FormatSample(val);
                    }
                    catch (Exception) { }
                }
            }
            return Results.Ok(new { valid = true, errors = r.Errors, referencedFields = r.ReferencedFields, sampleOutput });
        });

        app.MapPost("/api/_admin/validate-field", async (AppDbContext db, JsonObject body) =>
        {
            var name = body["name"] is JsonValue nv && nv.TryGetValue<string>(out var n) ? n : "";
            var dataType = body["dataType"] is JsonValue dv && dv.TryGetValue<string>(out var d) ? d : "";
            var expression = body["expression"] is JsonValue ev2 && ev2.TryGetValue<string>(out var e) ? e : "";
            var optionsJson = body["optionsJson"] is JsonValue ov && ov.TryGetValue<string>(out var o) ? o : "[]";
            var isRequired = body["isRequired"] is JsonValue bv && bv.TryGetValue<bool>(out var b) && b;
            var pattern = body["pattern"] is JsonValue pv && pv.TryGetValue<string>(out var pat) ? pat : "";
            var validationExpr = body["validationExpr"] is JsonValue vev && vev.TryGetValue<string>(out var vexpr) ? vexpr : "";
            var validationMessage = body["validationMessage"] is JsonValue vmv && vmv.TryGetValue<string>(out var vmsg) ? vmsg : "";
            var scale = body["scale"] is JsonValue scv && scv.TryGetValue<int>(out var scn) ? scn : (int?)null;
            var isHidden = body["isHidden"] is JsonValue hv && hv.TryGetValue<bool>(out var h) && h;
            var isUnique = body["isUnique"] is JsonValue uv2 && uv2.TryGetValue<bool>(out var u2) && u2;
            var isIdentifier = body["isIdentifier"] is JsonValue iv2 && iv2.TryGetValue<bool>(out var i2) && i2;
            var isSensitive = body["isSensitive"] is JsonValue sv && sv.TryGetValue<bool>(out var s2) && s2;
            var fieldId = body["fieldId"] is JsonValue fv && fv.TryGetValue<string>(out var fid) ? fid : null;
            var tableId = body["tableId"] is JsonValue tv && tv.TryGetValue<string>(out var tpid) ? tpid : "";

            if (string.IsNullOrWhiteSpace(tableId)) return Results.BadRequest(new { valid = false, errors = new[] { "A table must be selected to validate a field." } });
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == tableId);
            if (table == null) return Results.NotFound();

            var allNames = table.Fields.Select(f => f.Name).Append(name).Distinct().ToList();
            var others = table.Fields
                .Where(f => fieldId == null || string.IsNullOrEmpty(fieldId) || f.Id != fieldId)
                .Select(f => f.Name)
                .ToList();

            var field = new FieldDefinition { Name = name, DataType = dataType, Expression = expression, OptionsJson = optionsJson, IsRequired = isRequired, Pattern = pattern, ValidationExpr = validationExpr, ValidationMessage = validationMessage, Scale = scale, IsHidden = isHidden, IsUnique = isUnique, IsIdentifier = isIdentifier, IsSensitive = isSensitive };
            var errs = FieldValidation.ValidateFieldDefinition(field, others, allNames, tpid => db.Tables.Any(t => t.Id == tpid && !t.IsProxy));
            if (errs.Count > 0) return Results.Ok(new { valid = false, errors = errs, dataType = field.DataType });

            var stored = table.Fields.FirstOrDefault(f => f.Id == fieldId);
            if (field.Name != stored?.Name && FieldValidation.ReservedNameProblem(table, field.Name) is { } reserved)
                return Results.Ok(new { valid = false, errors = new[] { reserved }, dataType = field.DataType });
            if (RecordAccess.SensitiveProblem([.. table.Fields.Where(f => f != stored), field]) is { } sensitiveProblem)
                return Results.Ok(new { valid = false, errors = new[] { sensitiveProblem }, dataType = field.DataType });
            var conflicts = await RecordEngine.ConstraintErrorsAsync(db, table, field, stored?.Name);
            if (conflicts.Count > 0) return Results.Ok(new { valid = false, errors = conflicts, dataType = field.DataType });

            var referenced = Array.Empty<string>();
            if (field.DataType is "calculated" or "derived")
            {
                var vr = JsExpr.Validate(field.Expression, allNames);
                referenced = vr.ReferencedFields.ToArray();
            }
            return Results.Ok(new { valid = true, errors = Array.Empty<string>(), dataType = field.DataType, referencedFields = referenced });
        });

        app.MapGet("/api/_admin/tables/{publicId}/records", async (AppDbContext db, string publicId, string? q, string? sort, string? order, int? page, int? pageSize, CancellationToken ct) =>
        {
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == publicId);
            if (table == null) return Results.NotFound();

            var fields = table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();
            var sortField = fields.FirstOrDefault(f => f.Name == sort && !f.IsSensitive);
            var descending = !string.Equals(order, "asc", StringComparison.OrdinalIgnoreCase);

            var result = await QueryEngine.ListAsync(db, table, Array.Empty<FieldDefinition>(), sortField, descending, q, page ?? 1, pageSize ?? 50, ct: ct);
            return Results.Ok(new
            {
                rows = result.Records.Select(r => ApiDtos.ConsoleRecordDto(r, fields)),
                result.Page,
                result.PageSize,
                result.Total,
                result.TotalPages,
                result.HasMore,
                result.CountExact
            });
        });

        app.MapPost("/api/_admin/tables/{publicId}/records", async (AppDbContext db, HttpContext ctx, string publicId) =>
        {
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == publicId);
            if (table == null) return Results.NotFound();
            if (table.IsProxy) return Results.BadRequest(new { errors = new[] { "Proxy tables store nothing locally and cannot be written to." } });

            var fields = table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();
            var (body, formErrors) = await MultipartRecord.FromRequestAsync(ctx, fields);
            if (formErrors.Count > 0) return Results.BadRequest(new { errors = formErrors });
            await using var tx = await db.Database.BeginTransactionAsync();
            var outcome = await RecordEngine.PrepareAsync(db, table, fields, body);
            if (outcome.HasErrors) return Results.BadRequest(new { errors = outcome.Errors, invalid = outcome.InvalidFields });
            await MultipartRecord.SaveFilesAsync(ctx, body);

            var record = new Record
            {
                TableId = table.Id,
                Id = Ids.NewShortId(12),
                JsonData = body.ToJsonString(),
                CreatedAt = DateTime.UtcNow
            };
            db.Records.Add(record);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Created($"/api/_admin/tables/{publicId}/records/{record.Id}", ApiDtos.ConsoleRecordDto(record, fields));
        }).WithRequestTimeout(Timeouts.Long);

        app.MapGet("/api/_admin/tables/{publicId}/records/{rid}", async (AppDbContext db, string publicId, string rid, CancellationToken ct) =>
        {
            var record = await db.Records.AsNoTracking().FirstOrDefaultAsync(r => r.Id == rid && r.TableId == publicId, ct);
            if (record == null) return Results.NotFound();
            return Results.Ok(ApiDtos.ConsoleRecordDto(record, await db.Fields.AsNoTracking().Where(f => f.TableId == publicId).ToListAsync(ct)));
        });

        app.MapPost("/api/_admin/tables/{publicId}/records/{rid}/reveal", async (AppDbContext db, HttpContext ctx, string publicId, string rid, JsonObject body, CancellationToken ct) =>
        {
            var name = body["field"] is JsonValue v && v.TryGetValue<string>(out var n) ? n : "";
            var table = await db.Tables.AsNoTracking().Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == publicId, ct);
            var record = await db.Records.AsNoTracking().FirstOrDefaultAsync(r => r.Id == rid && r.TableId == publicId, ct);
            if (record == null || table?.Fields.Find(f => f.Name == name && f.IsSensitive && !FieldTypes.Of(f).Secret) == null) return Results.NotFound();
            AuditLogMiddleware.Note(ctx, $"Showed {name} of record {rid}", table: table.Name);
            return Results.Ok(new { value = JsonNode.Parse(record.JsonData)?[name] });
        });

        app.MapPatch("/api/_admin/tables/{publicId}/records/{rid}", async (AppDbContext db, HttpContext ctx, string publicId, string rid) =>
        {
            var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == publicId);
            if (table == null) return Results.NotFound();
            if (table.IsProxy) return Results.BadRequest(new { errors = new[] { "Proxy tables store nothing locally, there is no record to edit." } });

            var record = await db.Records.FirstOrDefaultAsync(r => r.Id == rid && r.TableId == table.Id);
            if (record == null) return Results.NotFound();

            var fields = table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).ToList();
            var (patch, formErrors) = await MultipartRecord.FromRequestAsync(ctx, fields);
            if (formErrors.Count > 0) return Results.BadRequest(new { errors = formErrors });
            await using var tx = await db.Database.BeginTransactionAsync();
            var (merged, outcome) = await RecordEngine.ApplyUpdateAsync(db, table, fields, record, patch, replace: false);
            if (outcome.HasErrors) return Results.BadRequest(new { errors = outcome.Errors });
            await MultipartRecord.SaveFilesAsync(ctx, merged);

            record.JsonData = merged.ToJsonString();
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(ApiDtos.ConsoleRecordDto(record, fields));
        }).WithRequestTimeout(Timeouts.Long);

        app.MapDelete("/api/_admin/tables/{publicId}/records/{rid}", async (AppDbContext db, string publicId, string rid) =>
        {
            var table = await db.Tables.FirstOrDefaultAsync(t => t.Id == publicId);
            if (table == null) return Results.NotFound();
            var record = await db.Records.FirstOrDefaultAsync(r => r.Id == rid && r.TableId == table.Id);
            if (record == null) return Results.NotFound();
            db.Records.Remove(record);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = record.Id });
        });
    }

    internal static async Task<List<string>> CreateProblemsAsync(AppDbContext db, TableDefinition table)
    {
        var names = await db.Tables.Select(t => t.Name).ToListAsync();
        List<string> errs = [.. FieldValidation.ValidateTable(table, names)];
        if (await ApiNameTakenAsync(db, table) is { } taken) errs.Add(taken);
        errs.AddRange(FieldErrors(db, table));
        table.ScopeField = table.ScopeField.Trim();
        if (table.IsProxy && table.ScopeField.Length > 0)
            errs.Add("A proxy table stores nothing here, so it cannot be scoped per customer.");
        else if (RecordAccess.ScopeProblem(table.ScopeField, table.Fields.ToList()) is { } scopeProblem)
            errs.Add(scopeProblem);
        foreach (var field in table.Fields)
        {
            field.ReadRule = field.ReadRule.Trim();
            field.WriteRule = field.WriteRule.Trim();
            if (await RecordAccess.FieldRuleProblemAsync(db, table, table.Fields.ToList(), field) is { } fieldRuleProblem)
                errs.Add(fieldRuleProblem);
        }
        if (RecordAccess.SensitiveProblem(table.Fields) is { } sensitiveProblem) errs.Add(sensitiveProblem);
        if (errs.Count > 0) return errs;

        foreach (var (_, permission) in RecordAccess.RuleKeys)
            RecordAccess.Assign(table, permission, RecordAccess.RuleFor(table, permission)?.Trim() ?? "");
        if (await RecordAccess.TableRulesProblemAsync(db, table) is { } problem) errs.Add(problem);
        return errs;
    }

    private static async Task<string?> ApiNameTakenAsync(AppDbContext db, TableDefinition table) =>
        table.ApiName.Length > 0 && await db.Tables.Where(t => t.Id != table.Id && t.ApiName == table.ApiName).Select(t => t.Name).FirstOrDefaultAsync() is { } other
            ? $"The API name '{table.ApiName}' is already used by the table '{other}'. Choose another name."
            : null;

    private static async Task RenameReferencesAsync(AppDbContext db, TableDefinition table, string from, string to, CancellationToken token)
    {
        foreach (var field in table.Fields)
        {
            field.Expression = JsExpr.RenameField(field.Expression, from, to);
            field.ValidationExpr = JsExpr.RenameField(field.ValidationExpr, from, to);
            field.ReadRule = RecordAccess.RenameField(field.ReadRule, from, to);
            field.WriteRule = RecordAccess.RenameField(field.WriteRule, from, to);
            if (FieldValidation.NormalizeType(field.DataType) == "slug" && FieldValidation.SlugSourceField(field.OptionsJson) == from)
                field.OptionsJson = new JsonObject { ["sourceField"] = to }.ToJsonString();
        }
        foreach (var (_, permission) in RecordAccess.RuleKeys)
            RecordAccess.Assign(table, permission, RecordAccess.RenameField(RecordAccess.RuleFor(table, permission), from, to));
        foreach (var clone in await db.Clones.Where(c => c.TableId == table.Id && c.KeyField == from).ToListAsync(token)) clone.KeyField = to;
        await FormFields.RenameAsync(db, table, from, to, token);
    }

    internal static List<string> FieldErrors(AppDbContext db, TableDefinition table)
    {
        var all = table.Fields.Select(f => f.Name).ToList();
        var errs = new List<string>();
        for (var i = 0; i < table.Fields.Count; i++)
        {
            var others = table.Fields.Where((_, j) => j != i).Select(f => f.Name).ToList();
            if (FieldValidation.ReservedNameProblem(table, table.Fields[i].Name) is { } reserved) errs.Add(reserved);
            errs.AddRange(FieldValidation.ValidateFieldDefinition(table.Fields[i], others, all, tpid => db.Tables.Any(t => t.Id == tpid && !t.IsProxy)));
        }
        return errs;
    }

    private static async Task<(IReadOnlyList<System.Text.Json.Nodes.JsonObject> Rows, string? Error)> ReadUploadAsync(IFormFile file, CancellationToken ct)
    {
        if (file.Length > DefinitionImport.MaxBytes)
            return ([], $"The file is larger than {DefinitionImport.MaxBytes / (1024 * 1024)} MB. Split it and import the parts.");
        using var buffer = new MemoryStream();
        await using (var stream = file.OpenReadStream()) await stream.CopyToAsync(buffer, ct);
        return DefinitionImport.Parse(buffer.ToArray(), file.FileName);
    }

    private static List<string> RowErrorText(IReadOnlyList<DefinitionImport.RowError> rowErrors)
    {
        var lines = new List<string> { "Could not import the rows. Nothing was saved." };
        lines.AddRange(rowErrors.Select(e => $"Row {e.Row}: {string.Join(" ", e.Errors)}"));
        return lines;
    }
}
