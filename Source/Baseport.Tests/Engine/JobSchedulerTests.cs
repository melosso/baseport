using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(RecordEvents))]
public sealed class JobSchedulerTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"baseport-scheduler-{Guid.NewGuid():N}.db");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AppDbContext Db() => TestDb.Open($"Data Source={_path}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_path) + "*")) File.Delete(file);
    }

    [Fact]
    public async Task SlowActionDoesNotDelayJobs()
    {
        await using (var db = Db())
        {
            await SchemaBootstrap.ApplyAsync(db);
            foreach (var job in db.JobConfigs) job.Enabled = job.Key == "heartbeat";
            db.Tables.Add(new() { Id = "orders", Name = "Orders", CreatedAt = DateTime.UtcNow });
            db.Records.Add(new() { Id = "order", TableId = "orders", JsonData = "{}", CreatedAt = DateTime.UtcNow });
            var action = new ActionDef
            {
                Id = "notify",
                TableId = "orders",
                Name = "Notify",
                TriggerKind = ActionTriggers.OnCreate,
                StepsJson = """[{"type":"httpRequest","url":"https://203.0.113.9/hook"}]"""
            };
            db.Actions.Add(action);
            ActionEngine.Enqueue(db, "orders", "order", action.TriggerKind, action.Id, ActionRunner.Hash(action.StepsJson));
            await db.SaveChangesAsync(Ct);
        }
        var remote = new SlowRemote();
        await using var services = Services(remote);
        using var scheduler = new JobScheduler(services.GetRequiredService<IServiceScopeFactory>());

        await scheduler.TickAsync(Ct, Ct);
        await remote.Called.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await DueAsync();
        await scheduler.TickAsync(Ct, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await using (var db = Db())
            Assert.NotNull((await db.JobConfigs.SingleAsync(j => j.Key == "heartbeat", Ct)).LastRunAt);
        Assert.Equal(1, remote.Calls);
        remote.Answer.SetResult();
        await scheduler.StartAsync(Ct);
        await scheduler.StopAsync(Ct);
        await using var read = Db();
        Assert.Equal(ActionRunStatus.Done, (await read.PendingActionRuns.SingleAsync(Ct)).Status);
    }

    [Fact]
    public async Task SlowActionDoesNotDelayOtherActions()
    {
        await using (var db = Db())
        {
            await SchemaBootstrap.ApplyAsync(db);
            foreach (var job in db.JobConfigs) job.Enabled = false;
            db.Tables.Add(new() { Id = "orders", Name = "Orders", CreatedAt = DateTime.UtcNow });
            db.Records.Add(new() { Id = "order", TableId = "orders", JsonData = "{}", CreatedAt = DateTime.UtcNow });
            foreach (var host in new[] { "slow", "fast" })
            {
                var action = new ActionDef
                {
                    Id = host,
                    TableId = "orders",
                    Name = host,
                    TriggerKind = ActionTriggers.OnCreate,
                    StepsJson = $$"""[{"type":"httpRequest","url":"https://203.0.113.9/{{host}}"}]"""
                };
                db.Actions.Add(action);
                ActionEngine.Enqueue(db, "orders", "order", action.TriggerKind, action.Id, ActionRunner.Hash(action.StepsJson));
                await db.SaveChangesAsync(Ct);
            }
        }
        var remote = new SlowRemote("/slow");
        await using var services = Services(remote);
        using var scheduler = new JobScheduler(services.GetRequiredService<IServiceScopeFactory>());

        await scheduler.TickAsync(Ct, Ct);
        await remote.Called.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        for (var i = 0; i < 100 && await StatusAsync("fast") != ActionRunStatus.Done; i++) await Task.Delay(100, Ct);

        Assert.Equal(ActionRunStatus.Done, await StatusAsync("fast"));
        Assert.NotEqual(ActionRunStatus.Done, await StatusAsync("slow"));
        remote.Answer.SetResult();
        await scheduler.StartAsync(Ct);
        await scheduler.StopAsync(Ct);
        Assert.Equal(ActionRunStatus.Done, await StatusAsync("slow"));
    }

    private ServiceProvider Services(SlowRemote remote) => new ServiceCollection()
        .AddScoped(_ => Db())
        .AddSingleton<IHttpClientFactory>(remote)
        .AddSingleton<ImportRunner>()
        .BuildServiceProvider();

    private async Task<string> StatusAsync(string actionId)
    {
        await using var db = Db();
        return (await db.PendingActionRuns.AsNoTracking().SingleAsync(r => r.ActionDefId == actionId, Ct)).Status;
    }

    private async Task DueAsync()
    {
        await using var db = Db();
        var job = await db.JobConfigs.SingleAsync(j => j.Key == "heartbeat", Ct);
        (job.LastRunAt, job.NextRunAt) = (null, DateTime.UtcNow.AddMinutes(-1));
        await db.SaveChangesAsync(Ct);
    }

    private sealed class SlowRemote(string slowPath = "") : HttpMessageHandler, IHttpClientFactory
    {
        public TaskCompletionSource Called { get; } = new();
        public TaskCompletionSource Answer { get; } = new();
        public int Calls { get; private set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.RequestUri!.AbsolutePath.StartsWith(slowPath, StringComparison.Ordinal)) return new(HttpStatusCode.OK);
            Calls++;
            Called.TrySetResult();
            await Answer.Task.WaitAsync(cancellationToken);
            return new(HttpStatusCode.OK);
        }
    }
}
