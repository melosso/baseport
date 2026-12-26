using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

internal static class FormSubmission
{
    internal const string HourlyLimit = "hourlyLimit";

    // Call inside the write transaction, so parallel submissions cannot pass the limit together.
    internal static async Task<IResult?> LimitRefusalAsync(AppDbContext db, HttpContext ctx, FormConfig form, CancellationToken ct)
    {
        if (QueryEngine.ParseConfig(form.ConfigJson)[HourlyLimit] is not { } value) return null;
        var since = DateTime.UtcNow.AddHours(-1);
        var recent = await db.SubmissionReceipts.CountAsync(r => r.FormId == form.Id && r.ResultTag == null && r.CreatedAt > since, ct);
        if (recent < value.GetValue<int>()) return null;
        AuditLogMiddleware.Note(ctx, "Hourly form limit reached");
        ctx.Response.Headers.RetryAfter = "3600";
        return ApiProblems.Write(ctx, ApiProblem.TooManyRequests, "This form has reached its hourly limit. Try again later.");
    }

    internal sealed record Result(SubmissionReceipt? Receipt, IResult? Error, long AddedBytes = 0);

    internal static async Task SaveRecordAsync(AppDbContext db, FormConfig form, TableDefinition table, string id, JsonObject obj, CancellationToken ct, string? actorId = null)
    {
        var row = new Record { TableId = table.Id, Id = id, JsonData = obj.ToJsonString(), CreatedAt = DateTime.UtcNow };
        db.Records.Add(row);
        // Use the versions rechecked inside this transaction, even during an action cache reload.
        var contract = FormContract.Read(form.ContractJson);
        using var guard = contract == null ? null : ActionTriggerGuard.Suppress();
        if (contract != null)
            await ActionEngine.EnqueueFormRunsAsync(db, contract, row, ActionTriggers.OnCreate, actorId, ct);
        if (db.SubmissionReceipts.Local.SingleOrDefault() is { } receipt) ActionEngine.Correlate(db, receipt);
        await db.SaveChangesAsync(ct);
    }

    internal static async Task<IResult?> PrepareSubmissionAsync(AppDbContext db, HttpContext ctx, TableDefinition table,
        List<FieldDefinition> fields, JsonObject obj, AccessCaller caller, string? replayId = null,
        IReadOnlyList<FieldDefinition>? inputs = null, string? componentId = null, int? rowIndex = null)
    {
        if (table.ScopeField.Length > 0)
        {
            if (caller.Scope is null) return ApiProblems.Write(ctx, ApiProblem.Forbidden, "This form requires a customer scope.");
            // A client value must never influence _REQ_ in a field rule before the engine stamps the scope.
            obj.Remove(table.ScopeField);
        }
        if (await RecordAccess.WriteRefusalAsync(db, table, fields, caller, obj) is not null)
            return ApiProblems.Write(ctx, ApiProblem.Forbidden, "You cannot set one or more fields on this form.");
        var outcome = await RecordEngine.PrepareAsync(db, table, fields, obj, excludeRecordId: replayId, scope: caller.Scope, referenceCaller: caller);
        if (outcome.HasErrors)
        {
            if (inputs is null) return Results.BadRequest(new { errors = outcome.Errors, invalid = outcome.InvalidFields });
            if (outcome.InvalidFields.Any(name => !inputs.Any(f => f.Name == name)))
                return ApiProblems.Write(ctx, ApiProblem.Unprocessable, "A server-controlled field is invalid. Contact the form owner.");
            return ApiProblems.Write(ctx, ApiProblem.Unprocessable, outcome.Errors[0], outcome.Errors, outcome.InvalidFields,
                componentId is null ? null : new Dictionary<string, object?> { ["componentId"] = componentId, ["rowIndex"] = rowIndex });
        }
        if (!await RecordAccess.AllowsAsync(db, table, fields, Permission.Create, caller, request: obj))
            return ApiProblems.Write(ctx, ApiProblem.Forbidden, "You cannot submit this form.");
        if (inputs is null) await MultipartRecord.SaveFilesAsync(ctx, obj);
        return null;
    }

