using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(RecordEvents))]
public sealed class ReviewTests : FormTestHost
{
    private const string InboxRoute = "/api/portal/reviews";
    private const string ReviewRoute = InboxRoute + "/{reviewId}";
    private const string DecisionRoute = ReviewRoute + "/decision";
    private const string AssignRoute = "/api/_admin/reviews/{id}/assign";

    private readonly string _orders = Ids.NewShortId(12), _lines = Ids.NewShortId(12);
    private string _jane = "", _janeToken = "", _rita = "", _ritaToken = "", _sam = "", _samToken = "", _action = "";

    public override void Dispose()
    {
        ActionDefCache.Reload([]);
        base.Dispose();
        GC.SuppressFinalize(this);
    }

    private static FieldDefinition Field(string name, string type = "text", string options = "") =>
        new() { Id = Ids.NewShortId(12), Name = name, DataType = type, OptionsJson = options };

    private string Flow(string review) => $$"""
        {"version":2,"trigger":{"type":"onCreate"},"steps":[{"id":"check","type":"branch","branches":[{"id":"high","name":"","when":"data.Total >= 5000","steps":[
            {"id":"decide","type":"review","assignee":"{{_rita}}","requester":"Owner","show":["Subject","Total"],"lines":"{{_lines}}","due":60,"expire":120{{review}}},
            {"id":"answer","type":"update","set":{"Status":"steps.decide.outcome"} }]}],
            "otherwise":[{"id":"confirm","type":"update","set":{"Status":"'confirmed'"} }]}]}
        """;

    // Jane requests, Rita reviews, Sam is another active account.
    private async Task SeedAsync(string scope = "", string review = "")
    {
        await using var db = TestDb.Open(Connection);
        _janeToken = await SignInAsync(db);
        _jane = db.UserAccounts.Local.Single().Id;
        async Task<(string, string)> PersonAsync(string name)
        {
            var account = new UserAccount { Id = Ids.NewShortId(12), Username = name, Role = AccountRoles.User, Scope = "north" };
            db.UserAccounts.Add(account);
            return (account.Id, (await UserTokens.IssueAsync(db, account, DateTime.UtcNow)).AuthToken);
        }
        (_rita, _ritaToken) = await PersonAsync("rita");
        (_sam, _samToken) = await PersonAsync("sam");
        db.Tables.AddRange(
            new TableDefinition
            {
                Id = _orders,
                Name = "Orders",
                ScopeField = scope,
                Fields = [Field("Subject"), Field("Total", "currency"), Field("Status"), Field("Owner"), Field("Region"), Field("Note")]
            },
            new TableDefinition { Id = _lines, Name = "Lines", Fields = [Field("Product"), Field("Order", "reference", $$"""{"tableId":"{{_orders}}"}""")] });
        await db.SaveChangesAsync(Ct);
        foreach (var table in await db.Tables.Include(t => t.Fields).ToListAsync(Ct)) await RecordIndexes.SyncAsync(db, table);

        var flow = ActionFlow.Read(Flow(review))!;
        var action = new ActionDef { Id = _action = Ids.NewShortId(12), TableId = _orders, Name = "Approve orders", TriggerKind = ActionTriggers.OnCreate, StepsJson = flow.Json() };
        Assert.Empty(await ActionEngine.CheckAsync(db, action, flow, Ct));
        db.Actions.Add(action);
        db.ActionVersions.Add(new() { Id = Ids.NewShortId(12), ActionId = action.Id, Version = 1, Hash = ActionRunner.Hash(action.StepsJson), DefinitionJson = action.StepsJson });
        await db.SaveChangesAsync(Ct);
        await ActionDefCache.ReloadFromDbAsync(db, Ct);
    }

