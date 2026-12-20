using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(RecordEvents))]
public sealed class AutomationEndpointTests : FormTestHost
{
    private const string ActionsRoute = "/api/_admin/actions";
    private const string ActionRoute = ActionsRoute + "/{apid}";
    private const string HookRoute = "/api/hooks/{apid}";

    public override void Dispose()
    {
        ActionDefCache.Reload([]);
        base.Dispose();
        GC.SuppressFinalize(this);
    }

    private JsonObject Definition(string trigger, string expression = "'Hello'") => JsonNode.Parse($$"""
        {"version":2,"trigger":{{trigger}},"steps":[{"id":"add","type":"create","table":"{{ContactsId}}","set":{"Subject":"{{expression}}"} }]}
        """)!.AsObject();

    private async Task<Response> CreateAsync(JsonObject definition)
    {
        var created = await SendAsync("POST", ActionsRoute + "/flows", body: new JsonObject { ["tableId"] = ContactsId, ["name"] = "Test", ["definition"] = definition });
        AssertStatus(200, created);
        return created;
    }

    private async Task<(string Id, string Key)> HookAsync()
    {
        var created = await CreateAsync(Definition("""{"type":"webhook","fields":[{"name":"title","type":"text"}]}""", "event.title"));
        var key = (string)(await SendAsync("POST", ActionRoute + "/key", created.Id)).Body!["key"]!;
        AssertStatus(200, await SendAsync("POST", ActionRoute + "/publish", created.Id));
        return (created.Id, key);
    }

    private async Task<int> RunsAsync()
    {
        await using var db = TestDb.Open(Connection);
        return await db.PendingActionRuns.CountAsync(Ct);
    }

    [Fact]
    public async Task DraftStartsDisabled()
    {
        var created = await CreateAsync(Definition("""{"type":"onCreate"}"""));

        Assert.False((bool)created.Body!["isEnabled"]!);
        AssertStatus(400, await SendAsync("PATCH", ActionRoute, created.Id, new JsonObject { ["isEnabled"] = true }));

        var published = await SendAsync("POST", ActionRoute + "/publish", created.Id);
        AssertStatus(200, published);
        Assert.True((bool)published.Body!["isEnabled"]!);
        Assert.Equal(1, (int)published.Body["version"]!);
    }

    [Fact]
    public async Task DraftDoesNotChangePublishedVersion()
    {
        var created = await CreateAsync(Definition("""{"type":"onCreate"}"""));
        var published = await SendAsync("POST", ActionRoute + "/publish", created.Id);
        JsonObject Edit(JsonNode? at) => new() { ["name"] = "Test", ["updatedAt"] = at?.DeepClone(), ["definition"] = Definition("""{"type":"onCreate"}""", "'Changed'") };

        AssertStatus(409, await SendAsync("PUT", ActionRoute + "/draft", created.Id, Edit(created.Body!["updatedAt"])));
        var saved = await SendAsync("PUT", ActionRoute + "/draft", created.Id, Edit(published.Body!["updatedAt"]));
        AssertStatus(200, saved);

        await using (var db = TestDb.Open(Connection)) Assert.Contains("Hello", (await db.Actions.SingleAsync(Ct)).StepsJson, StringComparison.Ordinal);
        Assert.Equal(2, (int)(await SendAsync("POST", ActionRoute + "/publish", created.Id)).Body!["version"]!);
        Assert.Equal(2, (await SendAsync("GET", ActionRoute + "/versions", created.Id)).Body!.AsArray().Count);
    }

    [Fact]
    public async Task PublicationKeepsLiveForm()
    {
        var form = await CreateDraftAsync();
        AssertStatus(200, await PublishAsync(form.Id, form.Tag));
        var created = await CreateAsync(Definition("""{"type":"onCreate"}"""));

        AssertStatus(200, await SendAsync("POST", ActionRoute + "/publish", created.Id));

        var revision = (string?)(await GetSchemaAsync(form.Id)).Body!["publishedRevision"];
        AssertStatus(200, await SubmitAsync(form.Id, SubmissionBody(revision, new JsonObject { ["Subject"] = "Lamp" }), revision: revision));
        await using var db = TestDb.Open(Connection);
        Assert.Equal(created.Id, (await db.PendingActionRuns.SingleAsync(Ct)).ActionDefId);
    }

    [Fact]
    public async Task PublishRejectsInvalidDraft()
    {
        var created = await CreateAsync(Definition("""{"type":"onCreate"}""", "steps.none.id"));

        var refused = await SendAsync("POST", ActionRoute + "/publish", created.Id);

        AssertStatus(400, refused);
        Assert.Equal("add", (string)refused.Body!["issues"]![0]!["stepId"]!);
    }

    [Fact]
    public async Task TestWritesNothing()
    {
        var created = await CreateAsync(Definition("""{"type":"onCreate"}""", "data.Subject"));

        var tested = await SendAsync("POST", ActionRoute + "/test", created.Id, new JsonObject
        {
            ["definition"] = Definition("""{"type":"onCreate"}""", "data.Subject"),
            ["data"] = new JsonObject { ["Subject"] = "Sample" }
        });

        AssertStatus(200, tested);
        Assert.Equal("Sample", (string)tested.Body![0]!["input"]!["set"]!["Subject"]!);
        await using var db = TestDb.Open(Connection);
        Assert.Equal((0, 0), (await db.Records.CountAsync(Ct), await db.PendingActionRuns.CountAsync(Ct)));
    }

    [Fact]
    public async Task HookRefusesWrongKeyBeforeReading()
    {
        var (id, key) = await HookAsync();
        var read = false;
        Task Read() { read = true; return Task.CompletedTask; }
        var body = new JsonObject { ["title"] = "One" };

        AssertStatus(401, await SendAsync("POST", HookRoute, id, body, eventId: "e1", beforeRead: Read));
        AssertStatus(401, await SendAsync("POST", HookRoute, id, body, token: key + "0", eventId: "e1", beforeRead: Read));
        AssertStatus(401, await SendAsync("POST", HookRoute, Ids.NewShortId(12), body, token: key, eventId: "e1", beforeRead: Read));

        Assert.False(read);
        Assert.Equal(0, await RunsAsync());
    }

    [Fact]
    public async Task HookRecognizesReplay()
    {
        var (id, key) = await HookAsync();
        Task<Response> Send(string title, string? eventId = "e1") => SendAsync("POST", HookRoute, id, new JsonObject { ["title"] = title }, token: key, eventId: eventId);

        var first = await Send("One");
        var second = await Send("One");

        AssertStatus(202, first);
        AssertStatus(202, second);
        Assert.Equal((string)first.Body!["run"]!, (string)second.Body!["run"]!);
        AssertStatus(409, await Send("Two"));
        AssertStatus(400, await Send("One", null));
        Assert.Equal(1, await RunsAsync());
    }

    [Fact]
    public async Task HookValidatesPayload()
    {
        var (id, key) = await HookAsync();

        AssertStatus(400, await SendAsync("POST", HookRoute, id, new JsonObject { ["title"] = 5 }, token: key, eventId: "e1"));
        AssertStatus(400, await SendAsync("POST", HookRoute, id, new JsonArray(), token: key, eventId: "e1"));

        Assert.Equal(0, await RunsAsync());
    }
}
