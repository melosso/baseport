using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class FormDraftTests : FormTestHost
{
    [Fact]
    public async Task PublishReturns412AfterAccessRuleChange()
    {
        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var review = draft.Body!["reviewHash"]!.GetValue<string>();
        await using var db = TestDb.Open(Connection);
        (await db.Tables.SingleAsync(Ct)).CreateRule = "0";
        await db.SaveChangesAsync(Ct);
        AssertStatus(412, await PublishAsync(id, draft.Tag, review: review));
        Assert.False(await db.FormReleases.AnyAsync(Ct));

        var current = await GetDraftAsync(id);
        var published = await PublishAsync(id, current.Tag, review: current.Body!["reviewHash"]!.GetValue<string>());
        Assert.Equal(1, published.Body!["latestVersion"]!.GetValue<int>());
    }

    [Fact]
    public async Task FormListDisplaysPublicationStatusAndLiveSettings()
    {
        async Task<string> Rows() => (await SendAsync("GET", FormListFragment)).Body!.GetValue<string>();
        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var rows = await Rows();
        Assert.Contains("Draft", rows);
        Assert.DoesNotContain("copyEmbed", rows);

        var published = await PublishAsync(id, draft.Tag);
        rows = await Rows();
        Assert.Contains("Published", rows);
        Assert.Contains("v1", rows);
        Assert.Contains("copyEmbed", rows);

        var document = draft.Document;
        document["title"] = "New <title>";
        document["config"]!["audience"] = "authenticated";
        var saved = await SaveDraftAsync(id, document, published.Tag);
        rows = await Rows();
        Assert.Contains("Unpublished changes", rows);
        Assert.Contains("Public", rows);
        Assert.Contains("Contact us", rows);
        Assert.DoesNotContain("New <title>", rows);

        await UnpublishAsync(id, saved.Tag);
        rows = await Rows();
        Assert.Contains("Unpublished", rows);
        Assert.Contains("Sign-in required", rows);
        Assert.Contains("New &lt;title&gt;", rows);
        Assert.DoesNotContain("copyEmbed", rows);
    }

    [Fact]
    public async Task CreateRejectsUnknownAction()
    {
        var result = await SendAsync("POST", FormsRoute, body: new JsonObject
        {
            ["tableId"] = ContactsId,
            ["actions"] = new JsonArray("update"),
            ["title"] = "Edit",
            ["layoutJson"] = """{"rows":[{"cols":[{"items":["Subject"]}]}]}"""
        });
        AssertStatus(400, result);
        Assert.Contains("action", result.Body!["errors"]!.ToString());
    }

    [Fact]
    public async Task DraftChangesAreHiddenUntilPublish()
    {
        var created = await CreateDraftAsync();
        AssertStatus(201, created);
        Assert.NotEmpty(created.Tag);

        var id = created.Id;
        var draft = created.Document;
        Assert.Contains("Subject", draft["layout"]!.ToJsonString());
        Assert.DoesNotContain("Internal", draft["layout"]!.ToJsonString());
        AssertStatus(404, await GetSchemaAsync(id));

        var published = await PublishAsync(id, created.Tag);
        AssertStatus(200, published);

        var live = await GetSchemaAsync(id);
        Assert.Equal("Contact us", live.FormTitle);

        draft["title"] = "Next version";
        var saved = await SaveDraftAsync(id, draft, published.Tag);
        AssertStatus(200, saved);
        Assert.NotEqual(published.Tag, saved.Tag);
        AssertStatus(412, await SaveDraftAsync(id, draft, published.Tag));
        AssertStatus(412, await PublishAsync(id, published.Tag));
        AssertStatus(409, await SendAsync("PATCH", FormRoute, id, new JsonObject { ["title"] = "Legacy" }));
        Assert.True(JsonNode.DeepEquals(live.Body, (await GetSchemaAsync(id)).Body));

        var withdrawn = await UnpublishAsync(id, saved.Tag);
        AssertStatus(200, withdrawn);
        AssertStatus(404, await GetSchemaAsync(id));

        var reopened = await GetDraftAsync(id);
        Assert.Equal("Next version", (string?)reopened.Document["title"]);
        AssertStatus(200, await PublishAsync(id, reopened.Tag));
        Assert.Equal("Next version", (await GetSchemaAsync(id)).FormTitle);
    }

    [Fact]
    public async Task PublishRejectsIncompleteDraftAndKeepsLiveForm()
    {
        var created = await CreateDraftAsync();
        var id = created.Id;
        var published = await PublishAsync(id, created.Tag);
        var draft = created.Document;
        draft["layout"] = new JsonObject { ["rows"] = new JsonArray() };
        AssertStatus(400, await SaveDraftAsync(id, draft));

        var saved = await SaveDraftAsync(id, draft, published.Tag);
        AssertStatus(200, saved);
        Assert.NotEmpty(saved.Diagnostics);

        var failed = await PublishAsync(id, saved.Tag);
        AssertStatus(422, failed);
        Assert.Equal("Contact us", (await GetSchemaAsync(id)).FormTitle);
    }

    [Fact]
    public async Task PreviewReturnsPublicFieldsWithoutSaving()
    {
        var created = await CreateDraftAsync();
        var id = created.Id;
        var draft = created.Document;
        draft["title"] = "Unsaved preview";
        var preview = await PreviewAsync(id, draft);
        AssertStatus(200, preview);
        Assert.Equal("Unsaved preview", preview.FormTitle);
        Assert.DoesNotContain("Internal", preview.Body!["table"]!.ToJsonString());

        var unchanged = await GetDraftAsync(id);
        Assert.Equal(created.Tag, unchanged.Tag);
        Assert.Equal("Contact us", (string?)unchanged.Document["title"]);
        AssertStatus(404, await GetSchemaAsync(id));

        await using var db = TestDb.Open(Connection);
        Assert.False(await db.Records.AnyAsync(Ct));
        Assert.False(await db.PendingActionRuns.AnyAsync(Ct));
    }

    [Fact]
    public async Task SaveReturns412ForConcurrentEdit()
    {
        await CreateDraftAsync();
        await using var first = TestDb.Open(Connection);
        await using var second = TestDb.Open(Connection);
        var a = await first.FormConfigs.SingleAsync(Ct);
        var b = await second.FormConfigs.SingleAsync(Ct);
        a.DraftJson = "first";
        b.DraftJson = "second";
        Assert.Null(await FormDraftEndpoints.SaveRevisionAsync(first, a, new DefaultHttpContext(), false, Ct));

        var conflict = await FormDraftEndpoints.SaveRevisionAsync(second, b, new DefaultHttpContext(), false, Ct);
        Assert.Equal(412, Assert.IsAssignableFrom<IStatusCodeHttpResult>(conflict).StatusCode);
        Assert.Equal("first", await first.FormConfigs.AsNoTracking().Select(f => f.DraftJson).SingleAsync(Ct));
    }

    [Fact]
    public async Task CreateAcceptsIncompleteLayoutAndRejectsUnknownVersion()
    {
        var document = new JsonObject
        {
            ["version"] = 1,
            ["title"] = "Custom",
            ["description"] = "",
            ["actions"] = new JsonArray("submit"),
            ["layout"] = new JsonObject { ["rows"] = new JsonArray() },
            ["config"] = new JsonObject()
        };
        var body = new JsonObject { ["tableId"] = ContactsId, ["document"] = document };
        var created = await SendAsync("POST", DraftsRoute, body: body);
        AssertStatus(201, created);
        Assert.NotEmpty(created.Diagnostics);
        Assert.Equal("Custom", (string?)created.Document["title"]);

        document["version"] = 2;
        AssertStatus(400, await SendAsync("POST", DraftsRoute, body: body));
    }

    [Fact]
    public async Task PatchAndDeleteRequireCurrentEditorTag()
    {
        var created = await CreateDraftAsync();
        var id = created.Id;
        var published = await PublishAsync(id, created.Tag);
        var edit = new JsonObject { ["title"] = "Updated" };
        AssertStatus(400, await SendAsync("PATCH", FormRoute, id, edit));
        AssertStatus(412, await SendAsync("PATCH", FormRoute, id, edit, created.Tag));
        Assert.Equal(published.Tag, (await SendAsync("GET", FormRoute, id)).Tag);

        var saved = await SendAsync("PATCH", FormRoute, id, edit, published.Tag);
        AssertStatus(200, saved);
        AssertStatus(200, await SubmitAsync(id, new JsonObject { ["Subject"] = "Example" }));

        const string confirm = "?confirm=true";
        AssertStatus(400, await SendAsync("DELETE", FormRoute, id, query: confirm));
        AssertStatus(412, await SendAsync("DELETE", FormRoute, id, tag: published.Tag, query: confirm));
        AssertStatus(400, await SendAsync("DELETE", FormRoute, id, tag: saved.Tag));
        AssertStatus(200, await SendAsync("DELETE", FormRoute, id, tag: saved.Tag, query: confirm));
        AssertStatus(404, await GetSchemaAsync(id));

        var history = await SendAsync("GET", ReleasesRoute, id);
        Assert.Equal(2, (int?)history.Body!["total"]);
        Assert.Equal(1, (int?)history.Body!["rows"]![0]!["submissionCount"]);

        await using var db = TestDb.Open(Connection);
        Assert.Single(db.Records);
    }

    [Fact]
    public async Task SaveAndPreviewRejectOversizedDocument()
    {
        var created = await CreateDraftAsync();
        var id = created.Id;
        var document = created.Document;
        var deep = new JsonObject();
        for (var i = 0; i < 15; i++) deep = new JsonObject { ["nested"] = deep };
        document["config"] = deep;
        AssertStatus(400, await SaveDraftAsync(id, document, created.Tag));

        document["config"] = new JsonObject();
        document["layout"] = new JsonArray(Enumerable.Range(0, 257).Select(_ => new JsonObject()).ToArray());
        AssertStatus(400, await PreviewAsync(id, document));
        Assert.Equal(created.Tag, (await GetDraftAsync(id)).Tag);
    }

    [Fact]
    public async Task DraftReportsAudienceAndDestinationChanges()
    {
        await using var db = TestDb.Open(Connection);
        await SignInAsync(db);
        var table = await db.Tables.SingleAsync(Ct);
        table.IsProxy = true;
        table.ProxyUrl = "https://example.test/first?token=private";
        table.ProxyTokenProtected = "secret";
        await db.SaveChangesAsync(Ct);

        var created = await CreateDraftAsync();
        var id = created.Id;
        var first = await PublishAsync(id, created.Tag);
        var document = first.Document;
        document["config"]!["audience"] = "authenticated";
        var saved = await SaveDraftAsync(id, document, first.Tag);
        Assert.Contains("permissions", saved.Changes);
        Assert.DoesNotContain("private", saved.Body!.ToString());
        Assert.DoesNotContain("secret", saved.Body!.ToString());

        table.ProxyUrl = "https://example.test/second";
        await db.SaveChangesAsync(Ct);

        var edited = await GetDraftAsync(id);
        Assert.Contains("destinations", edited.Changes);
        Assert.Contains("destination.changed", edited.Diagnostics.ToString());
        AssertStatus(422, await PublishAsync(id, saved.Tag));
        AssertStatus(404, await GetSchemaAsync(id));
        AssertStatus(200, await UnpublishAsync(id, saved.Tag));
    }

    [Fact]
    public async Task NewListShowsOneColumn()
    {
        var created = await SendAsync("POST", DraftsRoute, body: new JsonObject { ["tableId"] = ContactsId, ["kind"] = "list" });

        Assert.Single(created.Document["config"]!["columns"]!.AsArray());
    }
}
