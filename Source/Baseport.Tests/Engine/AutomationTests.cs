using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(RecordEvents))]
public sealed class AutomationTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Filename=:memory:");
    private readonly Service _service = new();
    private readonly string _orders = Ids.NewShortId(12), _products = Ids.NewShortId(12), _tasks = Ids.NewShortId(12);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public AutomationTests()
    {
        _connection.Open();
        using var db = Db();
        db.Database.EnsureCreated();
        db.Tables.AddRange(
            new TableDefinition { Id = _orders, Name = "Orders", Fields = [Field("Total", "currency"), Field("Status"), Field("Region"), Field("Secret", "password")] },
            new TableDefinition { Id = _products, Name = "Products", Fields = [Field("Sku"), Field("Stock", "number"), Field("Region")] },
            new TableDefinition { Id = _tasks, Name = "Tasks", Fields = [Field("Title"), Field("Region")] });
        db.SaveChanges();
        foreach (var table in db.Tables.Include(t => t.Fields).ToList()) RecordIndexes.SyncAsync(db, table).GetAwaiter().GetResult();
        ProxyTarget.Configure(new AppSettings());
    }

    public void Dispose()
    {
        ActionDefCache.Reload([]);
        _connection.Dispose();
    }

    private AppDbContext Db() => TestDb.Open(_connection);

    private static FieldDefinition Field(string name, string type = "text") => new() { Id = Ids.NewShortId(12), Name = name, DataType = type };

    private sealed class Service : HttpMessageHandler, IHttpClientFactory
    {
        public Func<HttpRequestMessage, string, HttpResponseMessage> Reply { get; set; } = (_, _) => new(HttpStatusCode.OK);
        public List<(string Key, string Body)> Posts { get; } = [];
        public int Calls { get; private set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            if (request.Content != null) Posts.Add((request.Headers.GetValues("Idempotency-Key").Single(), body));
            return Reply(request, body);
        }
    }

    private string Threshold => $$"""
        {"version":2,"trigger":{"type":"onCreate"},"steps":[{"id":"check","type":"branch","branches":[
            {"id":"high","name":"From 5,000","when":"data.Total >= 5000","steps":[
                {"id":"task","type":"create","table":"{{_tasks}}","set":{"Title":"'Review ' + data.Total"} },
                {"id":"hold","type":"update","set":{"Status":"'waiting'"} }]}],
            "otherwise":[{"id":"approve","type":"update","set":{"Status":"'approved'"} }]}]}
        """;

    private string Inventory => $$"""
        {"version":2,"trigger":{"type":"schedule","cron":"0 6 * * *","zone":"Europe/Amsterdam"},"steps":[
            {"id":"stock","type":"http","method":"GET","url":"https://203.0.113.9/stock","items":"data.rows","fields":[{"name":"sku","type":"text"},{"name":"qty","type":"number"}]},
            {"id":"each","type":"forEach","source":"stock","max":100,"continueOnError":true,"steps":[
                {"id":"known","type":"filter","when":"item.sku != ''"},
                {"id":"save","type":"update","table":"{{_products}}","filters":[{"field":"Sku","op":"eq","value":"item.sku"}],"set":{"Stock":"item.qty"} }]}]}
        """;

    private async Task<ActionDef> PublishAsync(string definition, AppDbContext? open = null)
    {
        await using var own = open == null ? Db() : null;
        var db = open ?? own!;
        var flow = ActionFlow.Read(definition)!;
        var action = new ActionDef
        {
            Id = Ids.NewShortId(12),
            TableId = _orders,
            Name = "Test",
            TriggerKind = flow.Trigger.Type,
            StepsJson = flow.Json(),
            SecretHash = "set",
            NextRunAt = flow.Trigger.NextAfter(DateTime.UtcNow)
        };
        Assert.Empty(await ActionEngine.CheckAsync(db, action, flow, Ct));
        db.Actions.Add(action);
        AddVersion(db, action, 1);
        await db.SaveChangesAsync(Ct);
        await ActionDefCache.ReloadFromDbAsync(db, Ct);
        return action;
    }

    private static void AddVersion(AppDbContext db, ActionDef action, int version) => db.ActionVersions.Add(new()
    {
        Id = Ids.NewShortId(12),
        ActionId = action.Id,
        Version = version,
        Hash = ActionRunner.Hash(action.StepsJson),
        DefinitionJson = action.StepsJson
    });

    private async Task<string> AddAsync(string table, string json)
    {
        await using var db = Db();
        var record = new Record { Id = Ids.NewShortId(12), TableId = table, JsonData = json, CreatedAt = DateTime.UtcNow };
        db.Records.Add(record);
        await db.SaveChangesAsync(Ct);
        return record.Id;
    }

    private async Task<JsonNode> ReadAsync(string record)
    {
        await using var db = Db();
        return JsonNode.Parse((await db.Records.SingleAsync(r => r.Id == record, Ct)).JsonData)!;
    }

    // A new context for every pass, as after a restart.
    private async Task<PendingActionRun> AdvanceAsync()
    {
        await using var db = Db();
        var run = await db.PendingActionRuns.SingleAsync(Ct);
        await ActionRunner.RunAsync(db, run, _service, Serilog.Log.Logger, Ct);
        return run;
    }

    private async Task DecideAsync(string decision)
    {
        await using var db = Db();
        Assert.Null(await ActionEngine.DecideAsync(db, await db.PendingActionRuns.SingleAsync(Ct), decision, "operator", Ct));
        await db.SaveChangesAsync(Ct);
    }

    private async Task<int> CountAsync(string table)
    {
        await using var db = Db();
        return await db.Records.CountAsync(r => r.TableId == table, Ct);
    }

    private async Task<string[]> IssuesAsync(string definition)
    {
        await using var db = Db();
        return [.. (await ActionEngine.CheckAsync(db, new() { TableId = _orders, Name = "Test" }, ActionFlow.Read(definition), Ct)).Select(i => i.Message)];
    }

    [Theory]
    [InlineData("4999.99", "approved", 0)]
    [InlineData("5000", "waiting", 1)]
    [InlineData("6250", "waiting", 1)]
    public async Task BranchTakesFirstMatchOrFallback(string total, string status, int tasks)
    {
        await PublishAsync(Threshold);
        var order = await AddAsync(_orders, $$"""{"Total":{{total}}}""");

        var run = await AdvanceAsync();

        Assert.Equal(ActionRunStatus.Done, run.Status);
        Assert.Equal(status, (string?)(await ReadAsync(order))["Status"]);
        Assert.Equal(tasks, await CountAsync(_tasks));
    }

    [Fact]
    public async Task QueuedRunKeepsItsVersion()
    {
        var action = await PublishAsync(Threshold);
        var order = await AddAsync(_orders, """{"Total":6000}""");
        await using (var db = Db())
        {
            db.Update(action);
            action.StepsJson = ActionFlow.Read(Threshold.Replace("5000", "9000", StringComparison.Ordinal))!.Json();
            AddVersion(db, action, 2);
            await db.SaveChangesAsync(Ct);
        }

        await AdvanceAsync();

        Assert.Equal("waiting", (string?)(await ReadAsync(order))["Status"]);
    }

    [Fact]
    public async Task WaitSurvivesRestart()
    {
        await PublishAsync($$"""
            {"version":2,"trigger":{"type":"onCreate"},"steps":[
                {"id":"task","type":"create","table":"{{_tasks}}","set":{"Title":"'Call'"} },
                {"id":"pause","type":"wait","minutes":60},
                {"id":"close","type":"update","set":{"Status":"'total ' + data.Total"} }]}
            """);
        var order = await AddAsync(_orders, """{"Total":10}""");

        var waiting = await AdvanceAsync();
        await using (var db = Db())
        {
            (await db.Records.SingleAsync(r => r.Id == order, Ct)).JsonData = """{"Total":20}""";
            using (ActionTriggerGuard.Suppress()) await db.SaveChangesAsync(Ct);
        }
        var done = await AdvanceAsync();

        Assert.Equal(ActionRunStatus.Pending, waiting.Status);
        Assert.InRange(waiting.NextAttemptAt, DateTime.UtcNow.AddMinutes(58), DateTime.UtcNow.AddMinutes(61));
        Assert.Equal(ActionRunStatus.Done, done.Status);
        Assert.Equal("total 20", (string?)(await ReadAsync(order))["Status"]);
        Assert.Equal(1, await CountAsync(_tasks));
    }

    [Fact]
    public async Task StaleWorkerCannotAdvanceRun()
    {
        await PublishAsync(Threshold);
        await AddAsync(_orders, """{"Total":6000}""");
        await using var stale = Db();
        var copy = await stale.PendingActionRuns.SingleAsync(Ct);
        await AdvanceAsync();

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ActionRunner.RunAsync(stale, copy, _service, Serilog.Log.Logger, Ct));

        Assert.Equal(1, await CountAsync(_tasks));
    }

    [Fact]
    public async Task SyncRetriesOnlyFailedItem()
    {
        await PublishAsync(Inventory);
        var first = await AddAsync(_products, """{"Sku":"007","Stock":1}""");
        var last = await AddAsync(_products, """{"Sku":"9","Stock":1}""");
        _service.Reply = (_, _) => new(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"data":{"rows":[{"sku":"007","qty":"12"},{"sku":"","qty":3},{"sku":"missing","qty":4},{"sku":"9","qty":5}]}}""")
        };
        await using (var db = Db())
        {
            (await db.Actions.SingleAsync(Ct)).NextRunAt = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync(Ct);
            await ActionEngine.QueueSchedulesAsync(db, DateTime.UtcNow, Ct);
        }

        var failed = await AdvanceAsync();
        var added = await AddAsync(_products, """{"Sku":"missing","Stock":0}""");
        await using (var db = Db())
        {
            (await db.Records.SingleAsync(r => r.Id == first, Ct)).JsonData = """{"Sku":"007","Stock":99}""";
            await db.SaveChangesAsync(Ct);
        }
        var done = await AdvanceAsync();

        Assert.Equal(ActionRunStatus.Pending, failed.Status);
        Assert.StartsWith("1 of 4 items failed.", failed.LastError);
        Assert.Equal(ActionRunStatus.Done, done.Status);
        Assert.Equal(4, (double)(await ReadAsync(added))["Stock"]!);
        Assert.Equal(5, (double)(await ReadAsync(last))["Stock"]!);
        Assert.Equal(99, (double)(await ReadAsync(first))["Stock"]!);
        Assert.Equal(1, _service.Calls);
    }

    [Fact]
    public async Task UnchangedRecordIsNotWritten()
    {
        var flow = ActionFlow.Read(Inventory)!;
        var id = await AddAsync(_products, """{"Sku":"9","Stock":5}""");
        await using var db = Db();
        var before = (await db.Records.AsNoTracking().SingleAsync(r => r.Id == id, Ct)).UpdatedAt;
        var action = new ActionDef { Id = "a", TableId = _orders, TriggerKind = flow.Trigger.Type };

        var traces = await FlowRunner.PreviewAsync(db, action, flow, new(), new Dictionary<string, JsonNode?>
        {
            ["stock"] = JsonNode.Parse("""{"data":{"rows":[{"sku":"9","qty":5},{"sku":"9","qty":6}]}}""")
        }, null, Ct);

        Assert.Equal([false, true], traces.Where(t => t.StepId == "save").Select(t => (bool)JsonNode.Parse(t.OutputJson)!["changed"]!));
        Assert.Equal(before, (await db.Records.AsNoTracking().SingleAsync(r => r.Id == id, Ct)).UpdatedAt);
    }

    [Fact]
    public async Task RetriedItemKeepsDeliveryKey()
    {
        await PublishAsync($$"""
            {"version":2,"trigger":{"type":"onCreate"},"steps":[
                {"id":"list","type":"query","table":"{{_products}}","limit":10},
                {"id":"each","type":"forEach","source":"list","max":10,"continueOnError":true,"steps":[
                    {"id":"send","type":"http","method":"POST","url":"https://203.0.113.9/hook","supportsIdempotency":true,"body":{"sku":"item.Sku"} }]}]}
            """);
        await AddAsync(_products, """{"Sku":"A"}""");
        await AddAsync(_products, """{"Sku":"B"}""");
        await AddAsync(_orders, """{"Total":1}""");
        var refuse = true;
        _service.Reply = (_, body) => new(refuse && body.Contains("\"B\"", StringComparison.Ordinal) ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);

        await AdvanceAsync();
        refuse = false;
        var done = await AdvanceAsync();

        Assert.Equal(ActionRunStatus.Done, done.Status);
        Assert.Equal(3, _service.Posts.Count);
        Assert.Equal(_service.Posts.Single(p => p.Body.Contains("\"A\"", StringComparison.Ordinal)).Key[..^1], _service.Posts[^1].Key[..^1]);
        Assert.Equal(_service.Posts[1], _service.Posts[2]);
        Assert.NotEqual(_service.Posts[0].Key, _service.Posts[1].Key);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, ActionRunStatus.Pending)]
    [InlineData(HttpStatusCode.InternalServerError, ActionRunStatus.Uncertain)]
    public async Task FailedDeliveryIsClassified(HttpStatusCode answer, string status)
    {
        await PublishAsync("""
            {"version":2,"trigger":{"type":"onCreate"},"steps":[{"id":"send","type":"http","method":"POST","url":"https://203.0.113.9/hook","body":{"total":"data.Total","apiKey":"'abc'"} }]}
            """);
        await AddAsync(_orders, """{"Total":1}""");
        _service.Reply = (_, _) => new(answer);

        var run = await AdvanceAsync();

        Assert.Equal(status, run.Status);
        await using var db = Db();
        var trace = await db.ActionTraces.SingleAsync(Ct);
        Assert.Equal(TraceResult.Failed, trace.Result);
        Assert.DoesNotContain("abc", trace.InputJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DisabledActionStopsBeforeWrite()
    {
        var action = await PublishAsync(Threshold);
        await AddAsync(_orders, """{"Total":6000}""");
        await using (var db = Db())
        {
            (await db.Actions.SingleAsync(a => a.Id == action.Id, Ct)).IsEnabled = false;
            await db.SaveChangesAsync(Ct);
        }

        var stopped = await AdvanceAsync();

        Assert.Equal(ActionRunStatus.Failed, stopped.Status);
        Assert.Equal(0, await CountAsync(_tasks));
    }

    [Fact]
    public async Task DeletedRecordKeepsItsValues()
    {
        await PublishAsync($$"""
            {"version":2,"trigger":{"type":"onDelete"},"steps":[{"id":"log","type":"create","table":"{{_tasks}}","set":{"Title":"'Removed ' + data.Total"} }]}
            """);
        var order = await AddAsync(_orders, """{"Total":12}""");
        await using (var db = Db())
        {
            db.Records.Remove(await db.Records.SingleAsync(r => r.Id == order, Ct));
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(ActionRunStatus.Done, (await AdvanceAsync()).Status);

        await using var read = Db();
        Assert.Contains("Removed 12", (await read.Records.SingleAsync(r => r.TableId == _tasks, Ct)).JsonData, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("eq", "5", 1)]
    [InlineData("eq", "data.Total", 1)]
    [InlineData("ne", "5", 1)]
    [InlineData("gt", "4", 2)]
    public async Task QueryComparesNumbers(string op, string value, int expected)
    {
        await AddAsync(_products, """{"Stock":5}""");
        await AddAsync(_products, """{"Stock":50}""");
        var flow = ActionFlow.Read($$"""
            {"version":2,"trigger":{"type":"onCreate"},"steps":[{"id":"q","type":"query","table":"{{_products}}","limit":9,"filters":[{"field":"Stock","op":"{{op}}","value":"{{value}}"}]}]}
            """)!;
        await using var db = Db();

        var traces = await FlowRunner.PreviewAsync(db, new() { TableId = _orders, TriggerKind = "onCreate" }, flow, new() { Data = new() { ["Total"] = 5 } },
            new Dictionary<string, JsonNode?>(), null, Ct);

        Assert.Equal(expected, (int)JsonNode.Parse(Assert.Single(traces).OutputJson)!["count"]!);
    }

    [Fact]
    public async Task TraceMasksSensitiveFields()
    {
        await AddAsync(_products, """{"Sku":"Lindenlaan 47","Stock":5}""");
        await using var db = Db();
        await db.Fields.Where(f => f.TableId == _products && f.Name == "Sku").ExecuteUpdateAsync(f => f.SetProperty(x => x.IsSensitive, true), Ct);
        var flow = ActionFlow.Read($$"""
            {"version":2,"trigger":{"type":"onCreate"},"steps":[{"id":"q","type":"query","table":"{{_products}}","limit":9,"filters":[{"field":"Sku","op":"eq","value":"data.Address"}]}]}
            """)!;

        var trace = Assert.Single(await FlowRunner.PreviewAsync(db, new() { TableId = _orders, TriggerKind = "onCreate" }, flow,
            new() { Data = new() { ["Address"] = "Lindenlaan 47" } }, new Dictionary<string, JsonNode?>(), null, Ct));

        Assert.Equal(1, (int)JsonNode.Parse(trace.OutputJson)!["count"]!);
        Assert.DoesNotContain("Lindenlaan", trace.InputJson + trace.OutputJson);
    }

    [Fact]
    public async Task RunStaysInsideCustomer()
    {
        await using (var db = Db())
        {
            foreach (var table in await db.Tables.ToListAsync(Ct)) table.ScopeField = "Region";
            await db.SaveChangesAsync(Ct);
        }
        await PublishAsync($$"""
            {"version":2,"trigger":{"type":"onCreate"},"steps":[
                {"id":"list","type":"query","table":"{{_products}}","limit":10},
                {"id":"note","type":"create","table":"{{_tasks}}","set":{"Title":"'Found ' + steps.list.count","Region":"'south'"} }]}
            """);
        await AddAsync(_products, """{"Sku":"A","Region":"north"}""");
        await AddAsync(_products, """{"Sku":"B","Region":"south"}""");
        await AddAsync(_orders, """{"Total":1,"Region":"north"}""");

        Assert.Equal(ActionRunStatus.Done, (await AdvanceAsync()).Status);

        await using var read = Db();
        var note = JsonNode.Parse((await read.Records.SingleAsync(r => r.TableId == _tasks, Ct)).JsonData)!;
        Assert.Equal(("Found 1", "north"), ((string?)note["Title"], (string?)note["Region"]));
    }

    [Theory]
    [InlineData("2026-03-28T06:00:00", "2026-03-29T01:00:00")]
    [InlineData("2026-10-24T02:00:00", "2026-10-25T00:30:00")]
    public void ScheduleRunsOnceWhenClockChanges(string after, string expected)
    {
        var trigger = new FlowTrigger(ActionTriggers.Schedule, "30 2 * * *", "Europe/Amsterdam");

        var next = trigger.NextAfter(DateTime.Parse(after + "Z", null, System.Globalization.DateTimeStyles.AdjustToUniversal))!.Value;

        Assert.Equal(expected, next.ToString("s"));
        Assert.True(trigger.NextAfter(next) > next.AddHours(20));
    }

    [Fact]
    public async Task DowntimeRunsLatestOccurrenceOnce()
    {
        var action = await PublishAsync(Inventory);
        var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        await using var db = Db();
        var stored = await db.Actions.SingleAsync(a => a.Id == action.Id, Ct);
        stored.NextRunAt = now.AddDays(-5).Date.AddHours(5);
        await db.SaveChangesAsync(Ct);

        await ActionEngine.QueueSchedulesAsync(db, now, Ct);
        stored.NextRunAt = now.Date.AddHours(5);
        await db.SaveChangesAsync(Ct);
        await ActionEngine.QueueSchedulesAsync(db, now, Ct);

        var run = await db.PendingActionRuns.SingleAsync(Ct);
        Assert.Contains("2026-12-20T06:00:00", run.StateJson, StringComparison.Ordinal);
        Assert.Equal(now.Date.AddDays(1).AddHours(5), stored.NextRunAt);
    }

    [Theory]
    [InlineData("""{"id":"a","type":"update","set":{"Status":"steps.later.id"} },{"id":"later","type":"query","table":"T","limit":1}""", "not available here")]
    [InlineData("""{"id":"a","type":"compute","expr":"1"},{"id":"a","type":"compute","expr":"1"}""", "own ID")]
    [InlineData("""{"id":"a","type":"branch","branches":[{"id":"b","name":"","when":"data.Total > 1","steps":[]}]}""", "match no condition")]
    [InlineData("""{"id":"q","type":"query","table":"T","limit":5},{"id":"a","type":"update","set":{"Total":"steps.q.first.Title"} }""", "expects number, not text")]
    [InlineData("""{"id":"q","type":"query","table":"T","limit":5000}""", "between 1 and 200")]
    [InlineData("""{"id":"q","type":"query","table":"T","limit":5},{"id":"e","type":"forEach","source":"q","steps":[{"id":"c","type":"compute","expr":"item.Title"}]}""", "between 1 and 1000")]
    [InlineData("""{"id":"w","type":"wait","minutes":100000}""", "30 days")]
    [InlineData("""{"id":"a","type":"compute","expr":"data.Secret"}""", "Unknown field")]
    [InlineData("""{"id":"a","type":"http","method":"POST","url":"http://169.254.169.254/latest"}""", "private")]
    [InlineData("""{"id":"a","type":"update","set":{"Secret":"'x'"} }""", "cannot be set")]
    public async Task PublicationReportsProblem(string steps, string expected)
    {
        var issues = await IssuesAsync($$"""{"version":2,"trigger":{"type":"onCreate"},"steps":[{{steps.Replace("\"T\"", $"\"{_tasks}\"", StringComparison.Ordinal)}}]}""");

        Assert.Contains(issues, i => i.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ResultOfOtherBranchIsUnavailable()
    {
        var issues = await IssuesAsync($$"""
            {"version":2,"trigger":{"type":"onCreate"},"steps":[
                {"id":"b","type":"branch","branches":[{"id":"x","name":"","when":"data.Total > 1","steps":[{"id":"q","type":"query","table":"{{_tasks}}","limit":1}]}],"otherwise":[]},
                {"id":"c","type":"compute","expr":"steps.q.count"}]}
            """);

        Assert.Equal(["Value: 'steps.q.count' is not available here."], issues);
    }

    [Fact]
    public async Task SchemaChangeProtectsPublishedAutomation()
    {
        await PublishAsync(Threshold);
        await using var db = Db();
        (await db.Fields.SingleAsync(f => f.TableId == _tasks && f.Name == "Title", Ct)).Name = "Subject";
        await db.SaveChangesAsync(Ct);

        Assert.Contains("'Test'", await FormContract.ConflictAsync(db, _tasks, Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RecordStepsSaveInsideTransaction()
    {
        await PublishAsync(Threshold);
        await AddAsync(_orders, """{"Total":6000}""");
        var saves = new List<bool>();
        await using var db = Db();
        db.SavingChanges += (_, _) =>
        {
            if (db.ChangeTracker.Entries<Record>().Any(e => e.State is EntityState.Added or EntityState.Modified))
                saves.Add(db.Database.CurrentTransaction != null);
        };

        await ActionRunner.RunAsync(db, await db.PendingActionRuns.SingleAsync(Ct), _service, Serilog.Core.Logger.None, Ct);

        Assert.Equal([true, true], saves);
    }
}