    private async Task<string> OrderAsync(decimal total = 6250, string region = "north", string? owner = null)
    {
        await using var db = TestDb.Open(Connection);
        var order = new Record
        {
            Id = Ids.NewShortId(12),
            TableId = _orders,
            CreatedAt = DateTime.UtcNow,
            JsonData = new JsonObject { ["Subject"] = "Laptops", ["Total"] = total, ["Owner"] = owner ?? _jane, ["Region"] = region }.ToJsonString()
        };
        db.Records.Add(order);
        db.Records.Add(new() { Id = Ids.NewShortId(12), TableId = _lines, CreatedAt = DateTime.UtcNow, JsonData = new JsonObject { ["Product"] = "Laptop", ["Order"] = order.Id }.ToJsonString() });
        await db.SaveChangesAsync(Ct);
        await RunAsync();
        return order.Id;
    }

    // Every run gets a new context, as after a restart.
    private async Task RunAsync()
    {
        await using var services = new ServiceCollection().AddScoped(_ => TestDb.Open(Connection)).AddHttpClient().BuildServiceProvider();
        await Reviews.SweepAsync(services.GetRequiredService<IServiceScopeFactory>(), Ct);
        string[] due;
        await using (var db = TestDb.Open(Connection))
        {
            var now = DateTime.UtcNow;
            due = await db.PendingActionRuns.Where(r => r.Status == ActionRunStatus.Pending && r.NextAttemptAt <= now).Select(r => r.Id).ToArrayAsync(Ct);
        }
        foreach (var run in due) await JobScheduler.RunActionAsync(services.GetRequiredService<IServiceScopeFactory>(), run, Serilog.Log.Logger, Ct);
    }

    private async Task EditAsync(string record, string field, JsonNode value)
    {
        await using var db = TestDb.Open(Connection);
        var stored = await db.Records.SingleAsync(r => r.Id == record, Ct);
        var data = JsonNode.Parse(stored.JsonData)!;
        data[field] = value;
        stored.JsonData = data.ToJsonString();
        await db.SaveChangesAsync(Ct);
    }

    private async Task<string?> StatusAsync(string order)
    {
        await using var db = TestDb.Open(Connection);
        return (string?)JsonNode.Parse((await db.Records.SingleAsync(r => r.Id == order, Ct)).JsonData)!["Status"];
    }

    private async Task<RequestReview> PendingAsync()
    {
        await using var db = TestDb.Open(Connection);
        return await db.Reviews.SingleAsync(r => r.Status == ReviewStatus.Pending, Ct);
    }

    private async Task<int> CountAsync(string status)
    {
        await using var db = TestDb.Open(Connection);
        return await db.Reviews.CountAsync(r => r.Status == status, Ct);
    }

    private Task<Response> DecideAsync(RequestReview review, string outcome, string? reason = null, string? token = null, string? key = null) =>
        SendAsync("POST", DecisionRoute, review.Id, new JsonObject { ["outcome"] = outcome, ["reason"] = reason }, tag: Reviews.ETag(review).ToString(),
            token: token ?? _ritaToken, retry: key ?? Guid.NewGuid().ToString());

