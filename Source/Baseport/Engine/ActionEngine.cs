using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

public static class ActionDefCache
{
    private static volatile Dictionary<(string TableId, string Trigger), List<ActionDef>> _byTrigger = new();

    public static IReadOnlyList<ActionDef> For(string tableId, string trigger) =>
        _byTrigger.TryGetValue((tableId, trigger), out var defs) ? defs : Array.Empty<ActionDef>();

    public static void Reload(IEnumerable<ActionDef> all)
    {
        var next = new Dictionary<(string, string), List<ActionDef>>();
        foreach (var def in all.Where(d => d.IsEnabled))
        {
            var key = (def.TableId, def.TriggerKind);
            if (!next.TryGetValue(key, out var list)) next[key] = list = new List<ActionDef>();
            list.Add(def);
        }
        _byTrigger = next;
    }

    public static Task ReloadFromDbAsync(AppDbContext db, CancellationToken ct = default) =>
        db.Actions.AsNoTracking().ToListAsync(ct).ContinueWith(t => Reload(t.Result), ct, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
}

public static class ActionTriggerGuard
{
    private static readonly AsyncLocal<bool> _suppressed = new();

    public static bool Suppressed => _suppressed.Value;

    public static IDisposable Suppress()
    {
        _suppressed.Value = true;
        return new Restore();
    }

