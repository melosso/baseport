using Microsoft.EntityFrameworkCore;

namespace Baseport;

public sealed class JobScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly Serilog.ILogger _log = Serilog.Log.ForContext<JobScheduler>();
    private readonly Func<CancellationToken, CancellationToken, Task> _tick;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _hardStop = new();
    private Task _actions = Task.CompletedTask;

    public JobScheduler(IServiceScopeFactory scopes)
    {
        _scopes = scopes;
        _tick = TickAsync;
        _interval = TimeSpan.FromSeconds(30);
    }

    internal JobScheduler(Func<CancellationToken, CancellationToken, Task> tick, TimeSpan interval)
    {
        _scopes = null!;
        _tick = tick;
        _interval = interval;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await using (cancellationToken.Register(_hardStop.Cancel))
            await base.StopAsync(cancellationToken);
        if (cancellationToken.IsCancellationRequested) await _hardStop.CancelAsync();
    }

    public override void Dispose()
    {
        _hardStop.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await _tick(stoppingToken, _hardStop.Token); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.Error(ex, "Job scheduler tick failed");
                }
            }
        }
        catch (OperationCanceledException)
        {

        }
        await _actions;
    }

    internal async Task TickAsync(CancellationToken stopping, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        var due = await db.JobConfigs
            .Where(j => j.Enabled && j.NextRunAt != null && j.NextRunAt <= now)
            .ToListAsync(ct);

        foreach (var job in due)
        {
            if (stopping.IsCancellationRequested) return;
            var def = Jobs.Find(job.Key);
            if (def is null) continue;
            job.LastRunAt = now;
            job.NextRunAt = Jobs.NextRun(job.Schedule, now) ?? now.AddDays(1);
            try
            {
                job.LastResult = await def.Run(db, _log, ct);

                _log.Debug("Job {Key} ran: {Result}", job.Key, job.LastResult);
            }
            catch (Exception ex)
            {
                job.LastResult = $"Failed: {ex.Message}";
                BaseportMetrics.JobFailed(job.Key);
                _log.Error(ex, "Job {Key} failed", job.Key);
            }
            await db.SaveChangesAsync(ct);
        }

        if (stopping.IsCancellationRequested) return;
        var runner = scope.ServiceProvider.GetRequiredService<ImportRunner>();
        foreach (var runId in await Clones.QueueDueAsync(db, now, ct)) runner.Enqueue(runId);

        await RunScheduledQueriesAsync(scope, db, now, ct);
        await ActionEngine.QueueSchedulesAsync(db, now, ct);
        await Reviews.SweepAsync(_scopes, ct);
        // The steps above queue runs that are due right away.
        // A slow remote server must not delay the jobs of the next tick, so the batch is not awaited here.
        if (_actions.IsCompleted) _actions = RunDueActionRunsAsync(stopping, ct);
    }

    private const int ActionRunBatchSize = 50;
    private const int ParallelActions = 4;

    private async Task RunDueActionRunsAsync(CancellationToken stopping, CancellationToken ct)
    {
        try
        {
            ILookup<string, string> due;
            using (var scope = _scopes.CreateScope())
                due = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().PendingActionRuns
                    .Where(r => r.Status == ActionRunStatus.Pending && r.NextAttemptAt <= DateTime.UtcNow)
                    .OrderBy(r => r.NextAttemptAt)
                    .Take(ActionRunBatchSize)
                    .Select(r => new { r.ActionDefId, r.Id })
                    .ToListAsync(ct)).ToLookup(r => r.ActionDefId, r => r.Id);

            // One automation keeps its order. A slow one does not hold up the others.
            await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = ParallelActions, CancellationToken = ct }, async (runs, token) =>
            {
                foreach (var id in runs)
                {
                    if (stopping.IsCancellationRequested) return;
                    await RunActionAsync(_scopes, id, _log, token);
                }
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { } // The host's shutdown deadline passed.
        catch (Exception ex) { _log.Error(ex, "Action runs failed"); }
    }

    // A failed checkpoint must discard the scope, including any uncommitted record changes.
    internal static async Task RunActionAsync(IServiceScopeFactory scopes, string id, Serilog.ILogger log, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.PendingActionRuns.FirstOrDefaultAsync(r => r.Id == id, ct) is { } run)
                await ActionRunner.RunAsync(db, run, scope.ServiceProvider.GetRequiredService<IHttpClientFactory>(), log, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Error(ex, "Action run {RunId} stopped before its checkpoint was saved", id);
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.PendingActionRuns.FirstOrDefaultAsync(r => r.Id == id && r.Status == ActionRunStatus.Pending, ct) is not { } run) return;
            run.LastError = "The step could not be saved.";
            run.UpdatedAt = DateTime.UtcNow;
            FlowRunner.Failed(run);
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task RunScheduledQueriesAsync(IServiceScope scope, AppDbContext db, DateTime now, CancellationToken ct)
    {
        var http = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>();
        foreach (var query in await ScheduledQueries.DueAsync(db, now, ct))
        {
            await ScheduledQueries.RunAsync(db, query, http, now, ct);
            _log.Debug("Scheduled query {Name} ran: {Result}", query.Name, query.LastResult);
            await db.SaveChangesAsync(ct);
        }
    }
}