    [Theory]
    [InlineData("4999.99", "confirmed", 0)]
    [InlineData("5000", null, 1)]
    [InlineData("6250", null, 1)]
    public async Task ThresholdRoutesToReviewer(string total, string? status, int reviews)
    {
        await SeedAsync();

        var order = await OrderAsync(decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(status, await StatusAsync(order));
        Assert.Equal(reviews, await CountAsync(ReviewStatus.Pending));
    }

    [Fact]
    public async Task ReviewIsVisibleOnlyToReviewer()
    {
        await SeedAsync();
        await OrderAsync();
        var review = await PendingAsync();

        var mine = await SendAsync("GET", ReviewRoute, review.Id, token: _ritaToken);
        AssertStatus(200, mine);
        Assert.Equal(6250, (decimal)mine.Body!["fields"]![1]!["value"]!);
        Assert.Equal("Laptop", (string?)mine.Body["lines"]![0]!["Product"]);
        Assert.Single((await SendAsync("GET", InboxRoute, token: _ritaToken)).Body!["assigned"]!.AsArray());

        AssertStatus(404, await SendAsync("GET", ReviewRoute, review.Id, token: _samToken));
        AssertStatus(404, await SendAsync("GET", ReviewRoute, review.Id, token: _janeToken));
        AssertStatus(404, await DecideAsync(review, "approved", token: _samToken));
        AssertStatus(401, await DecideAsync(review, "approved", token: "forged"));
        Assert.Empty((await SendAsync("GET", InboxRoute, token: _samToken)).Body!["assigned"]!.AsArray());
    }

    [Fact]
    public async Task DecisionContinuesRunOnce()
    {
        await SeedAsync();
        var order = await OrderAsync();
        var review = await PendingAsync();
        var key = Guid.NewGuid().ToString();

        AssertStatus(200, await DecideAsync(review, "approved", key: key));
        AssertStatus(200, await DecideAsync(review, "approved", key: key));
        AssertStatus(409, await DecideAsync(review, "rejected", "Too expensive", key: key));
        AssertStatus(409, await DecideAsync(review, "rejected", "Too expensive"));
        await RunAsync();
        await RunAsync();

        Assert.Equal("approved", await StatusAsync(order));
        await using var db = TestDb.Open(Connection);
        Assert.Equal(ActionRunStatus.Done, (await db.PendingActionRuns.SingleAsync(Ct)).Status);
        Assert.Equal(1, await db.ActionTraces.CountAsync(t => t.StepId == "answer", Ct));
        var status = (await SendAsync("GET", InboxRoute, token: _janeToken)).Body!["requested"]!.AsArray();
        Assert.Equal("approved", (string?)Assert.Single(status)!["status"]);
    }

    [Fact]
    public async Task SimultaneousDecisionsHaveOneWinner()
    {
        await SeedAsync();
        await OrderAsync();
        var review = await PendingAsync();
        await using var first = TestDb.Open(Connection);
        await using var second = TestDb.Open(Connection);
        var late = await second.Reviews.SingleAsync(Ct);

        Assert.Equal(200, (await Reviews.DecideAsync(first, review.Id, _rita, "approved", "", Reviews.ETag(review).ToString(), "a", Ct)).Status);
        Reviews.Close(late, ReviewStatus.Rejected, DateTime.UtcNow);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(Ct));
        Assert.Equal(1, await CountAsync(ReviewStatus.Approved));
    }

    [Theory]
    [InlineData("rejected")]
    [InlineData("returned")]
    public async Task NegativeDecisionRequiresReason(string outcome)
    {
        await SeedAsync();
        await OrderAsync();
        var review = await PendingAsync();

        AssertStatus(400, await DecideAsync(review, outcome, " "));
        AssertStatus(200, await DecideAsync(review, outcome, "Add a quote."));
    }

    [Fact]
    public async Task CorrectionStartsNewReview()
    {
        await SeedAsync();
        var order = await OrderAsync();
        var first = await PendingAsync();
        AssertStatus(200, await DecideAsync(first, "returned", "Split the order."));
        await RunAsync();
        Assert.Equal(1, await CountAsync(ReviewStatus.Returned));

        await EditAsync(order, "Total", 5500);
        await RunAsync();

        var second = await PendingAsync();
        Assert.NotEqual(first.Id, second.Id);
        Assert.NotEqual(first.Digest, second.Digest);
        AssertStatus(409, await DecideAsync(first, "approved"));
        Assert.Null(await StatusAsync(order));
    }

