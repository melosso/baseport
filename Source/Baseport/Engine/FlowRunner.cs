using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

// Retrying the same step cannot help until someone changes the configuration or the data.
internal sealed class FlowStopException(string message) : InvalidOperationException(message);

// Without a run it is a preview: writes are validated but not saved, and requests get sample responses.
internal sealed class FlowRunner(AppDbContext db, ActionDef def, ActionFlow flow, FlowState state, IHttpClientFactory? http,
    PendingActionRun? run, IReadOnlyDictionary<string, JsonNode?>? samples)
{
    private const int MaxResponseBytes = 1024 * 1024;
    private const int MaxTraceLength = 4000;

    // A long run returns to the queue so that it does not hold up other work.
    private static readonly TimeSpan Slice = TimeSpan.FromSeconds(20);

    private readonly IReadOnlyList<ActionFlow.Op> _ops = flow.Compile();
    private readonly Dictionary<string, TableDefinition> _tables = new(StringComparer.Ordinal);
    private int _at = run?.NextStep ?? 0;
    private JsonObject? _input;
    private DateTime? _until;
    private TableDefinition _root = null!;

    internal static async Task RunAsync(AppDbContext db, PendingActionRun run, ActionDef def, ActionFlow flow, IHttpClientFactory http, Serilog.ILogger log, CancellationToken ct)
    {
        FlowRunner? runner = null;
        try
        {
            runner = new(db, def, flow, FlowState.Read(run.StateJson), http, run, null);
            await runner.AdvanceAsync(ct);
        }
        catch (Exception ex) when (ex is not DbUpdateException && !ct.IsCancellationRequested)
        {
            runner?.Discard();
            run.LastError = Short(ex.Message);
            if (run.Status == ActionRunStatus.Uncertain)
                log.Warning("Action run {RunId} needs delivery reconciliation at step {Step}", run.Id, flow.StepAt(run.NextStep)?.Id);
            else Failed(run, ex is FlowStopException);
            run.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
    }

    internal static void Failed(PendingActionRun run, bool final = false)
    {
        run.Attempts++;
        if (final || run.Attempts >= ActionRunner.MaxAttempts) run.Status = ActionRunStatus.Failed;
        else run.NextAttemptAt = DateTime.UtcNow.AddMinutes(Math.Pow(2, run.Attempts - 1));
    }

    internal static async Task<IReadOnlyList<ActionTrace>> PreviewAsync(AppDbContext db, ActionDef def, ActionFlow flow, FlowState state,
        IReadOnlyDictionary<string, JsonNode?> samples, string? until, CancellationToken ct)
    {
        var runner = new FlowRunner(db, def, flow, state, null, null, samples);
        var traces = new List<ActionTrace>();
        try
        {
            await runner.LoadAsync(ct);
            while (runner._at < runner._ops.Count && traces.Count < 500)
            {
                if (await runner.StepAsync(ct) is not { } trace) continue;
                traces.Add(trace);
                if (trace.Result == TraceResult.Failed || trace.StepId == until) break;
            }
        }
        catch (FlowStopException ex) { traces.Add(new() { StepId = FlowTrigger.Id, Result = TraceResult.Failed, Error = ex.Message }); }
        finally { db.ChangeTracker.Clear(); }
        return traces;
    }

    private async Task AdvanceAsync(CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        await LoadAsync(ct);
        while (_at < _ops.Count && run!.Status == ActionRunStatus.Pending)
        {
            _until = null;
            await using var tx = _ops[_at].Step?.Type is FlowStep.Create or FlowStep.Update ? await db.Database.BeginTransactionAsync(ct) : null;
            var trace = await StepAsync(ct);
            if (trace != null)
            {
                trace.Id = Ids.NewShortId(12);
                trace.RunId = run.Id;
                db.ActionTraces.Add(trace);
            }
            var now = DateTime.UtcNow;
            if (trace?.Result == TraceResult.Failed && !trace.Continued)
            {
                run.LastError = trace.Error;
                if (run.Status != ActionRunStatus.Uncertain) Failed(run, trace.Final);
            }
            else
            {
                run.NextStep = _at;
                run.StateJson = state.Json();
                run.RequestHash = null;
                if (_at >= _ops.Count) (run.Status, run.LastError) = (ActionRunStatus.Done, "");
                else if (_until is { } until) run.NextAttemptAt = until;
                else if (Stopwatch.GetElapsedTime(started) > Slice) run.NextAttemptAt = now;
            }
            run.UpdatedAt = now;
            // Commit the record change and its checkpoint together.
            using (ActionTriggerGuard.Suppress()) await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
            if (trace?.Result == TraceResult.Failed && !trace.Continued || _until != null || Stopwatch.GetElapsedTime(started) > Slice) return;
        }
        if (run!.Status != ActionRunStatus.Pending || _at < _ops.Count) return;
        run.Status = ActionRunStatus.Done;
        await db.SaveChangesAsync(ct);
    }

    // Returns the trace entry, or null for a position that only moves the run.
    private async Task<ActionTrace?> StepAsync(CancellationToken ct)
    {
        var op = _ops[_at];
        if (op.Kind == ActionFlow.OpKind.Jump) { _at = op.Targets[0]; return null; }
        if (op.Kind == ActionFlow.OpKind.Next) return NextItem(op);

        var step = op.Step!;
        var began = Stopwatch.GetTimestamp();
        var trace = new ActionTrace { StepId = step.Id, Item = state.Loop?.Current.Index, Attempt = (run?.Attempts ?? 0) + 1, CreatedAt = DateTime.UtcNow };
        _input = null;
        try
        {
            var output = await ExecuteAsync(op, ct);
            trace.Result = TraceResult.Done;
            trace.OutputJson = Trace(output);
        }
        catch (Exception ex) when (ex is not DbUpdateException && !ct.IsCancellationRequested)
        {
            Discard();
            trace.Result = TraceResult.Failed;
            trace.Error = Short(ex is OperationCanceledException ? "The request timed out." : ex.Message);
            trace.Final = ex is FlowStopException;
            if (state.Loop is { } loop && op.Kind == ActionFlow.OpKind.Do && run?.Status != ActionRunStatus.Uncertain && !trace.Final && Loop(loop).ContinueOnError == true)
            {
                trace.Continued = true;
                loop.Failed.Add(new(loop.Current.Index, _at, Results(loop)));
                loop.Error = trace.Error;
                _at = NextOf(loop.Id);
            }
        }
        trace.InputJson = Trace(_input);
        trace.DurationMs = (int)Stopwatch.GetElapsedTime(began).TotalMilliseconds;
        return trace;
    }

    private async Task<JsonObject?> ExecuteAsync(ActionFlow.Op op, CancellationToken ct)
    {
        var step = op.Step!;
        switch (step.Type)
        {
            case FlowStep.Branch:
                var match = step.Branches!.TakeWhile(b => !state.Test(b.When)).Count();
                _at = op.Targets[match];
                return new() { ["path"] = match < step.Branches!.Count ? step.Branches[match].Id : "otherwise" };
            case FlowStep.ForEach:
                return Begin(op, step);
            case FlowStep.Filter:
                var kept = state.Test(step.When!);
                _at = kept ? _at + 1 : state.Loop is { } loop ? NextOf(loop.Id) : _ops.Count;
                return new() { ["continued"] = kept };
        }

        JsonObject? output = step.Type switch
        {
            FlowStep.Wait => Wait(DateTime.UtcNow.AddMinutes(step.Minutes!.Value)),
            FlowStep.Review => await ReviewAsync(step, ct),
            FlowStep.Compute => new() { ["value"] = state.Value(step.Expr!) },
            FlowStep.Query => await QueryAsync(step, ct),
            FlowStep.Create => await CreateAsync(step, ct),
            FlowStep.Update => await UpdateAsync(step, ct),
            FlowStep.Http => await RequestAsync(step, ct),
            _ => throw new FlowStopException($"Unknown step type '{step.Type}'.")
        };
        // A review stays the current step until somebody decides.
        if (_until != null && step.Type == FlowStep.Review || run is { Status: ActionRunStatus.Closed }) return output;
        if (output != null) state.Out[step.Id] = output;
        _at++;
        return output?.DeepClone() as JsonObject;
    }

    private JsonObject? Wait(DateTime until)
    {
        _until = until;
        // The record may change while the run waits.
        if (run != null && def.TriggerKind != ActionTriggers.OnDelete && flow.Trigger.HasRecord) state.Data = null;
        return null;
    }

    private async Task<JsonObject?> ReviewAsync(FlowStep step, CancellationToken ct)
    {
        if (run == null)
        {
            var sample = samples!.TryGetValue(step.Id, out var given) ? (given as JsonObject)?["outcome"]?.ToString() : null;
            return new() { ["outcome"] = sample is ReviewStatus.Rejected or ReviewStatus.Expired ? sample : ReviewStatus.Approved, ["reason"] = "", ["reviewer"] = "sample" };
        }
        await EnsureAllowedAsync(ct);
        var review = await db.Reviews.Where(r => r.RunId == run.Id && r.StepId == step.Id && r.Status != ReviewStatus.Reassigned).OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct);
        if (review == null)
        {
            review = await Reviews.RequestAsync(db, run, step, state.Scope, ct);
            return Wait(review.ExpiresAt) ?? new() { ["outcome"] = ReviewStatus.Pending };
        }
        var content = await Reviews.ReadAsync(db, review.TableId, review.RecordId, review.LinesTableId, ct);
        if (content?.Digest != review.Digest)
        {
            await Reviews.RestartAsync(db, run, content != null, ct);
            return new() { ["outcome"] = ReviewStatus.Superseded };
        }
        if (review.Status is ReviewStatus.Pending or ReviewStatus.Returned)
        {
            if (review.ExpiresAt > DateTime.UtcNow) return Wait(review.ExpiresAt) ?? new() { ["outcome"] = review.Status };
            Reviews.Close(review, ReviewStatus.Expired, DateTime.UtcNow);
        }
        var reviewer = await db.UserAccounts.Where(u => u.Id == review.AssigneeId).Select(u => u.Username).FirstOrDefaultAsync(ct);
        return new() { ["outcome"] = review.Status, ["reason"] = review.Reason, ["reviewer"] = reviewer ?? "" };
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        _root = await TableAsync(def.TableId, ct);
        if (run == null && _root.ScopeField.Length > 0) state.Scope = state.Data?[_root.ScopeField]?.ToString();
        if (def.TriggerKind == ActionTriggers.OnDelete && state.Data is { } removed)
        {
            foreach (var secret in _root.Fields.Where(f => FieldTypes.Of(f).Secret)) removed.Remove(secret.Name);
            if (_root.ScopeField.Length > 0) state.Scope = removed[_root.ScopeField]?.ToString() ?? "";
        }
        if (run == null || state.Data != null || !flow.Trigger.HasRecord) return;
        var record = await db.Records.AsNoTracking().FirstOrDefaultAsync(r => r.Id == run.RecordId && r.TableId == def.TableId, ct)
            ?? throw new FlowStopException("The record no longer exists.");
        Remember(record);
        if (_root.ScopeField.Length == 0) return;
        var scope = state.Data![_root.ScopeField]?.ToString() ?? "";
        if (state.Scope != null && state.Scope != scope) throw new FlowStopException("The record moved to another customer.");
        state.Scope = scope;
    }

    private void Remember(Record record)
    {
        state.Data = Parse(record.JsonData);
        foreach (var secret in _root.Fields.Where(f => FieldTypes.Of(f).Secret)) state.Data.Remove(secret.Name);
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? [];

    private async Task<TableDefinition> TableAsync(string id, CancellationToken ct)
    {
        if (_tables.TryGetValue(id, out var known)) return known;
        var table = await db.Tables.AsNoTracking().Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == id && !t.IsProxy, ct);
        return _tables[id] = table ?? throw new FlowStopException("A table this automation uses no longer exists.");
    }

    // Queued work stops as soon as the automation is turned off or the person who started it loses their account.
    private async Task EnsureAllowedAsync(CancellationToken ct)
    {
        if (run == null) return;
        if (!await db.Actions.AnyAsync(a => a.Id == def.Id && a.IsEnabled, ct)) throw new FlowStopException("The automation was turned off.");
        if (def.TriggerKind == ActionTriggers.Button && !await db.UserAccounts.AnyAsync(u => u.Id == run.ActorId && !u.IsDisabled, ct))
            throw new FlowStopException("The account that started this run is no longer active.");
    }

    private async Task<IReadOnlyList<Record>> FindAsync(TableDefinition table, IReadOnlyList<FlowFilter>? filters, int limit, CancellationToken ct)
    {
        var conditions = (filters ?? []).Select(f => new QueryEngine.Filter(Field(table, f.Field), f.Op, Text(state.Value(f.Value)))).ToList();
        _input = new() { ["table"] = table.Name, ["filters"] = new JsonArray([.. conditions.Select(c => (JsonNode)$"{c.Field.Name} {c.Operator} {(c.Field.IsSensitive ? "***" : c.Value)}")]) };
        if (state.Scope != null && table.ScopeField.Length > 0) conditions.Add(new(Field(table, table.ScopeField), "eq", state.Scope));
        return (await QueryEngine.ListAsync(db, table, [], null, false, null, 1, limit, conditions, ct: ct)).Records;
    }

    private static FieldDefinition Field(TableDefinition table, string name) =>
        table.Fields.Find(f => f.Name == name) ?? throw new FlowStopException($"{table.Name} no longer has the field '{name}'.");

    private static string Text(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var text) ? text : value?.ToJsonString() ?? "";

    private async Task<JsonObject> QueryAsync(FlowStep step, CancellationToken ct)
    {
        var table = await TableAsync(step.Table!, ct);
        var rows = await FindAsync(table, step.Filters, step.Limit!.Value, ct);
        var items = new JsonArray();
        foreach (var row in rows)
        {
            var data = Parse(row.JsonData);
            var item = new JsonObject { ["id"] = row.Id };
            foreach (var field in table.Fields.Where(f => !FieldTypes.Of(f).Secret)) item[field.Name] = data[field.Name]?.DeepClone();
            items.Add(item);
        }
        return new() { ["count"] = rows.Count, ["items"] = items };
    }

    private JsonObject Values(TableDefinition table, IReadOnlyDictionary<string, string> set)
    {
        var values = new JsonObject();
        foreach (var (name, expression) in set)
        {
            var value = state.Value(expression);
            var type = FieldTypes.Of(Field(table, name));
            values[name] = value is not JsonValue ? value
                : value.GetValueKind() == JsonValueKind.String ? (Text(value).Length == 0 ? null : RecordEngine.CoerceText(type.Name, Text(value)))
                : type is { JsonType: "string", Shape: FieldShape.Scalar } ? JsonValue.Create(Text(value)) : value;
        }
        _input ??= [];
        _input["table"] = table.Name;
        _input["set"] = values.DeepClone();
        return values;
    }

    private async Task<JsonObject> CreateAsync(FlowStep step, CancellationToken ct)
    {
        var table = await TableAsync(step.Table!, ct);
        var values = Values(table, step.Set!);
        await EnsureAllowedAsync(ct);
        var outcome = await RecordEngine.PrepareAsync(db, table, table.Fields, values, scope: table.ScopeField.Length > 0 ? state.Scope : null);
        if (outcome.HasErrors) throw new InvalidOperationException(string.Join(" ", outcome.Errors));
        var record = new Record { Id = Ids.NewShortId(12), TableId = table.Id, JsonData = values.ToJsonString(), CreatedAt = DateTime.UtcNow };
        if (run != null) db.Records.Add(record);
        return new() { ["id"] = record.Id };
    }

    private async Task<JsonObject> UpdateAsync(FlowStep step, CancellationToken ct)
    {
        var table = step.Table == null ? _root : await TableAsync(step.Table, ct);
        Record record;
        if (step.Table == null)
            record = run == null ? new() { Id = "sample", TableId = table.Id, JsonData = state.Data?.ToJsonString() ?? "{}" }
                : await db.Records.FirstOrDefaultAsync(r => r.Id == run.RecordId && r.TableId == table.Id, ct) ?? throw new FlowStopException("The record no longer exists.");
        else
        {
            var found = await FindAsync(table, step.Filters, 2, ct);
            if (found.Count > 1) throw new InvalidOperationException($"More than one record in {table.Name} matches.");
            if (found.Count == 0)
            {
                if (step.SkipMissing != true) throw new InvalidOperationException($"No record in {table.Name} matches.");
                return new() { ["id"] = "", ["changed"] = false };
            }
            record = run == null ? found[0] : await db.Records.FirstAsync(r => r.Id == found[0].Id, ct);
        }

        var values = Values(table, step.Set!);
        await EnsureAllowedAsync(ct);
        var (merged, outcome) = await RecordEngine.ApplyUpdateAsync(db, table, table.Fields, record, values, replace: false,
            scope: table.ScopeField.Length > 0 ? state.Scope : null);
        if (outcome.HasErrors) throw new InvalidOperationException(string.Join(" ", outcome.Errors));
        var changed = !JsonNode.DeepEquals(merged, Parse(record.JsonData));
        if (changed && run != null) record.JsonData = merged.ToJsonString();
        if (step.Table == null && changed) Remember(new() { JsonData = merged.ToJsonString() });
        return new() { ["id"] = record.Id, ["changed"] = changed };
    }

    private async Task<JsonObject> RequestAsync(FlowStep step, CancellationToken ct)
    {
        var path = ActionFlow.Placeholder().Replace(step.Url ?? "", m => Uri.EscapeDataString(Text(state.Value(m.Groups[1].Value))));
        var body = new JsonObject();
        foreach (var (name, expression) in step.Body ?? new Dictionary<string, string>()) body[name] = state.Value(expression);
        var method = step.Method!;
        _input = new() { ["method"] = method, ["url"] = ProxyLog.Redact(path) };
        if (method != "GET") _input["body"] = body.DeepClone();
        if (run == null) return Read(step, 200, samples!.TryGetValue(step.Id, out var sample) && sample != null ? sample.DeepClone() : Sample(step));

        await EnsureAllowedAsync(ct);
        using var request = await ConnectAsync(step, path, ct);
        request.Method = new(method);
        foreach (var (name, value) in step.Headers ?? new Dictionary<string, string>()) request.Headers.TryAddWithoutValidation(name, value);
        var known = method == "GET" || step.SupportsIdempotency == true;
        if (method != "GET")
        {
            var json = body.ToJsonString();
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            var digest = ActionRunner.Hash(json);
            if (run.RequestHash is not null && run.RequestHash != digest)
            {
                run.Status = ActionRunStatus.Uncertain;
                throw new InvalidOperationException("The request body changed after delivery was attempted.");
            }
            run.RequestHash = digest;
            // Stable across retries, different for every item.
            request.Headers.Remove("Idempotency-Key");
            request.Headers.Add("Idempotency-Key", $"{run.Id}-{step.Id}" + (state.Loop is { } loop ? $"-{loop.Current.Index}" : ""));
            if (!known) (run.Status, run.LastError) = (ActionRunStatus.Uncertain, "Check delivery with the receiver before retrying.");
            run.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        using var client = http!.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(30);
        client.MaxResponseContentBufferSize = MaxResponseBytes;
        using var response = await client.SendAsync(request, ct);
        var status = (int)response.StatusCode;
        // A refusal is a definite answer. Any other failure leaves the outcome unknown.
        if (status is >= 200 and < 300 || status is >= 400 and < 500 and not (int)HttpStatusCode.RequestTimeout) run.Status = ActionRunStatus.Pending;
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"The endpoint answered {status}.");
        if (step.Fields is not { Count: > 0 }) return new() { ["status"] = status };

        JsonNode? answer;
        try { answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)); }
        catch (JsonException) { answer = null; }
        try { return Read(step, status, answer); }
        catch (InvalidOperationException ex) when (!known)
        {
            // The receiver accepted this request, so sending it again would repeat the delivery.
            run.Status = ActionRunStatus.Uncertain;
            throw new InvalidOperationException($"The request was delivered, but {char.ToLowerInvariant(ex.Message[0])}{ex.Message[1..]}");
        }
    }

    private async Task<HttpRequestMessage> ConnectAsync(FlowStep step, string path, CancellationToken ct)
    {
        if (step.Connection == null)
            return ProxyTarget.Problem(path) is { } blocked ? throw new FlowStopException(blocked) : new() { RequestUri = new(path) };
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == step.Connection, ct)
            ?? throw new FlowStopException("The connection no longer exists.");
        try { return await Connections.RequestAsync(db, connection, Connections.Resolve(connection, path), ct); }
        catch (InvalidOperationException ex) { throw new FlowStopException(ex.Message); }
    }

    private static JsonObject Read(FlowStep step, int status, JsonNode? answer)
    {
        var output = new JsonObject { ["status"] = status };
        if (step.Fields is not { Count: > 0 } fields) return output;

        JsonObject Pick(JsonNode? from)
        {
            if (from is not JsonObject source) throw new InvalidOperationException("The response is not the expected JSON object.");
            var picked = new JsonObject();
            foreach (var field in fields)
            {
                var value = source[field.Name];
                picked[field.Name] = value is JsonValue v && v.GetValueKind() == JsonValueKind.String && field.Type is "number" or "boolean"
                    ? RecordEngine.CoerceText(field.Type, value!.GetValue<string>()) : value?.DeepClone();
            }
            return picked;
        }

        if (step.Items == null)
        {
            foreach (var (name, value) in Pick(answer).ToList()) output[name] = value?.DeepClone();
            return output;
        }
        foreach (var part in step.Items.Split('.', StringSplitOptions.RemoveEmptyEntries)) answer = (answer as JsonObject)?[part];
        if (answer is not JsonArray list) throw new InvalidOperationException("The response has no list at the configured place.");
        if (list.Count > ActionFlow.MaxItems) throw new InvalidOperationException($"The response has more than {ActionFlow.MaxItems} items.");
        output["count"] = list.Count;
        output["items"] = new JsonArray([.. list.Select(Pick)]);
        return output;
    }

    private static JsonNode? Sample(FlowStep step)
    {
        if (step.Fields is not { Count: > 0 }) return null;
        var one = new JsonObject();
        foreach (var field in step.Fields) one[field.Name] = field.Type switch { "number" => 1, "boolean" => true, "date" => "2026-01-05", _ => "Sample" };
        if (step.Items == null) return one;
        JsonNode node = new JsonArray(one);
        foreach (var part in step.Items.Split('.', StringSplitOptions.RemoveEmptyEntries).Reverse()) node = new JsonObject { [part] = node };
        return node;
    }

    private JsonObject Begin(ActionFlow.Op op, FlowStep step)
    {
        var items = state.Out[step.Source!]?["items"] as JsonArray ?? [];
        if (items.Count > step.Max) throw new FlowStopException($"The list has {items.Count} items. This step processes at most {step.Max}.");
        state.Out[step.Id] = new JsonObject { ["count"] = items.Count };
        if (items.Count == 0) _at = op.Targets[0];
        else
        {
            state.Loop = new() { Id = step.Id, Source = step.Source!, Queue = [.. Enumerable.Range(0, items.Count).Select(i => new FlowItem(i, _at + 1))] };
            Restore(state.Loop);
        }
        return new() { ["count"] = items.Count };
    }

    private ActionTrace? NextItem(ActionFlow.Op op)
    {
        var loop = state.Loop!;
        if (++loop.At < loop.Queue.Count) { Restore(loop); return null; }
        if (loop.Failed.Count == 0)
        {
            state.Loop = null;
            _at++;
            return null;
        }

        // The next attempt processes only the failed items, each from the step that failed.
        var message = $"{loop.Failed.Count} of {(state.Out[loop.Id]?["count"]?.GetValue<int>() ?? loop.Queue.Count)} items failed. {loop.Error}";
        (loop.Queue, loop.Failed, loop.At) = (loop.Failed, [], 0);
        Restore(loop);
        if (run == null) return new() { StepId = loop.Id, Result = TraceResult.Failed, Error = message };
        run.NextStep = _at;
        run.StateJson = state.Json();
        return new() { StepId = op.Step!.Id, Attempt = run.Attempts + 1, Result = TraceResult.Failed, Error = Short(message), CreatedAt = DateTime.UtcNow };
    }

    private FlowStep Loop(FlowLoop loop) => _ops.First(o => o.Kind == ActionFlow.OpKind.Each && o.Step!.Id == loop.Id).Step!;

    private int NextOf(string loop) => _ops.Select((o, i) => (o, i)).First(x => x.o.Kind == ActionFlow.OpKind.Next && x.o.Step!.Id == loop).i;

    private IEnumerable<string> Inside(FlowLoop loop) =>
        _ops.SkipWhile(o => o.Kind != ActionFlow.OpKind.Each || o.Step!.Id != loop.Id).Skip(1).TakeWhile(o => o.Kind != ActionFlow.OpKind.Next)
            .Where(o => o.Step != null).Select(o => o.Step!.Id);

    private JsonObject Results(FlowLoop loop)
    {
        var results = new JsonObject();
        foreach (var id in Inside(loop)) if (state.Out[id] is { } result) results[id] = result.DeepClone();
        return results;
    }

    private void Restore(FlowLoop loop)
    {
        foreach (var id in Inside(loop)) state.Out.Remove(id);
        foreach (var (id, result) in loop.Current.Out ?? []) state.Out[id] = result?.DeepClone();
        _at = loop.Current.Step;
    }

    // Drops record changes of a step that failed, so that saving the failure cannot save them.
    private void Discard()
    {
        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.Entity is Record or RequestReview && e.State != EntityState.Unchanged).ToList()) entry.State = EntityState.Detached;
    }

    private static string Short(string text) => text.Length <= 1000 ? text : text[..1000];

    private string Trace(JsonObject? value)
    {
        if (value == null) return "";
        var sensitive = _tables.Values.SelectMany(t => t.Fields).Where(f => f.IsSensitive).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var json = Redact(value.DeepClone(), sensitive)!.ToJsonString();
        return json.Length <= MaxTraceLength ? json : new JsonObject { ["shortened"] = json[..MaxTraceLength] }.ToJsonString();
    }

    private static JsonNode? Redact(JsonNode? node, IReadOnlySet<string> sensitive)
    {
        if (node is JsonObject o)
            foreach (var (name, value) in o.ToList())
                if (ProxyLog.IsSecret(name) || sensitive.Contains(name)) o[name] = "***";
                else Redact(value, sensitive);
        else if (node is JsonArray list) foreach (var item in list) Redact(item, sensitive);
        return node;
    }
}