    internal static IResult RowCount(HttpContext ctx, FormPlan.Child component, string message) =>
        ApiProblems.Write(ctx, ApiProblem.Unprocessable, message, [message], extensions: new Dictionary<string, object?> { ["componentId"] = component.ComponentId });

    internal static async Task<Result> SaveAsync(AppDbContext db, HttpContext ctx, FormEndpoints.PublishedForm published,
        SubmissionRequest request, List<FormAttachment> installed, CancellationToken ct)
    {
        var (form, table, fields, plan) = published;
        var caller = published.Caller;
        Result Fail(ApiProblem problem, string message) => new(null, ApiProblems.Write(ctx, problem, message));
        var previous = await db.SubmissionReceipts.AsNoTracking().SingleOrDefaultAsync(r => r.KeyHash == request.KeyHash, ct);
        if (previous is not null && previous.Digest != request.Digest)
            return Fail(ApiProblem.Conflict, "This key already belongs to a different submission.");
        if (previous != null && published.Policy != null &&
            !await RecordAccess.AllowsAsync(db, table, fields, Permission.Read, caller, previous.RecordId)) return new(null, Results.NotFound());
        if (previous is null && await LimitRefusalAsync(db, ctx, form, ct) is { } full) return new(null, full);
        if (request.Children.Any(p => !plan.Children.Any(c => c.ComponentId == p.Key)))
            return Fail(ApiProblem.BadRequest, "Unknown child component.");

        var parent = request.Parent;
        var inputs = fields.Where(f => plan.Renders(f) && FormPlan.Editable(f) && f.Name != table.ScopeField).ToList();
        FormPlan.KeepInputs(parent, inputs);
        var fileFields = inputs.Where(f => FieldValidation.NormalizeType(f.DataType) == "file").ToArray();
        if (fileFields.Any(f => parent[f.Name] is not null)) return Fail(ApiProblem.BadRequest, "Upload files as separate parts.");
        var parentId = previous?.RecordId ?? Ids.NewShortId(12);
        var contract = FormContract.Read(form.ContractJson);
        var attachments = new List<(FormAttachment File, byte[] Content, FilePolicy? Policy)>();
        foreach (var upload in request.Files)
        {
            var field = fileFields.FirstOrDefault(f => f.Name == upload.Field);
            if (field is null) return Fail(ApiProblem.BadRequest, "Unknown file input.");
            var file = new FormAttachment
            {
                RecordId = parentId,
                FormId = form.Id,
                FieldId = field.Id,
                OwnerId = caller.Id,
                Name = upload.Name
            };
            FilePolicy? policy = null;
            if (FormFiles.StorageOf(contract, field.Id) is { } storage)
            {
                policy = await FormFiles.PolicyAsync(db, storage, ct);
                if (policy is null) return Fail(ApiProblem.ServiceUnavailable, "File storage is unavailable. Contact the form owner.");
                if (FormFiles.Problem(policy, upload.Name, upload.Content) is { } invalid)
                    return new(null, ApiProblems.Write(ctx, ApiProblem.Unprocessable, invalid, [invalid], [field.Name]));
            }
            if (previous is not null)
            {
                var id = await db.FormAttachments.Where(a => a.RecordId == parentId && a.FieldId == field.Id)
                    .Select(a => a.Id).SingleOrDefaultAsync(ct);
                if (id is not null) file.Id = id;
            }
            parent[field.Name] = file.Path;
            attachments.Add((file, upload.Content, policy));
        }

        if (!plan.ApplyConditions(parent, inputs)) return new(null, Results.NotFound());
        // Record preparation reapplies table defaults, including those on inactive fields.
        foreach (var block in plan.Children)
            if (request.Children[block.ComponentId] is JsonArray { Count: > 0 } && !plan.ChildActive(block, parent))
                return Fail(ApiProblem.BadRequest, "This child component is inactive.");
        published.Policy?.Stamp(parent, caller);
        attachments.RemoveAll(a => parent[fields.First(f => f.Id == a.File.FieldId).Name]?.ToString() != a.File.Path);
        OrderPricing.Amounts? amounts = null;
        if (previous is null && published.Pricing is { } pricing)
        {
            (amounts, var invalid) = await pricing.PriceAsync(db, plan, caller, pricing.Requests(request.Children), ct);
            if (amounts is null) return new(null, OrderPricing.Write(ctx, invalid!, pricing.Component));
            if (OrderPricing.Refusal(ctx, form, caller, amounts) is { } review) return new(null, review);
            foreach (var (name, value) in pricing.Stamp(amounts)) parent[name] = value?.DeepClone();
        }
        var bytes = previous is null ? attachments.Sum(a => a.Content.LongLength) : 0;
        if (bytes > 0)
        {
            await FileStore.CountPrivateAsync(db, ct);
            if (FileStore.CapacityProblem(bytes) is { } problem) return Fail(ApiProblem.InsufficientStorage, problem.Message);
        }

        // A replay follows the same permission and reference checks, excluding its own rows from uniqueness checks.
        if (await PrepareSubmissionAsync(db, ctx, table, fields, parent, caller, previous?.RecordId, inputs) is { } refusal)
            return new(null, refusal);
        if (previous is null)
        {
            foreach (var (file, content, policy) in attachments)
            {
                await FormFiles.StoreAsync(file, content, policy, installed, ct);
                db.FormAttachments.Add(file);
            }
            await SaveRecordAsync(db, form, table, parentId, parent, ct, caller.Id);
        }

        var rowIds = previous is null ? new List<string>() : JsonSerializer.Deserialize<List<string>>(previous.RowIdsJson)!;
        var position = 0;
        foreach (var component in plan.Children)
        {
            var (child, childFields, block) = await FormEndpoints.ChildTableBlockAsync(db, table, component, ct);
            if (child is null || block is null) return new(null, Results.NotFound());
            var rows = request.Children[component.ComponentId] as JsonArray ?? [];
            if (plan.ChildActive(component, parent) && component.CountProblem(rows.Count) is { } count)
                return new(null, RowCount(ctx, component, count));
            if (rows.Count == 0) continue;
            var columns = FormEndpoints.VisibleChildColumns(childFields, block)
                .Where(f => FormPlan.Editable(f) && f.Name != child.ScopeField).ToList();
            for (var index = 0; index < rows.Count; index++)
            {
                var values = rows[index]!.AsObject();
                if (values.ContainsKey(block.RefField.Name)) return Fail(ApiProblem.BadRequest, "The server sets the parent reference.");
                FormPlan.KeepInputs(values, columns);
                if (columns.Any(f => FieldValidation.NormalizeType(f.DataType) == "file" && values[f.Name] is not null))
                    return Fail(ApiProblem.BadRequest, "Attach files to the parent form.");
                if (block.Form?.Plan.ApplyConditions(values, columns) == false) return new(null, Results.NotFound());
                values[block.RefField.Name] = parentId;
                if (amounts != null && published.Pricing!.Component == component.ComponentId)
                    foreach (var (name, value) in published.Pricing.Stamp(amounts.Lines[index])) values[name] = value?.DeepClone();
                var replayId = previous is null ? null : rowIds[position++];
                if (await PrepareSubmissionAsync(db, ctx, child, childFields, values, caller,
                    replayId, columns, component.ComponentId, index) is { } error) return new(null, error);
                if (previous is not null) continue;
                var id = Ids.NewShortId(12);
                await SaveRecordAsync(db, form, child, id, values, ct, caller.Id);
                rowIds.Add(id);
            }
        }

        if (previous is not null) return new(previous, null);
        var receipt = new SubmissionReceipt
        {
            FormId = form.Id,
            PublishedRevision = request.Revision,
            RecordId = parentId,
            ActorId = caller.Id,
            AppReleaseId = published.Placement?.ReleaseId,
            PlacementId = published.Placement?.Id,
            KeyHash = request.KeyHash,
            Digest = request.Digest,
            RowIdsJson = JsonSerializer.Serialize(rowIds)
        };
        db.SubmissionReceipts.Add(receipt);
        ActionEngine.Correlate(db, receipt);
        if (amounts != null) await OrderPricing.AcceptAsync(db, receipt, amounts, ct);
        await db.SaveChangesAsync(ct);
        return new(receipt, null, bytes);
    }
}
