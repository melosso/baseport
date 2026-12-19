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
    internal static void Enqueue(AppDbContext db, string tableId, string recordId, string trigger, string actionId, string version, string? actorId = null)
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

    internal static int StepCount(string stepsJson)
    {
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

        if (decision == Close) run.Status = ActionRunStatus.Closed;
        else
        {
            var def = await db.Actions.AsNoTracking().FirstOrDefaultAsync(a => a.Id == run.ActionDefId, ct);
            var steps = def == null ? 0 : StepCount(def.StepsJson);
            if (decision == Delivered)
            {
                run.NextStep++;
                run.RequestHash = null;
            }
            if (decision == Delivered && run.NextStep >= steps) run.Status = ActionRunStatus.Done;
            else
            {
                if (def is not { IsEnabled: true }) return "The action is off or deleted. Turn it on or close the run.";
                if (run.StepsHash is { } hash && hash != ActionRunner.Hash(def.StepsJson)) return "The action changed after this run was queued. Close the run.";
                if (!await db.Records.AnyAsync(r => r.Id == run.RecordId && r.TableId == run.TableId, ct)) return "The record no longer exists. Close the run.";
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
                Enqueue(db, e.TableId, e.RecordId, trigger, def.Id, ActionRunner.Hash(def.StepsJson));
                added = true;
            }
        }
        if (added) await db.SaveChangesAsync(ct);
    }
}