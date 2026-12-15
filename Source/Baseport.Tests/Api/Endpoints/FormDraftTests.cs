using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Baseport.Tests;

public sealed class FormDraftTests : IDisposable
{
    private static readonly IReadOnlyList<RouteEndpoint> Routes = ApiContractTests.Endpoints();
    private readonly SqliteConnection _connection = new("Filename=:memory:");
    private readonly string _tableId = Ids.NewShortId(12);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public FormDraftTests()
    {
        _connection.Open();
        using var db = TestDb.Open(_connection);
        db.Database.EnsureCreated();
        db.Tables.Add(new TableDefinition
        {
            Id = _tableId, Name = "Contacts",
            Fields =
            [
                new() { Id = Ids.NewShortId(12), Name = "Subject", DataType = "text" },
                new() { Id = Ids.NewShortId(12), Name = "Internal", DataType = "text", IsHidden = true }
            ]
        });
        db.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    private sealed record Response(int Status, JsonNode? Body, string Tag, string Allow);
    private sealed record BodyFeature(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;

    private async Task<Response> SendAsync(string method, string path, string? id = null, JsonNode? body = null, string? tag = null)
    {
        var route = Routes.Single(e => e.RoutePattern.RawText == path &&
            e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));
        await using var db = TestDb.Open(_connection);
        await using var services = new ServiceCollection().AddLogging().AddSingleton(db).AddHttpClient().BuildServiceProvider();
        var ctx = new DefaultHttpContext { RequestServices = services, RequestAborted = _ct };
        ctx.Request.Method = method;
        var key = path.Contains("{publicId}", StringComparison.Ordinal) ? "publicId" : "fpid";
        ctx.Request.Path = path.Replace("{" + key + "}", id);
        if (id != null) ctx.Request.RouteValues[key] = id;
        if (method == "GET" && path.EndsWith("/form", StringComparison.Ordinal))
            ctx.Request.QueryString = new QueryString("?q=Example");
        if (tag != null) ctx.Request.Headers.IfMatch = tag;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(body?.ToJsonString() ?? ""));
        if (body != null)
        {
            ctx.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyFeature(true));
            ctx.Request.ContentType = "application/json";
            ctx.Request.ContentLength = input.Length;
            ctx.Request.Body = input;
        }
        using var output = new MemoryStream();
        ctx.Response.Body = output;
        await route.RequestDelegate!(ctx);
        return new Response(ctx.Response.StatusCode, output.Length == 0 ? null : JsonNode.Parse(output.ToArray()),
            ctx.Response.Headers.ETag.ToString(), ctx.Response.Headers.Allow.ToString());
    }

    private const string Admin = "/api/_admin/forms/{fpid}";
    private const string Schema = "/api/forms/{fpid}/schema";

    private async Task<Response> CreateAsync() =>
        await SendAsync("POST", "/api/_admin/forms/drafts", body: new JsonObject { ["tableId"] = _tableId, ["title"] = "Contact us" });

    [Fact]
    public async Task PublishedSubmissionProtectsItsProxyUntilWithdrawn()
    {
        await using var db = TestDb.Open(_connection);
        var table = await db.Tables.SingleAsync(_ct);
        table.IsProxy = true;
        table.ProxyUrl = "https://example.test/write";
        table.ProxyMethod = "POST";
        await db.SaveChangesAsync(_ct);
        var created = await CreateAsync();
        var id = created.Body!["id"]!.GetValue<string>();
        var published = await SendAsync("POST", Admin + "/publish", id, tag: created.Tag);
        Assert.Equal(200, published.Status);

        var patch = new JsonObject { ["proxyMethod"] = "DELETE" };
        const string path = "/api/_admin/tables/{publicId}";
        var refused = await SendAsync("PATCH", path, _tableId, patch);
        Assert.Equal(400, refused.Status);
        Assert.Contains("Published form", refused.Body!["errors"]!.ToString());
        await db.Entry(table).ReloadAsync(_ct);
        Assert.Equal("POST", table.ProxyMethod);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/unpublish", id, tag: published.Tag)).Status);
        Assert.Equal(200, (await SendAsync("PATCH", path, _tableId, patch)).Status);
    }

    [Fact]
    public async Task UnknownLegacyActionCannotTurnIntoSubmit()
    {
        var result = await SendAsync("POST", "/api/_admin/forms", body: new JsonObject
        {
            ["tableId"] = _tableId, ["actions"] = new JsonArray("update"), ["title"] = "Edit",
            ["layoutJson"] = """{"rows":[{"cols":[{"items":["Subject"]}]}]}"""
        });
        Assert.Equal(400, result.Status);
        Assert.Contains("action", result.Body!["errors"]!.ToString());
    }

    [Theory]
    [InlineData("submit", "GET", "POST")]
    [InlineData("lookup", "POST", "GET")]
    public async Task DisabledFormMethodAdvertisesOnlyTheEnabledAction(string action, string denied, string allowed)
    {
        var created = await CreateAsync();
        var id = created.Body!["id"]!.GetValue<string>();
        var draft = created.Body["document"]!;
        draft["actions"] = new JsonArray(action);
        draft["config"] = LookupConfig();
        var saved = await SendAsync("PUT", Admin + "/draft", id, draft, created.Tag);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag)).Status);

        var refusal = await SendAsync(denied, "/api/forms/{fpid}/form", id);
        Assert.Equal(405, refusal.Status);
        Assert.Equal(allowed, refusal.Allow);
        await using var db = TestDb.Open(_connection);
        Assert.False(await db.Records.AnyAsync(_ct));
    }

    private static JsonObject LookupConfig() => new()
    {
        ["matchFields"] = new JsonArray("Subject"), ["resultFields"] = new JsonArray("Subject")
    };

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "GET")]
    public async Task CombinedFormNeverWidensTheRecordApi(bool enabled, string methods)
    {
        await using var db = TestDb.Open(_connection);
        var table = await db.Tables.Include(t => t.Fields).SingleAsync(_ct);
        table.ApiEnabled = enabled;
        table.ApiName = "contacts";
        table.ApiMethods = methods;
        await RecordIndexes.SyncAsync(db, table);
        await db.SaveChangesAsync(_ct);

        var created = await CreateAsync();
        var id = created.Body!["id"]!.GetValue<string>();
        var draft = created.Body["document"]!;
        draft["actions"] = new JsonArray("submit", "lookup");
        draft["config"] = LookupConfig();
        var saved = await SendAsync("PUT", Admin + "/draft", id, draft, created.Tag);
        var published = await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag);
        Assert.Equal(200, published.Status);
        const string path = "/api/forms/{fpid}/form";
        Assert.Equal(200, (await SendAsync("POST", path, id, new JsonObject { ["Subject"] = "Example" })).Status);
        Assert.Equal(200, (await SendAsync("GET", path, id)).Status);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/unpublish", id, tag: published.Tag)).Status);
        Assert.Equal(404, (await SendAsync("POST", path, id)).Status);

        await db.Entry(table).ReloadAsync(_ct);
        Assert.Equal(enabled, table.ApiEnabled);
        Assert.Equal(methods, table.ApiMethods);
        Assert.DoesNotContain(Routes, r => r.RoutePattern.RawText!.StartsWith("/api/forms/", StringComparison.Ordinal)
            && r.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Any(m => m is "PUT" or "PATCH" or "DELETE"));
    }

    [Theory]
    [InlineData("form", "submit", "GET", true, false)]
    [InlineData("form", "submit", "DELETE", true, false)]
    [InlineData("form", "submit", "POST", false, true)]
    [InlineData("form", "submit", "PUT", false, true)]
    [InlineData("form", "submit", "PATCH", false, true)]
    [InlineData("form", "lookup", "GET", true, true)]
    [InlineData("form", "lookup", "POST", false, false)]
    [InlineData("form", "submit,lookup", "PATCH", false, false)]
    [InlineData("form", "submit,lookup", "PATCH", true, true)]
    [InlineData("list", "", "GET", true, true)]
    [InlineData("list", "", "POST", false, false)]
    public async Task ProxyPublicationRequiresTheConfiguredOperations(string kind, string actions, string verb, bool canRead, bool valid)
    {
        await using var db = TestDb.Open(_connection);
        var table = await db.Tables.Include(t => t.Fields).SingleAsync(_ct);
        table.IsProxy = true;
        table.ProxyUrl = "https://example.test/write";
        table.ProxyMethod = verb;
        table.ProxyReadUrl = canRead ? "https://example.test/read" : "";
        await db.SaveChangesAsync(_ct);

        var created = await SendAsync("POST", "/api/_admin/forms/drafts", body: new JsonObject { ["tableId"] = _tableId, ["kind"] = kind });
        var id = created.Body!["id"]!.GetValue<string>();
        var draft = created.Body["document"]!;
        if (kind == FormKinds.Form)
        {
            draft["actions"] = new JsonArray(actions.Split(',').Select(a => (JsonNode)a).ToArray());
            draft["config"] = LookupConfig();
        }
        var saved = await SendAsync("PUT", Admin + "/draft", id, draft, created.Tag);
        Assert.Equal(200, saved.Status);
        var result = await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag);
        Assert.Equal(valid ? 200 : 422, result.Status);
        Assert.Equal(valid ? 200 : 404, (await SendAsync("GET", Schema, id)).Status);
    }

    [Fact]
    public async Task DraftEditsStayPrivateUntilExplicitPublication()
    {
        var created = await CreateAsync();
        Assert.Equal(201, created.Status);
        Assert.NotEmpty(created.Tag);
        var id = created.Body!["id"]!.GetValue<string>();
        var draft = created.Body["document"]!;
        Assert.Contains("Subject", draft["layout"]!.ToJsonString());
        Assert.DoesNotContain("Internal", draft["layout"]!.ToJsonString());
        Assert.Equal(404, (await SendAsync("GET", Schema, id)).Status);

        var published = await SendAsync("POST", Admin + "/publish", id, tag: created.Tag);
        Assert.Equal(200, published.Status);
        var live = await SendAsync("GET", Schema, id);
        Assert.Equal("Contact us", (string?)live.Body!["form"]!["title"]);

        draft["title"] = "Next version";
        var saved = await SendAsync("PUT", Admin + "/draft", id, draft, published.Tag);
        Assert.Equal(200, saved.Status);
        Assert.NotEqual(published.Tag, saved.Tag);
        Assert.Equal(412, (await SendAsync("PUT", Admin + "/draft", id, draft, published.Tag)).Status);
        Assert.Equal(412, (await SendAsync("POST", Admin + "/publish", id, tag: published.Tag)).Status);
        Assert.Equal(409, (await SendAsync("PATCH", Admin, id, new JsonObject { ["title"] = "Legacy" })).Status);
        Assert.True(JsonNode.DeepEquals(live.Body, (await SendAsync("GET", Schema, id)).Body));

        var withdrawn = await SendAsync("POST", Admin + "/unpublish", id, tag: saved.Tag);
        Assert.Equal(200, withdrawn.Status);
        Assert.Equal(404, (await SendAsync("GET", Schema, id)).Status);
        var reopened = await SendAsync("GET", Admin + "/draft", id);
        Assert.Equal("Next version", (string?)reopened.Body!["document"]!["title"]);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", id, tag: reopened.Tag)).Status);
        Assert.Equal("Next version", (string?)(await SendAsync("GET", Schema, id)).Body!["form"]!["title"]);
    }

    [Fact]
    public async Task IncompleteDraftSavesButCannotReplaceLiveDefinition()
    {
        var created = await CreateAsync();
        var id = created.Body!["id"]!.GetValue<string>();
        var published = await SendAsync("POST", Admin + "/publish", id, tag: created.Tag);
        var draft = created.Body["document"]!;
        draft["layout"] = new JsonObject { ["rows"] = new JsonArray() };
        Assert.Equal(400, (await SendAsync("PUT", Admin + "/draft", id, draft)).Status);
        var saved = await SendAsync("PUT", Admin + "/draft", id, draft, published.Tag);
        Assert.Equal(200, saved.Status);
        Assert.NotEmpty(saved.Body!["diagnostics"]!.AsArray());
        var failed = await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag);
        Assert.Equal(422, failed.Status);
        Assert.Equal("Contact us", (string?)(await SendAsync("GET", Schema, id)).Body!["form"]!["title"]);
    }

    [Fact]
    public async Task UnsavedPreviewUsesPublicProjectionWithoutChangingAnything()
    {
        var created = await CreateAsync();
        var id = created.Body!["id"]!.GetValue<string>();
        var draft = created.Body["document"]!;
        draft["title"] = "Unsaved preview";
        var preview = await SendAsync("POST", Admin + "/preview", id, draft);
        Assert.Equal(200, preview.Status);
        Assert.Equal("Unsaved preview", (string?)preview.Body!["form"]!["title"]);
        Assert.DoesNotContain("Internal", preview.Body["table"]!.ToJsonString());
        var unchanged = await SendAsync("GET", Admin + "/draft", id);
        Assert.Equal(created.Tag, unchanged.Tag);
        Assert.Equal("Contact us", (string?)unchanged.Body!["document"]!["title"]);
        Assert.Equal(404, (await SendAsync("GET", Schema, id)).Status);
        await using var db = TestDb.Open(_connection);
        Assert.False(await db.Records.AnyAsync(_ct));
        Assert.False(await db.PendingActionRuns.AnyAsync(_ct));
    }

    [Fact]
    public async Task DatabaseRejectsASecondEditorThatReadTheSameRevision()
    {
        await CreateAsync();
        await using var first = TestDb.Open(_connection);
        await using var second = TestDb.Open(_connection);
        var a = await first.FormConfigs.SingleAsync(_ct);
        var b = await second.FormConfigs.SingleAsync(_ct);
        a.DraftJson = "first";
        b.DraftJson = "second";
        Assert.Null(await FormDraftEndpoints.SaveRevisionAsync(first, a, new DefaultHttpContext(), false, _ct));
        var conflict = await FormDraftEndpoints.SaveRevisionAsync(second, b, new DefaultHttpContext(), false, _ct);
        Assert.Equal(412, Assert.IsAssignableFrom<IStatusCodeHttpResult>(conflict).StatusCode);
        Assert.Equal("first", await first.FormConfigs.AsNoTracking().Select(f => f.DraftJson).SingleAsync(_ct));
    }

    [Fact]
    public async Task LegacyFormCanOpenAsDraftWithoutChangingItsPublicUrl()
    {
        var created = await SendAsync("POST", "/api/_admin/forms", body: new JsonObject
        {
            ["tableId"] = _tableId, ["title"] = "Original",
            ["layoutJson"] = """{"rows":[{"t":"row","cols":[{"items":["Subject"]}]}]}"""
        });
        var id = created.Body!["id"]!.GetValue<string>();
        var opened = await SendAsync("GET", Admin + "/draft", id);
        Assert.False((bool)opened.Body!["hasDraft"]!);
        var draft = opened.Body["document"]!;
        draft["title"] = "Draft";
        var saved = await SendAsync("PUT", Admin + "/draft", id, draft, opened.Tag);
        Assert.Equal(200, saved.Status);
        Assert.Equal("Original", (string?)(await SendAsync("GET", Schema, id)).Body!["form"]!["title"]);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag)).Status);
        Assert.Equal("Draft", (string?)(await SendAsync("GET", Schema, id)).Body!["form"]!["title"]);
    }

    [Fact]
    public async Task ExistingPublishedRowsSurviveDraftMigration()
    {
        await using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync(_ct);
        await using var db = TestDb.Open(connection);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261001125830_SqlSources", _ct);
        db.Tables.Add(new TableDefinition { Name = "Existing", Id = _tableId });
        await db.SaveChangesAsync(_ct);
        var id = Ids.NewShortId(12);
        const string layout = """{"rows":[{"t":"row","cols":[{"items":["Name"]}]}]}""";
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO _forms (Id,TableId,Kind,Actions,Title,Description,LayoutJson,ConfigJson,IsReadOnly,IsPublished,CreatedAt,UpdatedAt)
            VALUES ({id},{_tableId},'form','submit','Contact','',{layout},{new JsonObject().ToJsonString()},0,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)
            """, _ct);
        await db.Database.MigrateAsync(_ct);
        var form = await db.FormConfigs.SingleAsync(_ct);
        Assert.Equal(id, form.Id);
        Assert.True(form.IsPublished);
        Assert.Null(form.DraftJson);
        Assert.Equal(layout, form.LayoutJson);
        Assert.NotEmpty(form.EditRevision);
        Assert.NotEmpty(form.PublishedRevision);
    }

    [Fact]
    public async Task FirstSaveCanIncludeAnIncompleteCustomLayout()
    {
        var document = new JsonObject
        {
            ["version"] = 1, ["title"] = "Custom", ["description"] = "",
            ["actions"] = new JsonArray("submit"), ["layout"] = new JsonObject { ["rows"] = new JsonArray() },
            ["config"] = new JsonObject()
        };
        var body = new JsonObject { ["tableId"] = _tableId, ["document"] = document };
        var created = await SendAsync("POST", "/api/_admin/forms/drafts", body: body);
        Assert.Equal(201, created.Status);
        Assert.NotEmpty(created.Body!["diagnostics"]!.AsArray());
        Assert.Equal("Custom", (string?)created.Body["document"]!["title"]);
        document["version"] = 2;
        Assert.Equal(400, (await SendAsync("POST", "/api/_admin/forms/drafts", body: body)).Status);
    }
}
