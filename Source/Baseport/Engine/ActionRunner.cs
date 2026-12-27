using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

public static class ActionRunner
{
    public const int MaxAttempts = 5;

    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static async Task RunAsync(AppDbContext db, PendingActionRun run, IHttpClientFactory http, Serilog.ILogger log, CancellationToken ct)
    {
        if (run.Status != ActionRunStatus.Pending) return;
        if (db.Database.CurrentTransaction is not null || db.Entry(run).State != EntityState.Unchanged)
            throw new InvalidOperationException("Run actions only from a committed queue entry.");

        var def = await db.Actions.FirstOrDefaultAsync(a => a.Id == run.ActionDefId, ct);
        if (def is not null && await ActionEngine.PinnedAsync(db, run, ct) is { } flow)
        {
            await FlowRunner.RunAsync(db, run, def, flow, http, log, ct);
            return;
        }
        var table = await db.Tables.Include(t => t.Fields).FirstOrDefaultAsync(t => t.Id == run.TableId, ct);
        var record = await db.Records.FirstOrDefaultAsync(r => r.Id == run.RecordId && r.TableId == run.TableId, ct);
        if (def is null || !def.IsEnabled || table is null || record is null)
        {
            run.Status = ActionRunStatus.Done;
            run.LastError = "Skipped. The action is off, or the record no longer exists.";
        }
        else if (run.StepsHash is { } hash && hash != Hash(def.StepsJson))
        {
            run.Status = ActionRunStatus.Failed;
            run.LastError = "Action steps changed after this run was queued. Review the run before retrying.";
        }
        else
        {
            run.StepsHash ??= Hash(def.StepsJson);
            try
            {
                var steps = JsonSerializer.Deserialize<JsonElement>(string.IsNullOrWhiteSpace(def.StepsJson) ? "[]" : def.StepsJson);
                while (run.NextStep < steps.GetArrayLength())
                {
                    var step = steps[run.NextStep];
                    var type = step.GetProperty("type").GetString();
                    await using var tx = type == "updateRecord" ? await db.Database.BeginTransactionAsync(ct) : null;
                    if (type == "runExpression")
                        await RunExpressionStepAsync(step, record);
                    else if (type == "updateRecord")
                        await UpdateRecordStepAsync(db, table, record, step);
                    else if (type == "httpRequest")
                        await HttpRequestStepAsync(db, run, http, record, step, ct);

                    run.NextStep++;
                    run.RequestHash = null;
                    run.LastError = "";
                    run.Status = ActionRunStatus.Pending;
                    run.UpdatedAt = DateTime.UtcNow;
                    // Commit the record change and its checkpoint together.
                    using (ActionTriggerGuard.Suppress())
                        await db.SaveChangesAsync(ct);
                    if (tx is not null) await tx.CommitAsync(ct);
                }
                run.Status = ActionRunStatus.Done;
            }
            catch (Exception ex) when (ex is not DbUpdateException && !ct.IsCancellationRequested)
            {
                run.Attempts++;
                run.LastError = ex.Message;
                if (run.Status == ActionRunStatus.Uncertain)
                    log.Warning("Action run {RunId} needs delivery reconciliation at step {Step}", run.Id, run.NextStep + 1);
                else if (run.Attempts >= MaxAttempts)
                {
                    run.Status = ActionRunStatus.Failed;
                    log.Warning("Action {ActionId} run {RunId} failed permanently after {Attempts} attempts: {Error}", def.Id, run.Id, run.Attempts, ex.Message);
                }
                else
                    run.NextAttemptAt = DateTime.UtcNow.AddMinutes(Math.Pow(2, run.Attempts - 1));
            }
        }
        run.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private static Task RunExpressionStepAsync(JsonElement step, Record record)
    {
        var expr = step.GetProperty("expr").GetString() ?? "";
        var data = (JsonNode.Parse(string.IsNullOrWhiteSpace(record.JsonData) ? "{}" : record.JsonData) as JsonObject) ?? new JsonObject();
        JsExpr.Evaluate(expr, name => data.TryGetPropertyValue(name, out var v) ? v : null);
        return Task.CompletedTask;
    }

    private static async Task UpdateRecordStepAsync(AppDbContext db, TableDefinition table, Record record, JsonElement step)
    {
        var data = (JsonNode.Parse(string.IsNullOrWhiteSpace(record.JsonData) ? "{}" : record.JsonData) as JsonObject) ?? new JsonObject();
        var patch = new JsonObject();
        foreach (var prop in step.GetProperty("setJson").EnumerateObject())
        {
            var value = JsExpr.Evaluate(prop.Value.GetString() ?? "", name => data.TryGetPropertyValue(name, out var v) ? v : null);
            patch[prop.Name] = value switch
            {
                double d => JsonValue.Create(d),
                bool b => JsonValue.Create(b),
                string s => JsonValue.Create(s),
                _ => null
            };
        }

        var (merged, outcome) = await RecordEngine.ApplyUpdateAsync(db, table, table.Fields, record, patch, replace: false);
        if (outcome.HasErrors) throw new InvalidOperationException(string.Join(" ", outcome.Errors));
        record.JsonData = merged.ToJsonString();
    }

    private static async Task HttpRequestStepAsync(AppDbContext db, PendingActionRun run, IHttpClientFactory http, Record record, JsonElement step, CancellationToken ct)
    {
        var url = step.GetProperty("url").GetString() ?? "";
        if (ProxyTarget.Problem(url) is { } blocked) throw new InvalidOperationException(blocked);

        var method = ((step.TryGetProperty("method", out var m) ? m.GetString() : null) ?? "POST").ToUpperInvariant();
        var data = (JsonNode.Parse(string.IsNullOrWhiteSpace(record.JsonData) ? "{}" : record.JsonData) as JsonObject) ?? new JsonObject();

        var body = new JsonObject();
        if (step.TryGetProperty("bodyTemplate", out var bt) && bt.ValueKind == JsonValueKind.Object)
            foreach (var prop in bt.EnumerateObject())
            {
                var value = JsExpr.Evaluate(prop.Value.GetString() ?? "", name => data.TryGetPropertyValue(name, out var v) ? v : null);
                body[prop.Name] = value switch
                {
                    double d => JsonValue.Create(d),
                    bool b => JsonValue.Create(b),
                    string s => JsonValue.Create(s),
                    _ => null
                };
            }

        using var client = http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(30);
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (step.TryGetProperty("headers", out var headers) && headers.ValueKind == JsonValueKind.Object)
            foreach (var h in headers.EnumerateObject())
                if (h.Value.ValueKind == JsonValueKind.String) request.Headers.TryAddWithoutValidation(h.Name, h.Value.GetString());

        if (method != "GET")
        {
            var json = body.ToJsonString();
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            var digest = Hash(json);
            if (run.RequestHash is not null && run.RequestHash != digest)
            {
                run.Status = ActionRunStatus.Uncertain;
                throw new InvalidOperationException("The request body changed after delivery was attempted.");
            }
            run.RequestHash = digest;
            if (step.TryGetProperty("supportsIdempotency", out var support) && support.ValueKind == JsonValueKind.True)
            {
                request.Headers.Remove("Idempotency-Key");
                request.Headers.Add("Idempotency-Key", $"{run.Id}-{run.NextStep}");
            }
            else
            {
                // A crash between dispatch and acknowledgement has an unknown outcome.
                run.Status = ActionRunStatus.Uncertain;
                run.LastError = "Check delivery with the receiver before retrying.";
            }
            run.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"httpRequest step: the endpoint answered {(int)response.StatusCode}.");
    }
}