    [Fact]
    public async Task CorrectionBelowThresholdIsConfirmed()
    {
        await SeedAsync();
        var order = await OrderAsync();
        AssertStatus(200, await DecideAsync(await PendingAsync(), "returned", "Split the order."));

        await EditAsync(order, "Total", 100);
        await RunAsync();

        Assert.Equal("confirmed", await StatusAsync(order));
        Assert.Equal(0, await CountAsync(ReviewStatus.Pending));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedRequestInvalidatesDecision(bool line)
    {
        await SeedAsync();
        var order = await OrderAsync();
        var review = await PendingAsync();
        string changed;
        await using (var db = TestDb.Open(Connection)) changed = line ? await db.Records.Where(r => r.TableId == _lines).Select(r => r.Id).SingleAsync(Ct) : order;
        await EditAsync(changed, line ? "Product" : "Total", line ? "Server" : 90000);

        AssertStatus(409, await DecideAsync(review, "approved"));
        await RunAsync();

        Assert.Null(await StatusAsync(order));
        Assert.NotEqual(review.Id, (await PendingAsync()).Id);
    }

    [Fact]
    public async Task ChangeAfterApprovalStartsNewReview()
    {
        await SeedAsync();
        var order = await OrderAsync();
        AssertStatus(200, await DecideAsync(await PendingAsync(), "approved"));

        await EditAsync(order, "Total", 90000);
        await RunAsync();
        await RunAsync();

        Assert.Null(await StatusAsync(order));
        Assert.Equal(1, await CountAsync(ReviewStatus.Pending));
    }

    [Fact]
    public async Task ReassignmentInvalidatesOldLink()
    {
        await SeedAsync();
        var order = await OrderAsync();
        var old = await PendingAsync();
        JsonObject To(string account) => new() { ["accountId"] = account };

        AssertStatus(409, await SendAsync("POST", AssignRoute, old.Id, To(_jane)));
        AssertStatus(200, await SendAsync("POST", AssignRoute, old.Id, To(_sam)));

        AssertStatus(404, await SendAsync("GET", ReviewRoute, old.Id, token: _ritaToken));
        AssertStatus(404, await DecideAsync(old, "approved"));
        AssertStatus(200, await DecideAsync(await PendingAsync(), "approved", token: _samToken));
        await RunAsync();
        Assert.Equal("approved", await StatusAsync(order));
    }

    [Fact]
    public async Task ReviewerCannotDecideOwnRequest()
    {
        await SeedAsync();

        var order = await OrderAsync(owner: _rita);

        Assert.Equal(0, await CountAsync(ReviewStatus.Pending));
        Assert.Null(await StatusAsync(order));
        await using var db = TestDb.Open(Connection);
        Assert.Equal(ActionRunStatus.Failed, (await db.PendingActionRuns.SingleAsync(Ct)).Status);
    }

    [Fact]
    public async Task ContributorCannotDecide()
    {
        await SeedAsync();
        var order = await OrderAsync();
        var review = await PendingAsync();
        await using (var db = TestDb.Open(Connection))
        {
            db.SubmissionReceipts.Add(new() { FormId = "f", PublishedRevision = "r", RecordId = order, ActorId = _rita, KeyHash = "k", Digest = "", RowIdsJson = "[]" });
            await db.SaveChangesAsync(Ct);
        }

        AssertStatus(403, await DecideAsync(review, "approved"));
    }

    [Fact]
    public async Task RevokedReviewerCannotDecide()
    {
        await SeedAsync("Region");
        await OrderAsync();
        var review = await PendingAsync();
        async Task ChangeAsync(Action<UserAccount> change)
        {
            await using var db = TestDb.Open(Connection);
            change(await db.UserAccounts.SingleAsync(u => u.Id == _rita, Ct));
            await db.SaveChangesAsync(Ct);
        }

        await ChangeAsync(u => u.Scope = "south");
        AssertStatus(404, await SendAsync("GET", ReviewRoute, review.Id, token: _ritaToken));
        AssertStatus(403, await DecideAsync(review, "approved"));

        await ChangeAsync(u => (u.Scope, u.IsDisabled) = ("north", true));
        AssertStatus(401, await DecideAsync(review, "approved"));
    }

    [Fact]
    public async Task MissingReviewerBlocksConfirmation()
    {
        await SeedAsync();
        await using (var db = TestDb.Open(Connection)) await db.UserAccounts.Where(u => u.Id == _rita).ExecuteDeleteAsync(Ct);

        var order = await OrderAsync();

        Assert.Null(await StatusAsync(order));
    }

    [Fact]
    public async Task ExpiryNeverApproves()
    {
        await SeedAsync();
        var order = await OrderAsync();
        var review = await PendingAsync();
        await using (var db = TestDb.Open(Connection))
        {
            var past = DateTime.UtcNow.AddMinutes(-1);
            await db.Reviews.ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, past), Ct);
            await db.PendingActionRuns.ExecuteUpdateAsync(s => s.SetProperty(r => r.NextAttemptAt, past), Ct);
        }