    private sealed class Restore : IDisposable
    {
        public void Dispose() => _suppressed.Value = false;
    }
}

public static class ActionEngine
{
    internal static void Enqueue(AppDbContext db, string tableId, string recordId, string trigger, string actionId, string version, string? actorId = null,
        FlowState? state = null, string? key = null, string? digest = null)
    {
        db.PendingActionRuns.Add(new PendingActionRun
        {
            Id = Ids.NewShortId(12),
            ActorId = actorId,
            ActionDefId = actionId,
            TableId = tableId,
            RecordId = recordId,
            TriggerKind = trigger,
            Status = ActionRunStatus.Pending,
            StepsHash = version,
            StateJson = state?.Json() ?? "",
            TriggerKey = key,
            TriggerDigest = digest,
            NextAttemptAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
    }

    internal static void Correlate(AppDbContext db, SubmissionReceipt receipt)
    {
        foreach (var run in db.PendingActionRuns.Local)
            (run.ReceiptId, run.FormId, run.PublishedRevision) = (receipt.Id, receipt.FormId, receipt.PublishedRevision);
    }

    // A run keeps the version it was queued with, also after a newer one is published.
    internal static async Task<ActionFlow?> PinnedAsync(AppDbContext db, PendingActionRun run, CancellationToken ct) =>
        run.StepsHash == null ? null : ActionFlow.Read(await db.ActionVersions.AsNoTracking().Where(v => v.ActionId == run.ActionDefId && v.Hash == run.StepsHash)
            .Select(v => v.DefinitionJson).FirstOrDefaultAsync(ct));

    // After downtime only the latest missed occurrence runs.
    internal static async Task QueueSchedulesAsync(AppDbContext db, DateTime now, CancellationToken ct)
    {
        var due = await db.Actions.Where(a => a.IsEnabled && a.TriggerKind == ActionTriggers.Schedule && a.NextRunAt != null && a.NextRunAt <= now).ToListAsync(ct);
        foreach (var def in due)
        {
            if (ActionFlow.Read(def.StepsJson)?.Trigger is not { } trigger) { def.NextRunAt = null; continue; }
            var occurrence = DateTime.SpecifyKind(def.NextRunAt!.Value, DateTimeKind.Utc);
            var next = trigger.NextAfter(occurrence);
            while (next <= now) (occurrence, next) = (next.Value, trigger.NextAfter(next.Value));
            def.NextRunAt = next;
            var key = $"schedule:{occurrence:O}";
            if (await db.PendingActionRuns.AnyAsync(r => r.ActionDefId == def.Id && r.TriggerKey == key, ct)) continue;
            var local = TimeZoneInfo.ConvertTimeFromUtc(occurrence, TimeZoneInfo.FindSystemTimeZoneById(trigger.Zone!));
            Enqueue(db, def.TableId, "", def.TriggerKind, def.Id, ActionRunner.Hash(def.StepsJson), key: key,
                state: new() { Event = new() { ["occurrence"] = local.ToString("s"), ["date"] = local.ToString("yyyy-MM-dd") } });
        }
        await db.SaveChangesAsync(ct);
    }

    // Published automations that a schema change would break. The caller saved the change in its transaction.
    internal static async Task<string?> ConflictAsync(AppDbContext db, string tableId, CancellationToken ct)
    {
        var actions = await db.Actions.AsNoTracking().Where(a => a.IsEnabled && a.StepsJson.StartsWith("{") &&
            (a.TableId == tableId || a.StepsJson.Contains(tableId))).ToListAsync(ct);
        foreach (var action in actions)
            if ((await CheckAsync(db, action, ActionFlow.Read(action.StepsJson), ct)).Any(i => i.Message != Reviews.ReviewerMissing))
                return $"Automation '{action.Name}' depends on this configuration. Turn it off or change it first.";
        return null;
    }

    internal static async Task<IReadOnlyList<FlowIssue>> CheckAsync(AppDbContext db, ActionDef action, ActionFlow? flow, CancellationToken ct)
    {
        if (flow == null) return [new(FlowTrigger.Id, "This definition cannot be read.")];
        var ids = flow.All().SelectMany(s => new[] { s.Table, s.Lines }).OfType<string>().Append(action.TableId).Distinct().ToArray();
        var tables = await db.Tables.AsNoTracking().Include(t => t.Fields).Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        if (!tables.TryGetValue(action.TableId, out var table)) return [new(FlowTrigger.Id, "The table no longer exists.")];
        var used = flow.All().Select(s => s.Connection).OfType<string>().Distinct().ToArray();
        var connections = await db.Connections.AsNoTracking().Where(c => used.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var issues = flow.Check(table, tables, connections).ToList();
        foreach (var review in flow.All().Where(s => s.Type == FlowStep.Review))
            if (!await db.UserAccounts.AnyAsync(u => u.Id == review.Assignee && !u.IsDisabled && !u.IsAnonymous, ct)) issues.Add(new(review.Id, Reviews.ReviewerMissing));
        return flow.Trigger.Type == ActionTriggers.Webhook && action.SecretHash == null
            ? [.. issues, new(FlowTrigger.Id, KeyMissing)] : issues;
    }

    internal const string KeyMissing = "Create the webhook key.";

    internal static int StepCount(string stepsJson)
    {
        if (ActionFlow.Read(stepsJson) is { } flow) return flow.Compile().Count;
        using var steps = JsonDocument.Parse(string.IsNullOrWhiteSpace(stepsJson) ? "[]" : stepsJson);
        return steps.RootElement.GetArrayLength();
    }

    // Returns why the decision is refused. The caller saves the run and its audit entry together.
    internal static async Task<string?> DecideAsync(AppDbContext db, PendingActionRun run, string decision, string? operatorId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        if (run.Status is not (ActionRunStatus.Failed or ActionRunStatus.Uncertain)) return "Only a failed or uncertain run needs a decision.";
        if (run.Status == ActionRunStatus.Uncertain && run.UpdatedAt > now - InFlight) return "This delivery may still be in progress. Try again in a minute.";
        if (decision == Delivered && run.Status != ActionRunStatus.Uncertain) return "This run failed before its delivery was confirmed. Retry or close it.";

        if (decision == Close)
        {
            run.Status = ActionRunStatus.Closed;
            foreach (var review in await db.Reviews.Where(r => r.RunId == run.Id && (r.Status == ReviewStatus.Pending || r.Status == ReviewStatus.Returned)).ToListAsync(ct))
                Reviews.Close(review, ReviewStatus.Superseded, now);
        }
        else
        {
            var def = await db.Actions.AsNoTracking().FirstOrDefaultAsync(a => a.Id == run.ActionDefId, ct);
            var flow = await PinnedAsync(db, run, ct);
            var steps = flow?.Compile().Count ?? (def == null ? 0 : StepCount(def.StepsJson));
            if (decision == Delivered)
            {
                if (flow?.StepAt(run.NextStep) is { } step)
                {
                    if (step.Fields is { Count: > 0 }) return "Later steps need the response of this request. Retry or close the run.";
                    var state = FlowState.Read(run.StateJson);
                    state.Out[step.Id] = new System.Text.Json.Nodes.JsonObject { ["status"] = 0 };
                    run.StateJson = state.Json();
                }
                run.NextStep++;
                run.RequestHash = null;
            }
            if (decision == Delivered && run.NextStep >= steps) run.Status = ActionRunStatus.Done;
            else
            {
                if (def is not { IsEnabled: true }) return "The action is off or deleted. Turn it on or close the run.";
                if (flow == null && run.StepsHash is { } hash && hash != ActionRunner.Hash(def.StepsJson)) return "The action changed after this run was queued. Close the run.";
                if (flow == null && !await db.Records.AnyAsync(r => r.Id == run.RecordId && r.TableId == run.TableId, ct)) return "The record no longer exists. Close the run.";
                run.Status = ActionRunStatus.Pending;
            }
            run.Attempts = 0;
            run.LastError = "";
            run.NextAttemptAt = now;
        }
        (run.Decision, run.DecidedBy, run.DecidedAt, run.UpdatedAt) = (decision, operatorId, now, now);
        return null;
    }

    internal const string Retry = "retry";
    internal const string Delivered = "delivered";
    internal const string Close = "close";

    // Longer than the request timeout of one HTTP step.
    private static readonly TimeSpan InFlight = TimeSpan.FromSeconds(60);

    public static async Task EnqueueTriggeredRunsAsync(AppDbContext db, IReadOnlyList<RecordEvent> events, CancellationToken ct = default)
    {
        if (ActionTriggerGuard.Suppressed || events.Count == 0) return;

        var added = false;
        foreach (var e in events)
        {
            var trigger = ActionTriggers.ForRecordAction(e.Action);
            if (trigger is null) continue;

            foreach (var def in ActionDefCache.For(e.TableId, trigger))
            {
                Enqueue(db, e.TableId, e.RecordId, trigger, def.Id, ActionRunner.Hash(def.StepsJson), state: Removed(e.Removed, def));
                added = true;
            }
        }
        if (added) await db.SaveChangesAsync(ct);
    }

    // A form pins its simple actions. A versioned automation starts with the version that is live now.
    internal static async Task EnqueueFormRunsAsync(AppDbContext db, FormContract contract, Record row, string trigger, string? actorId, CancellationToken ct)
    {
        foreach (var action in contract.Workflows.Where(w => w.TableId == row.TableId && w.Trigger == trigger))
            Enqueue(db, row.TableId, row.Id, trigger, action.ActionId, action.Version, actorId);
        var live = await db.Actions.AsNoTracking().Where(a => a.TableId == row.TableId && a.TriggerKind == trigger && a.IsEnabled && a.StepsJson.StartsWith("{")).ToListAsync(ct);
        foreach (var def in live)
            Enqueue(db, row.TableId, row.Id, trigger, def.Id, ActionRunner.Hash(def.StepsJson), actorId,
                Removed(trigger == ActionTriggers.OnDelete ? row.JsonData : null, def));
    }

    // The record is gone when the run starts, so its last values travel with the run.
    private static FlowState? Removed(string? data, ActionDef def) =>
        data == null || !ActionFlow.IsFlow(def.StepsJson) ? null
            : new() { Data = System.Text.Json.Nodes.JsonNode.Parse(data) as System.Text.Json.Nodes.JsonObject ?? [] };
}