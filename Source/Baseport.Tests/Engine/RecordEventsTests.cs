using Xunit;
using Baseport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Baseport.Tests;

[CollectionDefinition(nameof(RecordEvents), DisableParallelization = true)]
public class RecordEventsCollection;

[Collection(nameof(RecordEvents))]
public class RecordEventsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;

    public RecordEventsTests()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(new RecordChangeInterceptor())
            .Options);
        _db.Database.EnsureCreated();
    }

    [Fact]
    public async Task WritesEmitCreateUpdateAndDeleteInOrder()
    {
        _db.Tables.Add(new TableDefinition { Id = "table-1", Name = "T", CreatedAt = DateTime.UtcNow });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var channel = RecordEvents.TrySubscribe()!;
        try
        {
            var record = new Record
            {
                Id = Ids.NewShortId(12),
                TableId = "table-1",
                JsonData = """{"reference":"A-1"}""",
                CreatedAt = DateTime.UtcNow
            };

            _db.Records.Add(record);
            await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

            record.JsonData = """{"reference":"A-2"}""";
            await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

            _db.Records.Remove(record);
            await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

            var seen = new List<RecordEvent>();
            while (channel.Reader.TryRead(out var e))
                if (e.TableId == "table-1") seen.Add(e);

            Assert.Equal(new[] { "create", "update", "delete" }, seen.Select(e => e.Action));

            Assert.Null(seen[2].Json);
        }
        finally
        {
            RecordEvents.Unsubscribe(channel);
        }
    }

    [Fact]
    public async Task WriteSetsUpdatedAt()
    {
        _db.Tables.Add(new TableDefinition { Id = "table-2", Name = "U", CreatedAt = DateTime.UtcNow });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var created = DateTime.UtcNow.AddDays(-1);
        var record = new Record
        {
            Id = Ids.NewShortId(12),
            TableId = "table-2",
            JsonData = """{"reference":"A-1"}""",
            CreatedAt = created
        };

        _db.Records.Add(record);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(created, record.UpdatedAt);

        record.JsonData = """{"reference":"A-2"}""";
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.True(record.UpdatedAt > created);

        var stamped = record.UpdatedAt;
        _db.ChangeTracker.Clear();
        var reloaded = await _db.Records.SingleAsync(r => r.Id == record.Id, TestContext.Current.CancellationToken);
        Assert.Equal(stamped, reloaded.UpdatedAt);

        var undated = new Record { Id = Ids.NewShortId(12), TableId = "table-2", JsonData = "{}" };
        _db.Records.Add(undated);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.True(undated.UpdatedAt > created);
    }

    [Fact]
    public async Task SaveWithoutRecordChangeEmitsNoEvent()
    {
        var channel = RecordEvents.TrySubscribe()!;
        try
        {
            _db.AppSettings.Add(new AppSettings());
            await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

            var mine = new List<RecordEvent>();
            while (channel.Reader.TryRead(out var e))
                if (e.TableId is "table-1" or "table-2") mine.Add(e);

            Assert.Empty(mine);
        }
        finally
        {
            RecordEvents.Unsubscribe(channel);
        }
    }

    [Fact]
    public async Task FactoryContextPublishes()
    {
        var file = Path.Combine(Path.GetTempPath(), $"bp-{Ids.NewShortId(8)}.db");
        try
        {
            using var db = AppDbContext.Open($"Data Source={file}");
            await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
            db.Tables.Add(new TableDefinition { Id = "table-3", Name = "V", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);

            var channel = RecordEvents.TrySubscribe()!;
            try
            {
                var record = new Record { Id = Ids.NewShortId(12), TableId = "table-3", JsonData = "{}" };
                db.Records.Add(record);
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);

                Assert.True(channel.Reader.TryRead(out var e));
                Assert.Equal("create", e!.Action);
                Assert.NotEqual(default, record.UpdatedAt);
            }
            finally
            {
                RecordEvents.Unsubscribe(channel);
            }
        }
        finally
        {
            foreach (var path in new[] { file, file + "-wal", file + "-shm" })
                if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void UnsubscribingRemovesTheSubscriber()
    {
        var before = RecordEvents.SubscriberCount;
        var channel = RecordEvents.TrySubscribe()!;
        Assert.Equal(before + 1, RecordEvents.SubscriberCount);
        RecordEvents.Unsubscribe(channel);
        Assert.Equal(before, RecordEvents.SubscriberCount);
    }

    [Fact]
    public void SubscriptionOverLimitIsRefused()
    {
        var saved = RecordEvents.MaxSubscribers;
        RecordEvents.MaxSubscribers = RecordEvents.SubscriberCount;
        try
        {
            var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            var (channel, refusal) = PublicApiEndpoints.OpenSubscription(ctx, "table-1", null);

            Assert.Null(channel);
            Assert.Equal(503, Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>(refusal).StatusCode);
            Assert.Equal("30", ctx.Response.Headers.RetryAfter.ToString());
        }
        finally
        {
            RecordEvents.MaxSubscribers = saved;
        }
    }

    [Fact]
    public void ClosedSubscriptionReleasesSlot()
    {
        var saved = RecordEvents.MaxSubscribers;
        RecordEvents.MaxSubscribers = RecordEvents.SubscriberCount + 1;
        try
        {
            var first = RecordEvents.TrySubscribe();
            Assert.NotNull(first);
            Assert.Null(RecordEvents.TrySubscribe());

            RecordEvents.Unsubscribe(first);
            RecordEvents.Unsubscribe(first);

            var second = RecordEvents.TrySubscribe();
            Assert.NotNull(second);
            Assert.Null(RecordEvents.TrySubscribe());
            RecordEvents.Unsubscribe(second);
        }
        finally
        {
            RecordEvents.MaxSubscribers = saved;
        }
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public void SubscriberReceivesOnlyItsTableAndRecord()
    {
        var table = RecordEvents.TrySubscribe("mine")!;
        var record = RecordEvents.TrySubscribe("mine", "r2")!;
        try
        {
            RecordEvents.Publish(new("create", "mine", "r1", "{}"));
            for (var i = 0; i < 300; i++) RecordEvents.Publish(new("create", "other", "x", "{}"));

            Assert.True(table.Reader.TryRead(out var e));
            Assert.Equal("r1", e.RecordId);
            Assert.False(table.Reader.TryRead(out _));
            Assert.False(record.Reader.TryRead(out _));
        }
        finally
        {
            RecordEvents.Unsubscribe(table);
            RecordEvents.Unsubscribe(record);
        }
    }

    [Fact]
    public async Task SlowSubscriberIsClosedAfterQueuedEvents()
    {
        var channel = RecordEvents.TrySubscribe("mine")!;
        try
        {
            for (var i = 0; i < 300; i++) RecordEvents.Publish(new("create", "mine", $"r{i}", "{}"));

            var seen = new List<string>();
            await foreach (var e in channel.Reader.ReadAllAsync(TestContext.Current.CancellationToken)) seen.Add(e.RecordId);

            Assert.Equal(Enumerable.Range(0, 256).Select(i => $"r{i}"), seen);
        }
        finally
        {
            RecordEvents.Unsubscribe(channel);
        }
    }
}