        AssertStatus(409, await DecideAsync(review, "approved"));
        await RunAsync();

        Assert.Equal("expired", await StatusAsync(order));
    }

    [Fact]
    public async Task StoppedProcessRefusesDecision()
    {
        await SeedAsync();
        await OrderAsync();
        var review = await PendingAsync();
        await using (var db = TestDb.Open(Connection)) await db.Actions.ExecuteUpdateAsync(s => s.SetProperty(a => a.IsEnabled, false), Ct);

        AssertStatus(409, await DecideAsync(review, "approved"));
    }

    [Fact]
    public async Task DeletedRequestClosesReview()
    {
        await SeedAsync();
        var order = await OrderAsync();
        await using (var db = TestDb.Open(Connection))
        {
            db.Records.Remove(await db.Records.SingleAsync(r => r.Id == order, Ct));
            await db.SaveChangesAsync(Ct);
        }

        await RunAsync();

        Assert.Equal(1, await CountAsync(ReviewStatus.Superseded));
        await using var read = TestDb.Open(Connection);
        Assert.Equal(ActionRunStatus.Closed, (await read.PendingActionRuns.SingleAsync(Ct)).Status);
    }

    [Fact]
    public async Task PagesEscapeContent()
    {
        await SeedAsync();
        var order = await OrderAsync();
        await EditAsync(order, "Subject", "<img src=x>");
        await RunAsync();
        var review = await PendingAsync();

        var inbox = await SendAsync("GET", ReviewEndpoints.Inbox, token: _ritaToken);
        var detail = await SendAsync("GET", ReviewEndpoints.Inbox + "/{reviewId}", review.Id, token: _ritaToken);

        Assert.Contains("&lt;img", (string)inbox.Body!, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", (string)inbox.Body! + (string)detail.Body!, StringComparison.Ordinal);
        Assert.Contains("data-money=\"6250\"", (string)detail.Body!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(""","assignee":"nobody123456" """, Reviews.ReviewerMissing)]
    [InlineData(""","expire":0""", "Let a review expire after 1 minute to 30 days.")]
    [InlineData(""","due":300""", "Set the due date and the reminder before the review expires.")]
    [InlineData(""","show":["Missing"]""", "Choose the fields that the reviewer sees.")]
    [InlineData(""","requester":"Total" """, "Choose a text field that holds the account ID of the requester.")]
    public async Task PublicationReportsReviewProblem(string change, string expected)
    {
        await SeedAsync();
        await using var db = TestDb.Open(Connection);
        var step = JsonNode.Parse(Flow(""))!;
        var review = step["steps"]![0]!["branches"]![0]!["steps"]![0]!.AsObject();
        foreach (var (name, value) in JsonNode.Parse("{" + change.Trim()[1..] + "}")!.AsObject().ToList()) review[name] = value?.DeepClone();

        var issues = await ActionEngine.CheckAsync(db, await db.Actions.AsNoTracking().SingleAsync(Ct), ActionFlow.Read(step.ToJsonString()), Ct);

        Assert.Contains(expected, issues.Select(i => i.Message));
    }

    [Fact]
    public async Task TitleDoesNotCopySensitiveField()
    {
        await SeedAsync();
        await using (var db = TestDb.Open(Connection))
            await db.Fields.Where(f => f.TableId == _orders && f.Name == "Subject").ExecuteUpdateAsync(f => f.SetProperty(x => x.IsSensitive, true), Ct);

        await OrderAsync();

        Assert.Equal("Orders", (await PendingAsync()).Title);
    }
}
