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

[Collection(nameof(UserAuthTests))]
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
            Id = _tableId,
            Name = "Contacts",
            Fields =
            [
                new() { Id = Ids.NewShortId(12), Name = "Subject", DataType = "text" },
                new() { Id = Ids.NewShortId(12), Name = "Internal", DataType = "text", IsHidden = true }
            ]
        });
        db.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    private sealed record Response(int Status, JsonNode? Body, string Tag, string Allow, string? Actor);
    private sealed record BodyFeature(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;

    private async Task<Response> SendAsync(string method, string path, string? id = null, JsonNode? body = null, string? tag = null, string? token = null, string? cookie = null,
        string? release = null, string? query = null, string? revision = null)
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
        if (release != null) ctx.Request.RouteValues["releaseId"] = release;
        if (query != null) ctx.Request.QueryString = new QueryString(query);
        if (revision != null) ctx.Request.Headers["X-Form-Revision"] = revision;
        if (path.EndsWith("/submissions", StringComparison.Ordinal))
        {
            ctx.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString();
            ctx.Request.Headers["X-Form-Session"] = Guid.NewGuid().ToString();
        }
        if (method == "GET" && path.EndsWith("/form", StringComparison.Ordinal))
            ctx.Request.QueryString = new QueryString("?q=Example");
        if (token != null) ctx.Request.Headers.Authorization = "Bearer " + token;
        if (cookie != null) ctx.Request.Headers.Cookie = $"{AdminAuth.AuthCookie}={cookie}";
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
        var response = output.Length == 0 ? null : path.StartsWith("/f/", StringComparison.Ordinal)
            ? JsonValue.Create(Encoding.UTF8.GetString(output.ToArray())) : JsonNode.Parse(output.ToArray());
        return new Response(ctx.Response.StatusCode, response, ctx.Response.Headers.ETag.ToString(),
            ctx.Response.Headers.Allow.ToString(), ctx.Items[AdminAuth.ResolvedKey] as string);
    }

    private const string Admin = "/api/_admin/forms/{fpid}";
    private const string Schema = "/api/forms/{fpid}/schema";

    private async Task<Response> CreateAsync() =>
        await SendAsync("POST", "/api/_admin/forms/drafts", body: new JsonObject { ["tableId"] = _tableId, ["title"] = "Contact us" });

    private static async Task<string> SessionAsync(AppDbContext db)
    {
        UserTokens.Initialize(null);
        var settings = new AppSettings { PublicAuthEnabled = true };
        db.AppSettings.Add(settings);
        UserTokens.Configure(settings);
        var user = new UserAccount { Id = Ids.NewShortId(12), Username = "jane", Role = AccountRoles.User, Scope = "north" };
        db.UserAccounts.Add(user);
        return (await UserTokens.IssueAsync(db, user, DateTime.UtcNow)).AuthToken;
    }

    private const string Submit = "/api/forms/{fpid}/form";
    private const string List = "/api/forms/{fpid}/list";
    private const string Hosted = "/f/{fpid}";

    private async Task<string> PublishAsync(string kind = "form", string audience = "authenticated")
    {
        var created = await SendAsync("POST", "/api/_admin/forms/drafts", body: new JsonObject { ["tableId"] = _tableId, ["kind"] = kind });
        var id = created.Body!["id"]!.GetValue<string>();
        var draft = created.Body["document"]!;
        if (kind == "form")
        {
            draft["actions"] = new JsonArray("submit", "lookup");
            draft["config"] = LookupConfig();
        }
        draft["config"]!["audience"] = audience;
        var saved = await SendAsync("PUT", Admin + "/draft", id, draft, created.Tag);
        var published = await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag);
        Assert.True(published.Status == 200, published.Body?.ToString());
        return id;
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"audience":null}""")]
    [InlineData("""{"audience":"everyone"}""")]
    [InlineData("""{"audience":"authenticated","audience":"public"}""")]
    public async Task LegacyEditsCannotSilentlyRemoveAnAudience(string config)
    {
        await using var db = TestDb.Open(_connection);
        var token = await SessionAsync(db);
        var id = await PublishAsync();
        var result = await SendAsync("PATCH", Admin, id, new JsonObject
        {
            ["actions"] = new JsonArray("submit"),
            ["configJson"] = config
        });
        Assert.Equal(400, result.Status);
        Assert.Equal(404, (await SendAsync("GET", Schema, id)).Status);
        Assert.Equal(200, (await SendAsync("GET", Schema, id, token: token)).Status);
    }

    [Fact]
    public async Task AReplacementDraftCannotDropAnAudienceByOmission()
    {
        await using var db = TestDb.Open(_connection);
        await SessionAsync(db);
        var id = await PublishAsync();
        var draft = await SendAsync("GET", Admin + "/draft", id);
        var document = draft.Body!["document"]!;
        document["config"]!.AsObject().Remove("audience");
        var saved = await SendAsync("PUT", Admin + "/draft", id, document, draft.Tag);
        Assert.Equal(422, (await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag)).Status);
        Assert.Equal(404, (await SendAsync("GET", Schema, id)).Status);
    }

    [Fact]
    public async Task PublicProxyCannotBeChangedToAnUpdate()
    {
        await using var db = TestDb.Open(_connection);
        var table = await db.Tables.SingleAsync(_ct);
        table.IsProxy = true;
        table.ProxyUrl = "https://example.test/submit";
        table.ProxyMethod = "POST";
        await db.SaveChangesAsync(_ct);
        var created = await CreateAsync();
        var id = created.Body!["id"]!.GetValue<string>();
        Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", id, tag: created.Tag)).Status);
        var result = await SendAsync("PATCH", "/api/_admin/tables/{publicId}", _tableId, new JsonObject { ["proxyMethod"] = "PATCH" });
        Assert.Equal(400, result.Status);
        Assert.Contains("authenticated", result.Body!["errors"]!.ToString());
    }

    [Fact]
    public async Task ProtectedFormsRecheckTheSessionOnEveryRoute()
    {
        await using var db = TestDb.Open(_connection);
        var token = await SessionAsync(db);
        var id = await PublishAsync();
        var list = await PublishAsync("list");
        foreach (var path in new[] { Schema, Hosted, Submit })
            Assert.Equal(404, (await SendAsync("GET", path, id)).Status);
        Assert.Equal(404, (await SendAsync("POST", Submit, id)).Status);
        Assert.Equal(404, (await SendAsync("GET", List, list)).Status);
        Assert.Equal(404, (await SendAsync("GET", Hosted, list)).Status);
        Assert.Equal(404, (await SendAsync("GET", Schema, id, token: "invalid", cookie: token)).Status);
        Assert.Equal(200, (await SendAsync("GET", Schema, id, cookie: token)).Status);
        var user = await db.UserAccounts.SingleAsync(_ct);
        Assert.Equal(user.Id, (await SendAsync("GET", Schema, id, token: token)).Actor);
        user.IsAnonymous = true;
        await db.SaveChangesAsync(_ct);
        Assert.Equal(404, (await SendAsync("GET", Schema, id, token: token)).Status);
        user.IsAnonymous = false;
        user.IsDisabled = true;
        await db.SaveChangesAsync(_ct);
        Assert.Equal(404, (await SendAsync("GET", Schema, id, token: token)).Status);
        user.IsDisabled = false;
        user.MustChangePassword = true;
        await db.SaveChangesAsync(_ct);
        Assert.Equal(404, (await SendAsync("GET", Schema, id, token: token)).Status);
        user.MustChangePassword = false;
        var settings = await db.AppSettings.SingleAsync(_ct);
        settings.PublicAuthEnabled = false;
        await db.SaveChangesAsync(_ct);
        Assert.Equal(404, (await SendAsync("GET", Schema, id, token: token)).Status);
        settings.PublicAuthEnabled = true;
        await db.SaveChangesAsync(_ct);
        await db.UserSessions.ExecuteDeleteAsync(_ct);
        Assert.Equal(404, (await SendAsync("GET", Schema, id, token: token)).Status);
        Assert.False(await db.Records.AnyAsync(_ct));
    }

    [Fact]
    public async Task ProtectedWritesUseLiveRulesAndServerScope()
    {
        await using var db = TestDb.Open(_connection);
        var token = await SessionAsync(db);
        var table = await db.Tables.Include(t => t.Fields).SingleAsync(_ct);
        table.ScopeField = "Internal";
        table.CreateRule = "_USER_.role = 'user' AND _REQ_.Internal = _USER_.scope";
        var field = table.Fields.Single(f => f.Name == "Subject");
        field.WriteRule = "_REQ_.Subject <> 'blocked'";
        await db.SaveChangesAsync(_ct);
        var id = await PublishAsync();
        var data = new JsonObject { ["Subject"] = "blocked", ["Internal"] = "south", ["role"] = "admin" };
        Assert.Equal(403, (await SendAsync("POST", Submit, id, data, token: token)).Status);
        data["Subject"] = "Example";
        var ok = await SendAsync("POST", Submit, id, data, token: token);
        Assert.Equal(200, ok.Status);
        var user = await db.UserAccounts.SingleAsync(_ct);
        Assert.Equal(user.Id, ok.Actor);
        user.Role = AccountRoles.Admin;
        await db.SaveChangesAsync(_ct);
        Assert.Equal(403, (await SendAsync("POST", Submit, id, data, token: token)).Status);
        var row = JsonNode.Parse((await db.Records.SingleAsync(_ct)).JsonData)!;
        Assert.Equal("north", (string?)row["Internal"]);
        Assert.Null(row["role"]);
    }

    [Fact]
    public async Task ScopedLookupAndBothListRenderersFilterBeforePagingAndRedactFields()
    {
        await using var db = TestDb.Open(_connection);
        var token = await SessionAsync(db);
        var table = await db.Tables.Include(t => t.Fields).SingleAsync(_ct);
        table.ScopeField = "Internal";
        table.ReadRule = "_ROW_.Subject <> 'Refused'";
        table.Fields.Add(new() { Id = Ids.NewShortId(12), Name = "Private", DataType = "text", ReadRule = "_USER_.role = 'admin'" });
        var now = DateTime.UtcNow;
        Record Row(string subject, string scope, int age) => new()
        {
            Id = Ids.NewShortId(12),
            TableId = table.Id,
            CreatedAt = now.AddMinutes(-age),
            JsonData = new JsonObject { ["Subject"] = subject, ["Private"] = "secret", ["Internal"] = scope }.ToJsonString()
        };
        var allowed = Row("Example", "north", 2);
        db.Records.AddRange(allowed, Row("Example", "south", 0), Row("Refused", "north", 1));
        await db.SaveChangesAsync(_ct);
        await RecordIndexes.SyncAsync(db, table);
        var id = await PublishAsync();
        var list = await PublishAsync("list");
        var lookup = await SendAsync("GET", Submit, id, token: token);
        Assert.Equal(allowed.Id, (string?)lookup.Body!["id"]);
        var page = await SendAsync("GET", List, list, token: token);
        Assert.Equal(1, (int?)page.Body!["total"]);
        Assert.Equal(allowed.Id, (string?)page.Body!["rows"]![0]!["id"]);
        Assert.DoesNotContain("secret", page.Body.ToString());
        var html = (await SendAsync("GET", Hosted, list, token: token)).Body!.ToString();
        Assert.Contains("Example", html);
        Assert.DoesNotContain("secret", html);
        Assert.DoesNotContain("Refused", html);
    }

    [Fact]
    public async Task PublicFormNeverBorrowsCookieAuthorityOrAuditIdentity()
    {
        await using var db = TestDb.Open(_connection);
        var token = await SessionAsync(db);
        var table = await db.Tables.SingleAsync(_ct);
        table.CreateRule = "_USER_.id IS NOT NULL";
        await db.SaveChangesAsync(_ct);
        var id = await PublishAsync(audience: "public");
        var refused = await SendAsync("POST", Submit, id, new JsonObject { ["Subject"] = "Example" }, cookie: token);
        Assert.Equal(403, refused.Status);
        Assert.Equal("", refused.Actor);
        Assert.False(await db.Records.AnyAsync(_ct));
    }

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
            ["tableId"] = _tableId,
            ["actions"] = new JsonArray("update"),
            ["title"] = "Edit",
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
        ["matchFields"] = new JsonArray("Subject"),
        ["resultFields"] = new JsonArray("Subject")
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
        var token = verb is "PATCH" or "PUT" ? await SessionAsync(db) : null;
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
            if (token is not null) draft["config"]!["audience"] = "authenticated";
        }
        var saved = await SendAsync("PUT", Admin + "/draft", id, draft, created.Tag);
        Assert.Equal(200, saved.Status);
        var result = await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag);
        Assert.Equal(valid ? 200 : 422, result.Status);
        Assert.Equal(valid ? 200 : 404, (await SendAsync("GET", Schema, id, token: token)).Status);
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
    public async Task RestoreCreatesOnlyADraftAndRepublishingAppendsHistory()
    {
        const string history = Admin + "/releases";
        const string detail = history + "/{releaseId}";
        const string restore = detail + "/restore";
        var created = await CreateAsync();
        var id = created.Body!["id"]!.GetValue<string>();
        var first = await SendAsync("POST", Admin + "/publish", id, tag: created.Tag);
        var revision = (string)first.Body!["publishedRevision"]!;
        var list = await SendAsync("GET", history, id);
        var original = Assert.Single(list.Body!["rows"]!.AsArray());
        var release = (string)original!["id"]!;
        Assert.Equal(1, (int?)original["version"]);
        Assert.Equal(revision, (string?)original["publishedRevision"]);
        Assert.Equal(0, (int?)original["submissionCount"]);
        var submission = new JsonObject
        {
            ["publishedRevision"] = revision,
            ["parent"] = new JsonObject { ["Subject"] = "Example" },
            ["children"] = new JsonObject()
        };
        Assert.Equal(200, (await SendAsync("POST", "/api/forms/{fpid}/submissions", id, submission)).Status);
        var draft = first.Body["document"]!;
        draft["title"] = "Second";
        var saved = await SendAsync("PUT", Admin + "/draft", id, draft, first.Tag);
        var second = await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag);
        var stale = await SendAsync("POST", Submit, id, new JsonObject { ["Subject"] = "old" }, revision: revision);
        Assert.Equal(409, stale.Status);
        Assert.Equal(200, (await SendAsync("POST", Submit, id, new JsonObject { ["Subject"] = "current" },
            revision: (string?)second.Body!["publishedRevision"])).Status);
        var page = await SendAsync("GET", history, id, query: "?page=2&pageSize=1");
        Assert.Equal(2, (int?)page.Body!["total"]);
        Assert.Equal(release, (string?)Assert.Single(page.Body["rows"]!.AsArray())!["id"]);
        Assert.Equal(400, (await SendAsync("POST", restore, id, release: release)).Status);
        Assert.Equal(412, (await SendAsync("POST", restore, id, tag: first.Tag, release: release)).Status);
        var edit = await SendAsync("PUT", Admin + "/draft", id, draft, second.Tag);
        Assert.Equal(409, (await SendAsync("POST", restore, id, tag: edit.Tag, release: release)).Status);
        var restored = await SendAsync("POST", restore, id, tag: edit.Tag, release: release, query: "?replaceDraft=true");
        Assert.Equal(200, restored.Status);
        Assert.Equal("Contact us", (string?)restored.Body!["document"]!["title"]);
        Assert.Equal("Second", (string?)(await SendAsync("GET", Schema, id)).Body!["form"]!["title"]);
        await using var db = TestDb.Open(_connection);
        Assert.Equal(2, await db.Records.CountAsync(_ct));
        Assert.Equal(2, await db.AuditLogs.CountAsync(_ct));
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER reject_publish BEFORE INSERT ON _audit_log
            BEGIN SELECT RAISE(ABORT, 'audit unavailable'); END;
            """, _ct);
        await Assert.ThrowsAsync<DbUpdateException>(() => SendAsync("POST", Admin + "/publish", id, tag: restored.Tag));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_publish", _ct);
        Assert.Equal(2, (int?)(await SendAsync("GET", history, id)).Body!["total"]);
        Assert.Equal("Second", (string?)(await SendAsync("GET", Schema, id)).Body!["form"]!["title"]);
        var third = await SendAsync("POST", Admin + "/publish", id, tag: restored.Tag);
        Assert.Equal(200, third.Status);
        Assert.NotEqual(revision, (string?)third.Body!["publishedRevision"]);
        Assert.Equal("Contact us", (string?)(await SendAsync("GET", Schema, id)).Body!["form"]!["title"]);
        Assert.Equal(3, (int?)(await SendAsync("GET", history, id)).Body!["total"]);
        var snapshot = await SendAsync("GET", detail, id, release: release);
        Assert.Equal("Contact us", (string?)snapshot.Body!["document"]!["title"]);
        Assert.Equal(revision, (string?)snapshot.Body["publishedRevision"]);
        Assert.Equal(1, (int?)snapshot.Body["submissionCount"]);
        Assert.Equal(404, (await SendAsync("GET", detail, Ids.NewShortId(12), release: release)).Status);
    }

    [Fact]
    public async Task LegacyFormCanOpenAsDraftWithoutChangingItsPublicUrl()
    {
        var created = await SendAsync("POST", "/api/_admin/forms", body: new JsonObject
        {
            ["tableId"] = _tableId,
            ["title"] = "Original",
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
        await migrator.MigrateAsync("20261215201224_FormSubmissions", _ct);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE _forms SET DraftJson = {new JsonObject { ["title"] = "Private draft" }.ToJsonString()} WHERE Id = {id};
            INSERT INTO _form_receipts (Id,FormId,PublishedRevision,RecordId,KeyHash,Digest,RowIdsJson,CreatedAt)
            VALUES ({Ids.NewShortId(12)},{id},{id},{Ids.NewShortId(12)},'key','digest','[]',CURRENT_TIMESTAMP)
            """, _ct);
        await db.Database.MigrateAsync(_ct);
        var form = await db.FormConfigs.SingleAsync(_ct);
        Assert.Equal(id, form.Id);
        Assert.True(form.IsPublished);
        Assert.Contains("Private draft", form.DraftJson);
        var release = Assert.Single(db.FormReleases);
        Assert.Equal(id, release.FormId);
        Assert.Equal(form.PublishedRevision, release.PublishedRevision);
        Assert.Null(release.AuthorId);
        Assert.Null(release.PublisherId);
        Assert.Null(release.PublishedAt);
        Assert.Equal("Contact", (string?)JsonNode.Parse(release.DocumentJson)!["title"]);
        Assert.Equal(layout, form.LayoutJson);
        Assert.NotEmpty(form.EditRevision);
        Assert.NotEmpty(form.PublishedRevision);
        db.FormConfigs.Remove(form);
        await db.SaveChangesAsync(_ct);
        Assert.Single(db.FormReleases);
        Assert.Equal(release.PublishedRevision, Assert.Single(db.SubmissionReceipts).PublishedRevision);
    }

    [Fact]
    public async Task FirstSaveCanIncludeAnIncompleteCustomLayout()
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
        var body = new JsonObject { ["tableId"] = _tableId, ["document"] = document };
        var created = await SendAsync("POST", "/api/_admin/forms/drafts", body: body);
        Assert.Equal(201, created.Status);
        Assert.NotEmpty(created.Body!["diagnostics"]!.AsArray());
        Assert.Equal("Custom", (string?)created.Body["document"]!["title"]);
        document["version"] = 2;
        Assert.Equal(400, (await SendAsync("POST", "/api/_admin/forms/drafts", body: body)).Status);
    }
}
