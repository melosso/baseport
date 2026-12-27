using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class PortalSubjectTests : FormTestHost
{
    private const string AppsRoute = "/api/_admin/apps";
    private const string AppRoute = AppsRoute + "/{appId}";
    private const string PlacementRoute = "/api/portal/apps/{appId}/screens/{screenId}/placements/{fpid}";

    private readonly string _list = Ids.NewShortId(12), _feedback = Ids.NewShortId(12), _screen = Ids.NewShortId(12), _button = Ids.NewShortId(12);
    private string _jane = "", _sam = "", _employees = "", _table = "", _ben = "", _eva = "", _left = "", _app = "", _revision = "";

    private static FieldDefinition Field(string name, string type = "text", string options = "") =>
        new() { Id = Ids.NewShortId(12), Name = name, DataType = type, OptionsJson = options };

    private static JsonObject Row(string name, string? condition = null)
    {
        var row = new JsonObject
        {
            ["id"] = Ids.NewShortId(12),
            ["t"] = "row",
            ["cols"] = new JsonArray(new JsonObject { ["t"] = "col", ["w"] = 12, ["items"] = new JsonArray(name) })
        };
        if (condition != null) row["showIf"] = condition;
        return row;
    }

    private async Task<(string Form, string Release)> PublishFormAsync(string table, string title, string kind, JsonObject layout, JsonObject config)
    {
        config["audience"] = "authenticated";
        var draft = await SendAsync("POST", DraftsRoute, body: new JsonObject
        {
            ["tableId"] = table,
            ["title"] = title,
            ["kind"] = kind,
            ["document"] = new JsonObject
            {
                ["version"] = 1,
                ["title"] = title,
                ["description"] = "",
                ["actions"] = kind == "list" ? [] : new JsonArray("submit"),
                ["isReadOnly"] = false,
                ["layout"] = layout,
                ["config"] = config,
                ["distribution"] = "apps"
            }
        });
        AssertStatus(201, draft);
        Assert.Empty(draft.Diagnostics);
        AssertStatus(200, await PublishAsync(draft.Id, draft.Tag));
        await using var db = TestDb.Open(Connection);
        return (draft.Id, await db.FormReleases.Where(r => r.FormId == draft.Id).Select(r => r.Id).SingleAsync(Ct));
    }

    private JsonObject AppDocument((string Form, string Release) list, (string Form, string Release) feedback, string subject) => new()
    {
        ["version"] = 1,
        ["title"] = "Employee portal",
        ["theme"] = new JsonObject(),
        ["screens"] = new JsonArray(new JsonObject
        {
            ["id"] = _screen,
            ["title"] = "Directory",
            ["inMenu"] = true,
            ["columns"] = new JsonArray(new JsonArray(
                new JsonObject { ["id"] = _list, ["type"] = "form", ["form"] = list.Form, ["release"] = list.Release, ["operations"] = new JsonArray("list") },
                new JsonObject
                {
                    ["id"] = _feedback,
                    ["type"] = "form",
                    ["text"] = "Give feedback",
                    ["form"] = feedback.Form,
                    ["release"] = feedback.Release,
                    ["operations"] = new JsonArray("submit"),
                    ["openFrom"] = _list,
                    ["subject"] = subject
                }))
        })
    };

    // Returns the issues that block publication. Without issues the app is live for Jane and Sam.
    private async Task<JsonArray> SeedAsync(string? condition = null, string subject = "Colleague")
    {
        string field, jane, sam;
        await using (var db = TestDb.Open(Connection))
        {
            _jane = await SignInAsync(db);
            var other = new UserAccount { Id = Ids.NewShortId(12), Username = "sam", Role = AccountRoles.User };
            db.UserAccounts.Add(other);
            _sam = (await UserTokens.IssueAsync(db, other, DateTime.UtcNow)).AuthToken;
            (jane, sam) = (db.UserAccounts.Local.Single(u => u.Username == "jane").Id, other.Id);
            var employees = new TableDefinition { Id = Ids.NewShortId(12), Name = "Employees", Fields = [Field("Name"), Field("Status")] };
            employees.Fields[1].Position = 1;
            var reference = $$"""{"tableId":"{{employees.Id}}"}""";
            var feedback = new TableDefinition
            {
                Id = Ids.NewShortId(12),
                Name = "Feedback",
                Fields = [Field("Message"), Field("Colleague", "reference", reference), Field("Company", "reference", $$"""{"tableId":"{{ContactsId}}"}""")]
            };
            db.Tables.AddRange(employees, feedback);
            (_employees, _table) = (employees.Id, feedback.Id);
            string Person(string name, string status)
            {
                var id = Ids.NewShortId(12);
                db.Records.Add(new Record { Id = id, TableId = employees.Id, JsonData = new JsonObject { ["Name"] = name, ["Status"] = status }.ToJsonString() });
                return id;
            }
            (_ben, _eva, _left) = (Person("Ben", "active"), Person("Eva", "active"), Person("Lou", "left"));
            field = feedback.Fields.Single(f => f.Name == subject).Id;
            await db.SaveChangesAsync(Ct);
            await RecordIndexes.SyncAsync(db, employees);
            await RecordIndexes.SyncAsync(db, feedback);
        }
        var list = await PublishFormAsync(_employees, "Directory", "list", new() { ["rows"] = new JsonArray() }, new()
        {
            ["columns"] = new JsonArray("Name"),
            ["filters"] = new JsonArray(new JsonObject { ["field"] = "Status", ["op"] = "eq", ["value"] = "active" })
        });
        var form = await PublishFormAsync(_table, "Feedback", "form",
            new() { ["rows"] = new JsonArray(Row("Message"), Row("Colleague", condition), Row("Company")) }, []);

        var created = await SendAsync("POST", AppsRoute, body: new JsonObject { ["title"] = "Employee portal" });
        AssertStatus(201, created);
        _app = created.Id;
        var saved = await SendAsync("PUT", AppRoute + "/draft", app: _app, body: AppDocument(list, form, field), tag: created.Tag);
        AssertStatus(200, saved);
        var issues = saved.Body!["issues"]!.AsArray();
        if (issues.Count > 0) return issues;
        AssertStatus(200, await SendAsync("POST", AppRoute + "/publish", app: _app, tag: saved.Tag));
        foreach (var user in new[] { jane, sam })
            AssertStatus(200, await SendAsync("PUT", AppRoute + "/members/{userId}", app: _app, user: user, body: new JsonObject { ["screens"] = new JsonArray(_screen) }));
        await using var read = TestDb.Open(Connection);
        _revision = (await read.PortalApps.SingleAsync(a => a.Id == _app, Ct)).ActiveReleaseId!;
        return issues;
    }

    private Task<Response> SelectAsync(string record, string token, string? source = null) =>
        SendAsync("POST", PlacementRoute + "/context", _feedback, app: _app, screen: _screen, token: token, appRevision: _revision,
            body: new JsonObject { ["source"] = source ?? _list, ["record"] = record });

    private async Task<string> ProofAsync(string record, string token)
    {
        var selected = await SelectAsync(record, token);
        AssertStatus(200, selected);
        return (string)selected.Body!["token"]!;
    }

    private async Task<Response> SendFeedbackAsync(string token, string? proof, string? retry = null, string? colleague = null)
    {
        var schema = await SendAsync("GET", PlacementRoute + "/schema", _feedback, app: _app, screen: _screen, token: token);
        var parent = new JsonObject { ["Message"] = "Great work" };
        if (colleague != null) parent["Colleague"] = colleague;
        return await SendAsync("POST", PlacementRoute + "/submissions", _feedback, app: _app, screen: _screen, token: token, appRevision: _revision,
            retry: retry, context: proof, body: SubmissionBody((string?)schema.Body?["form"]?["publishedRevision"], parent));
    }

    private async Task<string[]> SubjectsAsync()
    {
        await using var db = TestDb.Open(Connection);
        return [.. (await db.Records.Where(r => r.TableId == _table).ToListAsync(Ct)).Select(r => (string)JsonNode.Parse(r.JsonData)!["Colleague"]!)];
    }

    [Fact]
    public async Task SubmissionStoresSelectedRow()
    {
        Assert.Empty(await SeedAsync());
        var selected = await SelectAsync(_ben, _jane);

        AssertStatus(200, await SendFeedbackAsync(_jane, (string)selected.Body!["token"]!, colleague: _eva));

        Assert.Equal("Ben", (string)selected.Body["label"]!);
        Assert.Equal([_ben], await SubjectsAsync());
    }

    [Fact]
    public async Task SubmissionRequiresOwnProof()
    {
        Assert.Empty(await SeedAsync());
        var proof = await ProofAsync(_ben, _jane);

        AssertStatus(409, await SendFeedbackAsync(_jane, null, colleague: _ben));
        AssertStatus(409, await SendFeedbackAsync(_jane, "forged"));
        AssertStatus(409, await SendFeedbackAsync(_sam, proof));

        Assert.Empty(await SubjectsAsync());
    }

    [Fact]
    public async Task ContextRefusesUnlistedRow()
    {
        Assert.Empty(await SeedAsync());

        AssertStatus(404, await SelectAsync(_left, _jane));
        AssertStatus(404, await SelectAsync(Ids.NewShortId(12), _jane));
        AssertStatus(404, await SelectAsync(_ben, _jane, _feedback));
    }

    [Fact]
    public async Task SubmissionRefusesRowRemovedFromList()
    {
        Assert.Empty(await SeedAsync());
        var proof = await ProofAsync(_ben, _jane);
        await using (var db = TestDb.Open(Connection))
        {
            (await db.Records.SingleAsync(r => r.Id == _ben, Ct)).JsonData = """{"Name":"Ben","Status":"left"}""";
            await db.SaveChangesAsync(Ct);
        }

        AssertStatus(404, await SendFeedbackAsync(_jane, proof));

        Assert.Empty(await SubjectsAsync());
    }

    [Fact]
    public async Task RetryKeepsSelectedRow()
    {
        Assert.Empty(await SeedAsync());
        var key = Guid.NewGuid().ToString();

        var first = await SendFeedbackAsync(_jane, await ProofAsync(_ben, _jane), key);
        var second = await SendFeedbackAsync(_jane, await ProofAsync(_ben, _jane), key);

        AssertStatus(200, first);
        Assert.Equal((string)first.Body!["receiptId"]!, (string)second.Body!["receiptId"]!);
        AssertStatus(409, await SendFeedbackAsync(_jane, await ProofAsync(_eva, _jane), key));
        Assert.Equal([_ben], await SubjectsAsync());
    }

    [Theory]
    [InlineData(null, "Company")]
    [InlineData("data.Message != ''", "Colleague")]
    public async Task PublicationRejectsUnsuitableField(string? condition, string subject)
    {
        var issues = await SeedAsync(condition, subject);

        Assert.Equal("Choose the field that receives the selected row.", (string)Assert.Single(issues)!["message"]!);
    }

    private Task<Response> PressAsync(string record, string token, string retry) =>
        SendAsync("POST", "/api/portal/apps/{appId}/screens/{screenId}/actions/{blockId}", app: _app, screen: _screen, block: _button, token: token,
            appRevision: _revision, retry: retry, body: new JsonObject { ["record"] = record });

    private async Task<JsonArray> AddButtonAsync(string table)
    {
        var json = ActionFlow.Read("""{"version":2,"trigger":{"type":"button"},"steps":[{"id":"mark","type":"update","set":{"Status":"'checked by ' + event.user"}}]}""")!.Json();
        var action = new ActionDef { Id = Ids.NewShortId(12), TableId = table, Name = "Check", TriggerKind = ActionTriggers.Button, StepsJson = json };
        await using (var db = TestDb.Open(Connection))
        {
            db.Actions.Add(action);
            db.ActionVersions.Add(new() { Id = Ids.NewShortId(12), ActionId = action.Id, Version = 1, Hash = ActionRunner.Hash(json), DefinitionJson = json });
            await db.SaveChangesAsync(Ct);
        }
        var current = await SendAsync("GET", AppRoute, app: _app);
        var document = current.Document.DeepClone();
        document["screens"]![0]!["columns"]![0]!.AsArray().Add(new JsonObject
        {
            ["id"] = _button,
            ["type"] = "button",
            ["text"] = "Check",
            ["openFrom"] = _list,
            ["action"] = action.Id
        });
        var saved = await SendAsync("PUT", AppRoute + "/draft", app: _app, body: document, tag: current.Tag);
        AssertStatus(200, saved);
        var issues = saved.Body!["issues"]!.AsArray();
        if (issues.Count > 0) return issues;
        AssertStatus(200, await SendAsync("POST", AppRoute + "/publish", app: _app, tag: saved.Tag));
        await using var read = TestDb.Open(Connection);
        _revision = (await read.PortalApps.SingleAsync(a => a.Id == _app, Ct)).ActiveReleaseId!;
        return issues;
    }

    [Fact]
    public async Task ButtonStartsOneRunForListedRow()
    {
        Assert.Empty(await SeedAsync());
        Assert.Empty(await AddButtonAsync(_employees));
        var key = Guid.NewGuid().ToString();

        AssertStatus(202, await PressAsync(_ben, _jane, key));
        AssertStatus(202, await PressAsync(_ben, _jane, key));
        AssertStatus(409, await PressAsync(_eva, _jane, key));
        AssertStatus(404, await PressAsync(_left, _jane, Guid.NewGuid().ToString()));

        await using var db = TestDb.Open(Connection);
        var run = await db.PendingActionRuns.SingleAsync(Ct);
        await ActionRunner.RunAsync(db, run, null!, Serilog.Log.Logger, Ct);
        Assert.Equal("checked by jane", (string)JsonNode.Parse((await db.Records.SingleAsync(r => r.Id == _ben, Ct)).JsonData)!["Status"]!);
    }

    [Fact]
    public async Task ButtonRefusesRevokedMember()
    {
        Assert.Empty(await SeedAsync());
        Assert.Empty(await AddButtonAsync(_employees));
        await using (var db = TestDb.Open(Connection))
            await db.PortalMembers.Where(m => db.UserAccounts.Any(u => u.Id == m.UserId && u.Username == "jane")).ExecuteDeleteAsync(Ct);

        AssertStatus(404, await PressAsync(_ben, _jane, Guid.NewGuid().ToString()));
        AssertStatus(401, await PressAsync(_ben, "forged", Guid.NewGuid().ToString()));

        await using var read = TestDb.Open(Connection);
        Assert.Equal(0, await read.PendingActionRuns.CountAsync(Ct));
    }

    [Fact]
    public async Task ButtonRequiresActionOnListTable()
    {
        Assert.Empty(await SeedAsync());

        Assert.Single(await AddButtonAsync(_table));
    }
}
