using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PublishedForm = Baseport.FormEndpoints.PublishedForm;

namespace Baseport;

internal static class FormEdits
{
    private sealed record LineSet(FormPlan.Child Component, TableDefinition Table, List<FieldDefinition> Fields,
        FormEndpoints.ChildTableBlock Block, IReadOnlyList<FieldDefinition> Columns, IReadOnlyList<Record> Rows);

    private sealed record Snapshot(Record Parent, IReadOnlyList<LineSet> Lines, bool CanUpdate, string Tag);

    private static IResult Forbidden(HttpContext ctx) => ApiProblems.Write(ctx, ApiProblem.Forbidden, "This change is not permitted.");
    private static IResult Stale(HttpContext ctx) => ApiProblems.Write(ctx, ApiProblem.PreconditionFailed,
        "This record or its lines changed. Reload and review your changes.");

    internal static async Task<IResult> ViewAsync(AppDbContext db, HttpContext ctx, string fpid, string recordId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await FormEndpoints.LoadAsync(db, fpid, ctx) is not { Methods.View: true, Policy: not null } loaded ||
            await ReadAsync(db, loaded, recordId, ct) is not { } state) return Results.NotFound();

        var visible = loaded.Fields.Where(f => loaded.Plan.Renders(f) && FormPlan.Readable(f)).ToList();
        var parent = await ProjectAsync(db, loaded.Table, loaded.Fields, visible, loaded.Caller, state.Parent);
        var readableNames = parent.Select(p => p.Key).ToArray();
        if (!loaded.Plan.ApplyConditions(parent, [])) return Results.NotFound();
        var children = new Dictionary<string, List<object>>();
        var references = visible.Select(f => (Field: f, Id: parent[f.Name]?.ToString() ?? "")).ToList();
        foreach (var set in state.Lines)
        {
            if (!loaded.Plan.ChildActive(set.Component, parent)) continue;
            var rows = new List<object>();
            var readable = await RecordAccess.RedactAsync(db, set.Table, set.Fields, loaded.Caller, set.Rows, ct);
            foreach (var row in readable)
            {
                var data = Project(JsonNode.Parse(row.JsonData)!.AsObject(), set.Columns);
                references.AddRange(set.Columns.Select(f => (f, data[f.Name]?.ToString() ?? "")));
                rows.Add(new { row.Id, Data = data });
            }
            children.Add(set.Component.ComponentId, rows);
        }
        // Leave an empty control available for reactivation without exposing its stored value or a redacted field.
        if (state.CanUpdate)
            foreach (var name in readableNames) parent.TryAdd(name, null);
        var labels = await FormEndpoints.ReferenceLabelsAsync(db, FormContract.Read(loaded.Form.ContractJson)!, loaded.Caller,
            references.Where(r => r.Id.Length > 0 && FieldValidation.NormalizeType(r.Field.DataType) == "reference"), ct);
        var order = loaded.Pricing == null ? null : await OrderPricing.LatestAsync(db, loaded.Form.Id, recordId, ct);
        await tx.CommitAsync(ct);
        ctx.Response.Headers.ETag = state.Tag;
        return Results.Ok(new { recordId, loaded.Form.PublishedRevision, state.CanUpdate, parent, children, labels, order });
    }

    private static async Task<JsonObject> ProjectAsync(AppDbContext db, TableDefinition table, List<FieldDefinition> fields,
        IReadOnlyList<FieldDefinition> selected, AccessCaller caller, Record record)
    {
        var data = JsonNode.Parse(record.JsonData)!.AsObject();
        foreach (var field in selected) data.TryAdd(field.Name, null);
        return Project(await RecordAccess.RedactRowAsync(db, table, fields, caller, data), selected);
    }

    private static JsonObject Project(JsonObject data, IReadOnlyList<FieldDefinition> selected)
    {
        FormPlan.KeepInputs(data, selected);
        foreach (var field in selected.Where(f => string.IsNullOrWhiteSpace(f.ReadRule)))
            data.TryAdd(field.Name, null);
        return data;
    }

    private static async Task<Snapshot?> ReadAsync(AppDbContext db, PublishedForm loaded, string id, CancellationToken ct)
    {
        var (form, table, fields, plan) = loaded;
        var caller = loaded.Caller;
        if (!await RecordAccess.AllowsAsync(db, table, fields, Permission.Read, caller, id)) return null;
        var parent = await db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.TableId == table.Id && r.Id == id, ct);
        if (parent == null) return null;
        var data = JsonNode.Parse(parent.JsonData)!.AsObject();
        var canUpdate = loaded.Methods.Update && loaded.Policy!.Eligible(data) &&
            await RecordAccess.AllowsAsync(db, table, fields, Permission.Update, caller, id, data);

        var lines = new List<LineSet>();
        var remaining = RecordTransactions.MaxOperations - 1;
        foreach (var component in plan.Children)
        {
            var (child, childFields, block) = await FormEndpoints.ChildTableBlockAsync(db, table, component, ct);
            if (child == null || block == null || !string.IsNullOrWhiteSpace(block.RefField.ReadRule)) return null;
            var page = await QueryEngine.ListAsync(db, child, [], null, false, null, 1, remaining,
                [new(block.RefField, "eq", id)], childFields, caller, ct: ct);
            remaining -= page.Records.Count;
            if (page.HasMore || remaining < 0) return null;
            lines.Add(new(component, child, childFields, block, FormEndpoints.VisibleChildColumns(childFields, block), page.Records));
        }

        // Include membership and each stored version, even if an edit touched only a line.
        // Never hash stored values: the visitor could test guesses for a hidden field against the tag.
        var version = JsonSerializer.Serialize(new
        {
            form.Id,
            form.PublishedRevision,
            caller,
            canUpdate,
            rows = lines.SelectMany(s => s.Rows).Prepend(parent).Select(r => new { r.Id, r.UpdatedAt.Ticks })
        });
        return new(parent, lines, canUpdate, $"\"{ActionRunner.Hash(version)}\"");
    }

    private sealed record Prices(OrderPricing.Amounts Amounts, IReadOnlyDictionary<JsonObject, OrderPricing.Line> Changed,
        IReadOnlyList<(Record Row, OrderPricing.Line Line)> Untouched);

    // Prices the lines as they will be stored after the edit. Reports a problem on a changed line by its position in the request.
    private static async Task<(Prices? Prices, OrderPricing.Problem? Problem)> PriceAsync(AppDbContext db, PublishedForm loaded, Snapshot state,
        JsonObject children, CancellationToken ct)
    {
        if (loaded.Pricing is not { } pricing) return (null, null);
        var operations = (children[pricing.Component] as JsonArray ?? []).OfType<JsonObject>().ToArray();
        var requests = new List<OrderPricing.Request>();
        var sources = new List<(Record? Row, JsonObject? Operation)>();
        foreach (var row in state.Lines.First(s => s.Component.ComponentId == pricing.Component).Rows)
        {
            var operation = Array.Find(operations, o => o["id"]?.ToString() == row.Id);
            if (operation?["op"]?.ToString() == "remove") continue;
            var stored = JsonNode.Parse(row.JsonData)!.AsObject();
            JsonNode? Value(string name) => operation?["values"] is JsonObject values && values.ContainsKey(name) ? values[name] : stored[name];
            requests.Add(new(Value(pricing.Product), Value(pricing.Quantity)));
            sources.Add((row, operation));
        }
        foreach (var operation in operations.Where(o => o["op"]?.ToString() == "add"))
        {
            var values = operation["values"] as JsonObject;
            requests.Add(new(values?[pricing.Product], values?[pricing.Quantity]));
            sources.Add((null, operation));
        }
        var (amounts, problem) = await pricing.PriceAsync(db, loaded.Plan, loaded.Caller, requests, ct);
        if (problem is { Row: { } index })
        {
            var position = sources[index].Operation is { } source ? Array.IndexOf(operations, source) : -1;
            return (null, position >= 0 ? problem with { Row = position } : new($"Line {index + 1}: {problem.Message} Change or remove it."));
        }
        if (amounts == null) return (null, problem);
        var changed = new Dictionary<JsonObject, OrderPricing.Line>(ReferenceEqualityComparer.Instance);
        var untouched = new List<(Record, OrderPricing.Line)>();
        for (var i = 0; i < sources.Count; i++)
            if (sources[i].Operation is { } operation) changed[operation] = amounts.Lines[i];
            else untouched.Add((sources[i].Row!, amounts.Lines[i]));
        return (new(amounts, changed, untouched), null);
    }

    internal static async Task<IResult> QuoteAsync(AppDbContext db, HttpContext ctx, string fpid, string recordId, CancellationToken ct)
    {
        if (await FormEndpoints.LoadAsync(db, fpid, ctx) is not { Methods.Update: true, Policy: not null, Pricing: { } pricing } loaded) return Results.NotFound();
        if (!ctx.Request.HasJsonContentType()) return ApiProblems.Write(ctx, ApiProblem.UnsupportedMediaType, "Request a quote without files.");
        var (request, error) = await SubmissionRequest.ReadAsync(ctx, loaded, ct, recordId);
        if (request == null) return error!;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await ReadAsync(db, loaded, recordId, ct) is not { } state) return Results.NotFound();
        if (request.Revision != loaded.Form.PublishedRevision) return FormEndpoints.RevisionConflict(ctx);
        if (ctx.Request.Headers.IfMatch.ToString() != state.Tag) return Stale(ctx);
        if (!state.CanUpdate) return Forbidden(ctx);
        var (prices, problem) = await PriceAsync(db, loaded, state, request.Children, ct);
        return prices == null ? OrderPricing.Write(ctx, problem!, pricing.Component)
            : Results.Ok(pricing.Quote(ctx, loaded.Form, loaded.Caller, prices.Amounts, recordId, state.Tag));
    }

    internal static async Task<IResult> UpdateAsync(AppDbContext db, HttpContext ctx, string fpid, string recordId, CancellationToken ct)
    {
        if (await FormEndpoints.LoadAsync(db, fpid, ctx) is not { Methods.Update: true, Policy: not null } initial ||
            !await RecordAccess.AllowsAsync(db, initial.Table, initial.Fields, Permission.Read, initial.Caller, recordId))
            return Results.NotFound();
        var tag = ctx.Request.Headers.IfMatch.ToString();
        if (!Microsoft.Net.Http.Headers.EntityTagHeaderValue.TryParse(tag, out var supplied) || supplied.IsWeak || supplied.Tag == "*")
            return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Send one strong record ETag in If-Match.");
        var (request, error) = await SubmissionRequest.ReadAsync(ctx, initial, ct, recordId);
        if (request == null) return error!;

        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var installed = new List<FormAttachment>();
        try
        {
            if (await FormEndpoints.LoadAsync(db, fpid, ctx) is not { } loaded || initial.Caller != loaded.Caller)
                return Results.NotFound();
            if (request.Revision != loaded.Form.PublishedRevision || initial.Form.PublishedRevision != request.Revision ||
                loaded.Placement?.ReleaseId != initial.Placement?.ReleaseId)
                return FormEndpoints.RevisionConflict(ctx);
            if (!loaded.Methods.Update || loaded.Policy == null || await ReadAsync(db, loaded, recordId, ct) is not { } state)
                return Results.NotFound();

            var previous = await db.SubmissionReceipts.AsNoTracking().SingleOrDefaultAsync(r => r.KeyHash == request.KeyHash, ct);
            if (previous != null && previous.Digest != request.Digest)
                return ApiProblems.Write(ctx, ApiProblem.Conflict, "This key already belongs to a different edit.");
            if ((previous?.ResultTag ?? tag) != state.Tag) return Stale(ctx);
            if (!state.CanUpdate) return Forbidden(ctx);
            if (previous != null) return await SuccessAsync(previous, loaded);
            if (request.Children.Any(p => !state.Lines.Any(s => s.Component.ComponentId == p.Key)))
                return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Unknown child component.");

            var inputs = loaded.Fields.Where(f => loaded.Plan.Renders(f) && FormPlan.Editable(f) && FormPlan.Readable(f)
                && f.Name != loaded.Table.ScopeField).ToList();
            var patch = request.Parent;
            var (prices, invalidOrder) = await PriceAsync(db, loaded, state, request.Children, ct);
            if (invalidOrder != null) return OrderPricing.Write(ctx, invalidOrder, loaded.Pricing!.Component);
            if (prices != null && OrderPricing.Refusal(ctx, loaded.Form, loaded.Caller, prices.Amounts, recordId, state.Tag) is { } review) return review;
            var delta = 0L;
            var contract = FormContract.Read(loaded.Form.ContractJson);
            if (request.Files.Count > 0) await FileStore.CountPrivateAsync(db, ct);
            var uploads = new List<(FormAttachment File, byte[] Content, FilePolicy? Policy)>();
            foreach (var upload in request.Files)
            {
                var field = inputs.FirstOrDefault(f => f.Name == upload.Field && FieldValidation.NormalizeType(f.DataType) == "file");
                if (field == null || patch.ContainsKey(field.Name)) return Forbidden(ctx);
                FilePolicy? policy = null;
                if (FormFiles.StorageOf(contract, field.Id) is { } storage)
                {
                    policy = await FormFiles.PolicyAsync(db, storage, ct);
                    if (policy == null) return ApiProblems.Write(ctx, ApiProblem.ServiceUnavailable, "File storage is unavailable. Contact the form owner.");
                    if (FormFiles.Problem(policy, upload.Name, upload.Content) is { } invalid)
                        return ApiProblems.Write(ctx, ApiProblem.Unprocessable, invalid, [invalid], [field.Name]);
                }
                var old = await db.FormAttachments.SingleOrDefaultAsync(a => a.FormId == loaded.Form.Id && a.RecordId == recordId && a.FieldId == field.Id, ct);
                if (old != null)
                {
                    if (old.OwnerId != loaded.Caller.Id) return Forbidden(ctx);
                    delta -= old.Size;
                    db.FormAttachments.Remove(old);
                }
                var file = new FormAttachment
                {
                    FormId = loaded.Form.Id,
                    FieldId = field.Id,
                    RecordId = recordId,
                    OwnerId = loaded.Caller.Id,
                    Name = upload.Name
                };
                uploads.Add((file, upload.Content, policy));
                delta += upload.Content.LongLength;
                db.FormAttachments.Add(file);
                patch[field.Name] = file.Path;
            }
            if (delta > 0 && FileStore.CapacityProblem(delta) is { } problem)
                return ApiProblems.Write(ctx, ApiProblem.InsufficientStorage, problem.Message);
            foreach (var (file, content, policy) in uploads)
                await FormFiles.StoreAsync(file, content, policy, installed, ct);
            if (inputs.Any(f => FieldValidation.NormalizeType(f.DataType) == "file" && patch.ContainsKey(f.Name) &&
                !request.Files.Any(file => file.Field == f.Name))) return Forbidden(ctx);

            var active = await ProjectAsync(db, loaded.Table, loaded.Fields, loaded.Fields.Where(f =>
                loaded.Plan.Renders(f) && FormPlan.Readable(f)).ToList(), loaded.Caller, state.Parent);
            if (!loaded.Plan.ApplyConditions(active, [])) return Forbidden(ctx);
            if (!Activate(loaded.Plan, active, patch, inputs)) return Forbidden(ctx);
            if (await ChangeAsync(db, ctx, loaded, loaded.Table, loaded.Fields, inputs, state.Parent, patch, ct, stamp: prices == null ? null : loaded.Pricing!.Stamp(prices.Amounts)) is { } denied) return denied;

            foreach (var set in state.Lines)
            {
                var ops = request.Children[set.Component.ComponentId] as JsonArray ?? [];
                var change = ops.Sum(o => o?["op"]?.ToString() switch { "add" => 1, "remove" => -1, _ => 0 });
                if (loaded.Plan.ChildActive(set.Component, active) && set.Component.CountProblem(set.Rows.Count + change) is { } count)
                    return FormSubmission.RowCount(ctx, set.Component, count);
                if (ops.Count == 0) continue;
                if (!loaded.Plan.ChildActive(set.Component, active)) return Forbidden(ctx);
                if (await LinesAsync(db, ctx, loaded, set, recordId, ops, prices, ct) is { } refusal) return refusal;
            }
            if (prices != null)
            {
                // A revision reprices every line, including the ones this edit left alone.
                var set = state.Lines.First(s => s.Component.ComponentId == loaded.Pricing!.Component);
                foreach (var (row, line) in prices.Untouched)
                    if (await ChangeAsync(db, ctx, loaded, set.Table, set.Fields, [], row, [], ct, stamp: loaded.Pricing!.Stamp(line)) is { } refusal) return refusal;
            }

            var after = await ReadAsync(db, loaded, recordId, ct);
            if (after == null) return Forbidden(ctx);
            var receipt = new SubmissionReceipt
            {
                FormId = loaded.Form.Id,
                RecordId = recordId,
                ActorId = loaded.Caller.Id,
                AppReleaseId = loaded.Placement?.ReleaseId,
                PlacementId = loaded.Placement?.Id,
                PublishedRevision = request.Revision,
                KeyHash = request.KeyHash,
                Digest = request.Digest,
                RowIdsJson = "[]",
                ResultTag = after.Tag
            };
            db.SubmissionReceipts.Add(receipt);
            ActionEngine.Correlate(db, receipt);
            if (prices != null) await OrderPricing.AcceptAsync(db, receipt, prices.Amounts, ct);
            await db.SaveChangesAsync(ct);
            ct.ThrowIfCancellationRequested();
            // An interrupted commit may still have succeeded, so from here only the sweep removes objects.
            installed.Clear();
            await tx.CommitAsync(ct);
            FileStore.AddedPrivate(delta);
            return await SuccessAsync(receipt, loaded);
        }
        finally
        {
            if (db.Database.CurrentTransaction != null) await tx.RollbackAsync(CancellationToken.None);
            FormFiles.Discard(installed);
        }

        async Task<IResult> SuccessAsync(SubmissionReceipt receipt, PublishedForm form)
        {
            ctx.Response.Headers.ETag = receipt.ResultTag;
            var order = form.Pricing == null ? null : await OrderPricing.ForReceiptAsync(db, receipt.Id, ct);
            return Results.Ok(new { success = true, receiptId = receipt.Id, recordId, receipt.PublishedRevision, order });
        }
    }

    // Merges the edit into the stored answers and refuses a value for a field that its condition hides.
    private static bool Activate(FormPlan plan, JsonObject active, JsonObject patch, List<FieldDefinition> inputs)
    {
        foreach (var pair in patch) active[pair.Key] = pair.Value?.DeepClone();
        if (!plan.ApplyConditions(active, inputs, editing: true) || patch.Any(p => !active.ContainsKey(p.Key))) return false;
        // A stored answer from a previously hidden field cannot satisfy a new requirement.
        foreach (var field in inputs)
            if (FormContract.NeedsInput(field) && plan.Bindings[field.Name] != null && !active.ContainsKey(field.Name))
                patch.TryAdd(field.Name, null);
        return true;
    }

    private static async Task<IResult?> ChangeAsync(AppDbContext db, HttpContext ctx, PublishedForm loaded, TableDefinition table,
        List<FieldDefinition> fields, IReadOnlyList<FieldDefinition> inputs, Record row, JsonObject patch, CancellationToken ct, string? componentId = null, int? rowIndex = null, JsonObject? stamp = null)
    {
        if (stamp != null && patch.Count == 0 && JsonNode.Parse(row.JsonData) is JsonObject current &&
            stamp.All(p => OrderPricing.Number(current[p.Key]) == OrderPricing.Number(p.Value))) return null;
        var caller = loaded.Caller;
        var readable = await ProjectAsync(db, table, fields, inputs, caller, row);
        if (patch.Any(p => !readable.ContainsKey(p.Key)) ||
            await RecordAccess.WriteRefusalAsync(db, table, fields, caller, patch, row.Id) != null) return Forbidden(ctx);
        foreach (var (name, value) in stamp ?? []) patch[name] = value?.DeepClone();
        var (merged, outcome) = await RecordEngine.ApplyUpdateAsync(db, table, fields, row, patch, false, caller.Scope, caller);
        if (outcome.HasErrors)
        {
            if (outcome.InvalidFields.Any(name => !readable.ContainsKey(name)))
                return ApiProblems.Write(ctx, ApiProblem.Unprocessable, "The record failed validation.");
            return ApiProblems.Write(ctx, ApiProblem.Unprocessable, outcome.Errors[0], outcome.Errors, outcome.InvalidFields,
                componentId == null ? null : new Dictionary<string, object?> { ["componentId"] = componentId, ["rowIndex"] = rowIndex });
        }
        if (!await RecordAccess.AllowsAsync(db, table, fields, Permission.Update, caller, row.Id, merged)) return Forbidden(ctx);
        if (patch.Count == 0 || JsonNode.DeepEquals(merged, JsonNode.Parse(row.JsonData))) return null;
        db.Records.Attach(row);
        row.JsonData = merged.ToJsonString();
        await SaveAsync(db, loaded, row, ActionTriggers.OnUpdate, ct);
        return null;
    }

    private static async Task<IResult?> LinesAsync(AppDbContext db, HttpContext ctx, PublishedForm loaded, LineSet set,
        string parentId, JsonArray operations, Prices? prices, CancellationToken ct)
    {
        var inputs = set.Columns.Where(f => FormPlan.Editable(f) && f.Name != set.Table.ScopeField &&
            FieldValidation.NormalizeType(f.DataType) != "file").ToList();
        var seen = new HashSet<string>();
        foreach (var item in operations.OfType<JsonObject>())
        {
            var op = item["op"]?.ToString();
            if (op is not ("add" or "change" or "remove") || item.Count != (op == "change" ? 3 : 2) ||
                op != "remove" && item["values"] is not JsonObject || op != "add" && item["id"]?.GetValueKind() != JsonValueKind.String)
                return ApiProblems.Write(ctx, ApiProblem.BadRequest, "Use add with values, change with id and values, or remove with id.");
            var values = item["values"] as JsonObject;
            var stamp = prices != null && set.Component.ComponentId == loaded.Pricing!.Component && prices.Changed.TryGetValue(item, out var price)
                ? loaded.Pricing.Stamp(price) : null;
            if (values != null && values.Any(p => !inputs.Any(f => f.Name == p.Key))) return Forbidden(ctx);
            if (op == "add")
            {
                if (set.Block.Form?.Plan.ApplyConditions(values!, inputs) == false) return Forbidden(ctx);
                values![set.Block.RefField.Name] = parentId;
                foreach (var (name, value) in stamp ?? []) values[name] = value?.DeepClone();
                if (await FormSubmission.PrepareSubmissionAsync(db, ctx, set.Table, set.Fields, values, loaded.Caller,
                    inputs: inputs, componentId: set.Component.ComponentId, rowIndex: operations.IndexOf(item)) is { } error) return error;
                await FormSubmission.SaveRecordAsync(db, loaded.Form, set.Table, Ids.NewShortId(12), values, ct, loaded.Caller.Id);
                continue;
            }

            var id = item["id"]!.ToString();
            if (!seen.Add(id) || set.Rows.FirstOrDefault(r => r.Id == id) is not { } row) return Results.NotFound();
            if (op == "change")
            {
                if (set.Block.Form is { } form)
                {
                    var current = await ProjectAsync(db, set.Table, set.Fields, set.Columns, loaded.Caller, row);
                    if (!form.Plan.ApplyConditions(current, []) || !Activate(form.Plan, current, values!, inputs)) return Forbidden(ctx);
                }
                if (await ChangeAsync(db, ctx, loaded, set.Table, set.Fields, inputs, row, values!, ct, set.Component.ComponentId, operations.IndexOf(item), stamp) is { } error) return error;
            }
            else
            {
                if (!await RecordAccess.AllowsAsync(db, set.Table, set.Fields, Permission.Delete, loaded.Caller, id)) return Forbidden(ctx);
                db.Records.Remove(row);
                await SaveAsync(db, loaded, row, ActionTriggers.OnDelete, ct);
            }
        }
        return null;
    }

    private static async Task SaveAsync(AppDbContext db, PublishedForm loaded, Record row, string trigger, CancellationToken ct)
    {
        using var guard = ActionTriggerGuard.Suppress();
        foreach (var action in FormContract.Read(loaded.Form.ContractJson)!.Workflows.Where(w => w.TableId == row.TableId && w.Trigger == trigger))
            ActionEngine.Enqueue(db, row.TableId, row.Id, trigger, action.ActionId, action.Version, loaded.Caller.Id);
        await db.SaveChangesAsync(ct);
    }
}
