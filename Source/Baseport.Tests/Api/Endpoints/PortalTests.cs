using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class PortalTests : FormTestHost
{
    private const string AppsRoute = "/api/_admin/apps";
    private const string AppRoute = AppsRoute + "/{appId}";
    private const string MemberRoute = AppRoute + "/members/{userId}";
    private const string PageRoute = "/portal/{appId}/{screenId}";
    private const string ScreenRoute = "/api/portal/apps/{appId}/screens/{screenId}";
    private const string PlacementRoute = ScreenRoute + "/placements/{fpid}";

    private sealed record Portal(string Id, string Revision, string List, string ListBlock, string Create, string CreateBlock, string Detail, string DetailBlock);

    private string _jane = "", _janeId = "", _sam = "", _samId = "", _table = "";

    private async Task SeedAsync()
    {
        await using var db = TestDb.Open(Connection);
        _jane = await SignInAsync(db);
        var sam = new UserAccount { Id = Ids.NewShortId(12), Username = "sam", Role = AccountRoles.User };
        db.UserAccounts.Add(sam);
        _sam = (await UserTokens.IssueAsync(db, sam, DateTime.UtcNow)).AuthToken;
        _samId = sam.Id;
        _janeId = db.UserAccounts.Local.Single(u => u.Username == "jane").Id;
        var table = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Requests",
            Fields =
            [
                new() { Id = Ids.NewShortId(12), Name = "Subject", DataType = "text", IsRequired = true },
                new() { Id = Ids.NewShortId(12), Name = "Requester", DataType = "text" }
            ]
        };
        db.Tables.Add(table);
        _table = table.Id;
        await db.SaveChangesAsync(Ct);
    }

    private Task<Response> CreateAsync() => SendAsync("POST", AppsRoute,
        body: new JsonObject { ["title"] = "Purchasing", ["tableId"] = _table, ["ownerField"] = "Requester" });

    // Publishes the generated drafts, pins them and publishes the app.
    private async Task<Portal> PublishAppAsync(params string[] members)
    {
        var created = await CreateAsync();
        AssertStatus(201, created);
        var document = created.Document;
        foreach (var block in Blocks(document))
        {
            var form = (string)block["form"]!;
            var draft = await GetDraftAsync(form);
            Assert.Empty(draft.Diagnostics);
            if ((string?)draft.Body!["latestVersion"]!.ToString() == "0") AssertStatus(200, await PublishAsync(form, draft.Tag));
            block["release"] = await LatestReleaseAsync(form);
        }
        var saved = await SendAsync("PUT", AppRoute + "/draft", app: created.Id, body: document.DeepClone(), tag: created.Tag);
        AssertStatus(200, saved);
        Assert.Empty(saved.Body!["issues"]!.AsArray());
        var published = await SendAsync("POST", AppRoute + "/publish", app: created.Id, tag: saved.Tag);
        AssertStatus(200, published);

        var screens = document["screens"]!.AsArray();
        string Screen(int at) => (string)screens[at]!["id"]!;
        string Block(int at) => (string)screens[at]!["columns"]![0]![0]!["id"]!;
        foreach (var member in members)
            AssertStatus(200, await SendAsync("PUT", MemberRoute, app: created.Id, user: member,
                body: new JsonObject { ["screens"] = new JsonArray(Screen(0), Screen(1), Screen(2)) }));
        return new(created.Id, await ActiveReleaseAsync(created.Id), Screen(0), Block(0), Screen(1), Block(1), Screen(2), Block(2));
    }

    private static IEnumerable<JsonNode> Blocks(JsonNode document) =>
        from screen in document["screens"]!.AsArray()
        from column in screen!["columns"]!.AsArray()
        from block in column!.AsArray()
        where (string)block!["type"]! == "form"
        select block;

    private async Task<string> LatestReleaseAsync(string form)
    {
        await using var db = TestDb.Open(Connection);
        return await db.FormReleases.Where(r => r.FormId == form).OrderByDescending(r => r.Version).Select(r => r.Id).FirstAsync(Ct);
    }

    private async Task<string> ActiveReleaseAsync(string app)
    {
        await using var db = TestDb.Open(Connection);
        return (await db.PortalApps.SingleAsync(a => a.Id == app, Ct)).ActiveReleaseId!;
    }

    private async Task<string> FormOfAsync(string block)
    {
        await using var db = TestDb.Open(Connection);
        return await db.PortalPins.Where(p => p.PlacementId == block).Select(p => p.FormId).FirstAsync(Ct);
    }

    private Task<Response> SchemaAsync(Portal portal, string? token) =>
        SendAsync("GET", PlacementRoute + "/schema", portal.CreateBlock, app: portal.Id, screen: portal.Create, token: token);

    private async Task<Response> SubmitAsync(Portal portal, string token, string subject = "Laptop", string? retry = null, string? revision = null)
    {
        var schema = await SchemaAsync(portal, token);
        return await SendAsync("POST", PlacementRoute + "/submissions", portal.CreateBlock, app: portal.Id, screen: portal.Create, token: token, retry: retry,
            appRevision: revision ?? portal.Revision,
            body: SubmissionBody((string?)schema.Body?["form"]?["publishedRevision"], new JsonObject { ["Subject"] = subject }));
    }

    private Task<Response> ListAsync(Portal portal, string token) =>
        SendAsync("GET", PlacementRoute + "/list", portal.ListBlock, app: portal.Id, screen: portal.List, token: token);

    private Task<Response> ViewAsync(Portal portal, string record, string token) =>
        SendAsync("GET", PlacementRoute + "/form/{recordId}", portal.DetailBlock, app: portal.Id, screen: portal.Detail, record: record, token: token);

    [Fact]
    public async Task RequesterFindsAndEditsOwnRequest()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId, _samId);

        var submitted = await SubmitAsync(portal, _jane);
        AssertStatus(200, submitted);
        var listed = await ListAsync(portal, _jane);
        Assert.Equal(submitted.RecordId, (string)Assert.Single(listed.Body!["rows"]!.AsArray())!["id"]!);

        var viewed = await ViewAsync(portal, submitted.RecordId, _jane);
        AssertStatus(200, viewed);
        Assert.True((bool)viewed.Body!["canUpdate"]!);
        var edited = await SendAsync("PATCH", PlacementRoute + "/form/{recordId}", portal.DetailBlock, app: portal.Id, screen: portal.Detail,
            record: submitted.RecordId, token: _jane, tag: viewed.Tag, retry: Guid.NewGuid().ToString(), appRevision: portal.Revision,
            body: SubmissionBody(viewed.Revision, new JsonObject { ["Subject"] = "Monitor" }));
        AssertStatus(200, edited);

        await using var db = TestDb.Open(Connection);
        Assert.All(await db.SubmissionReceipts.ToListAsync(Ct), r => Assert.Equal(portal.Revision, r.AppReleaseId));
    }

    [Fact]
    public async Task OtherMemberCannotReadRequest()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId, _samId);
        var submitted = await SubmitAsync(portal, _jane);

        Assert.Empty((await ListAsync(portal, _sam)).Body!["rows"]!.AsArray());

        AssertStatus(404, await ViewAsync(portal, submitted.RecordId, _sam));
    }

    [Fact]
    public async Task AccountWithoutGrantSeesNothing()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);

        AssertStatus(404, await SchemaAsync(portal, _sam));
        AssertStatus(404, await SendAsync("GET", ScreenRoute, app: portal.Id, screen: portal.Create, token: _sam));
        AssertStatus(404, await SendAsync("GET", PageRoute, app: portal.Id, screen: portal.Create, token: _sam));
        AssertStatus(404, await SubmitAsync(portal, _sam));
        Assert.Empty((await SendAsync("GET", "/api/portal/apps", token: _sam)).Body!["rows"]!.AsArray());
    }

    [Fact]
    public async Task GrantCoversOnlyChosenScreens()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);
        await SendAsync("PUT", MemberRoute, app: portal.Id, user: _janeId, body: new JsonObject { ["screens"] = new JsonArray(portal.List) });

        AssertStatus(200, await ListAsync(portal, _jane));
        AssertStatus(404, await SchemaAsync(portal, _jane));
        var screen = await SendAsync("GET", ScreenRoute, app: portal.Id, screen: portal.List, token: _jane);

        Assert.DoesNotContain(portal.Create, screen.Body!.ToString());
        Assert.DoesNotContain(portal.Detail, screen.Body.ToString());
    }

    [Fact]
    public async Task RemovedMemberLosesAccess()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);
        AssertStatus(200, await SchemaAsync(portal, _jane));

        AssertStatus(200, await SendAsync("DELETE", MemberRoute, app: portal.Id, user: _janeId));

        AssertStatus(404, await SchemaAsync(portal, _jane));
    }

    [Fact]
    public async Task MissingSessionIsRefusedBeforeLookup()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);

        AssertStatus(401, await SchemaAsync(portal, null));
        AssertStatus(401, await SchemaAsync(portal with { Id = Ids.NewShortId(12) }, null));
        var page = await SendAsync("GET", PageRoute, app: portal.Id, screen: portal.Create);

        Assert.Equal(302, page.Status);
        Assert.Equal($"/auth/login?app={portal.Id}&screen={portal.Create}", page.Location);
    }

    [Fact]
    public async Task PlacementRefusesUndeclaredOperation()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);
        var submitted = await SubmitAsync(portal, _jane);

        // The same form is placed twice. Only the detail placement may show records.
        AssertStatus(404, await SendAsync("GET", PlacementRoute + "/form/{recordId}", portal.CreateBlock, app: portal.Id, screen: portal.Create,
            record: submitted.RecordId, token: _jane));
        AssertStatus(404, await SendAsync("GET", PlacementRoute + "/schema", portal.DetailBlock, app: portal.Id, screen: portal.Create, token: _jane));
        Assert.Equal("submit", Assert.Single((await SchemaAsync(portal, _jane)).Body!["form"]!["actions"]!.AsArray())!.ToString());
    }

    [Fact]
    public async Task WriteRequiresCurrentAppRevision()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);

        AssertStatus(409, await SubmitAsync(portal, _jane, revision: Ids.NewShortId(12)));
        AssertStatus(400, await SubmitAsync(portal, _jane, revision: ""));

        await using var db = TestDb.Open(Connection);
        Assert.Empty(await db.Records.ToListAsync(Ct));
    }

    [Fact]
    public async Task RetryReturnsOneReceipt()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);
        var key = Guid.NewGuid().ToString();

        var first = await SubmitAsync(portal, _jane, retry: key);
        var second = await SubmitAsync(portal, _jane, retry: key);

        Assert.Equal((string)first.Body!["receiptId"]!, (string)second.Body!["receiptId"]!);
        AssertStatus(409, await SubmitAsync(portal, _jane, "Other", key));
    }

    [Fact]
    public async Task PlacementKeepsPinnedVersion()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);
        var form = await FormOfAsync(portal.CreateBlock);
        var draft = await GetDraftAsync(form);
        draft.Document["title"] = "New title";
        var saved = await SaveDraftAsync(form, draft.Document, draft.Tag);

        AssertStatus(200, await PublishAsync(form, saved.Tag));

        Assert.Equal("Requests", (await SchemaAsync(portal, _jane)).FormTitle);
        AssertStatus(200, await SubmitAsync(portal, _jane));
    }

    [Fact]
    public async Task WithdrawnFormStaysClosedAfterRepublication()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);
        var form = await FormOfAsync(portal.CreateBlock);

        var draft = await GetDraftAsync(form);
        Assert.Equal("Purchasing", (string)Assert.Single(draft.Body!["apps"]!.AsArray())!);
        var withdrawn = await UnpublishAsync(form, draft.Tag);
        AssertStatus(404, await SchemaAsync(portal, _jane));
        AssertStatus(200, await PublishAsync(form, withdrawn.Tag));

        AssertStatus(404, await SchemaAsync(portal, _jane));
        var editor = await SendAsync("GET", AppRoute, app: portal.Id);
        Assert.NotEmpty(editor.Body!["issues"]!.AsArray());
        AssertStatus(422, await SendAsync("POST", AppRoute + "/publish", app: portal.Id, tag: editor.Tag));
    }

    [Fact]
    public async Task WithdrawnAppClosesEveryRoute()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);
        var editor = await SendAsync("GET", AppRoute, app: portal.Id);

        AssertStatus(200, await SendAsync("POST", AppRoute + "/unpublish", app: portal.Id, tag: editor.Tag));

        AssertStatus(404, await SchemaAsync(portal, _jane));
        AssertStatus(404, await SendAsync("GET", PageRoute, app: portal.Id, screen: portal.List, token: _jane));
    }

    [Fact]
    public async Task RestoredReleaseIsEditedAsDraft()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);
        var editor = await SendAsync("GET", AppRoute, app: portal.Id);
        editor.Document["title"] = "Renamed";
        var saved = await SendAsync("PUT", AppRoute + "/draft", app: portal.Id, body: editor.Document.DeepClone(), tag: editor.Tag);

        var restored = await SendAsync("POST", AppRoute + "/releases/{releaseId}/restore", app: portal.Id, release: portal.Revision, tag: saved.Tag);

        AssertStatus(200, restored);
        Assert.Equal("Purchasing", (string)restored.Document["title"]!);
        AssertStatus(200, await SendAsync("POST", AppRoute + "/publish", app: portal.Id, tag: restored.Tag));
        AssertStatus(409, await SubmitAsync(portal, _jane));
        AssertStatus(200, await SubmitAsync(portal, _jane, revision: await ActiveReleaseAsync(portal.Id)));
    }

    [Fact]
    public async Task SaveRejectsStaleEditor()
    {
        await SeedAsync();
        var created = await CreateAsync();
        var saved = await SendAsync("PUT", AppRoute + "/draft", app: created.Id, body: created.Document.DeepClone(), tag: created.Tag);

        AssertStatus(200, saved);
        AssertStatus(412, await SendAsync("PUT", AppRoute + "/draft", app: created.Id, body: created.Document.DeepClone(), tag: created.Tag));
    }

    [Fact]
    public async Task PublicationRejectsPublicForm()
    {
        await SeedAsync();
        var form = await CreatePublishedFormAsync(audience: "public");
        var created = await SendAsync("POST", AppsRoute, body: new JsonObject { ["title"] = "Help" });
        created.Document["screens"]![0]!["columns"]![0]!.AsArray().Add(new JsonObject
        {
            ["id"] = Ids.NewShortId(12),
            ["type"] = "form",
            ["form"] = form,
            ["release"] = await LatestReleaseAsync(form),
            ["operations"] = new JsonArray("submit")
        });

        var saved = await SendAsync("PUT", AppRoute + "/draft", app: created.Id, body: created.Document.DeepClone(), tag: created.Tag);

        var refused = await SendAsync("POST", AppRoute + "/publish", app: created.Id, tag: saved.Tag);
        AssertStatus(422, refused);
        Assert.Contains("sign-in required", (string)refused.Body!["detail"]!);
    }

    [Theory]
    [InlineData("accent", "red")]
    [InlineData("font", "comic")]
    [InlineData("spacing", "none")]
    public async Task SaveRejectsUnknownTheme(string key, string value)
    {
        await SeedAsync();
        var created = await CreateAsync();
        created.Document["theme"]![key] = value;

        AssertStatus(400, await SendAsync("PUT", AppRoute + "/draft", app: created.Id, body: created.Document.DeepClone(), tag: created.Tag));
    }

    [Fact]
    public async Task TableChangeRefusedWhileAppUsesOldVersion()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);
        await using var db = TestDb.Open(Connection);
        var field = await db.Fields.SingleAsync(f => f.TableId == _table && f.Name == "Subject", Ct);
        field.DataType = "number";
        await db.SaveChangesAsync(Ct);

        Assert.Contains("App 'Purchasing'", await PortalAccess.ConflictAsync(db, _table, Ct));
        AssertStatus(404, await SchemaAsync(portal, _jane));
    }

    [Fact]
    public async Task PageEscapesAuthorText()
    {
        await SeedAsync();
        var portal = await PublishAppAsync(_janeId);
        var editor = await SendAsync("GET", AppRoute, app: portal.Id);
        editor.Document["title"] = "<script>alert(1)</script>";
        var saved = await SendAsync("PUT", AppRoute + "/draft", app: portal.Id, body: editor.Document.DeepClone(), tag: editor.Tag);
        AssertStatus(200, await SendAsync("POST", AppRoute + "/publish", app: portal.Id, tag: saved.Tag));

        var page = await SendAsync("GET", PageRoute, app: portal.Id, screen: portal.List, token: _jane);

        AssertStatus(200, page);
        Assert.DoesNotContain("<script>alert", (string)page.Body!);
    }

    [Theory]
    [InlineData("#ffffff", "#000000")]
    [InlineData("#1a1a1a", "#ffffff")]
    [InlineData("#ffd400", "#000000")]
    public void AccentTextKeepsContrast(string accent, string expected) => Assert.Equal(expected, PortalEndpoints.Foreground(accent));

    [Theory]
    [InlineData("?app=", "/portal")]
    [InlineData("?app=abcdefghijkl&screen=mnopqrstuvwx&record=123456789012", "/portal/abcdefghijkl/mnopqrstuvwx?record=123456789012")]
    [InlineData("?review=abcdefghijkl", "/portal/reviews/abcdefghijkl")]
    [InlineData("?review=//evil.example", "/portal/reviews")]
    [InlineData("?app=//evil.example", null)]
    [InlineData("?app=abcdefghijkl&screen=../../x", null)]
    public void ReturnPathAcceptsOnlyOpaqueIds(string query, string? expected) =>
        Assert.Equal(expected, FormAccess.ReturnPath(new Microsoft.AspNetCore.Http.QueryCollection(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(query))));
}
