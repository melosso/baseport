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
    private readonly Microsoft.AspNetCore.DataProtection.IDataProtectionProvider _proofs =
        new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider();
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

    private sealed class SubmissionStream(byte[] data, Func<Task>? beforeRead) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == 0 && beforeRead != null) await beforeRead();
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    private async Task<Response> SendAsync(string method, string path, string? id = null, JsonNode? body = null, string? tag = null, string? token = null, string? cookie = null,
        string? release = null, string? query = null, string? revision = null, Func<Task>? beforeRead = null, string? field = null,
        string? record = null, string? retry = null, string? child = null, string? proof = null, string? review = null)
    {
        var route = Routes.Single(e => e.RoutePattern.RawText == path &&
            e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));
        await using var db = TestDb.Open(_connection);
        await using var services = new ServiceCollection().AddLogging().AddSingleton(db).AddSingleton(_proofs).AddHttpClient().BuildServiceProvider();
        var ctx = new DefaultHttpContext { RequestServices = services, RequestAborted = _ct };
        ctx.Request.Method = method;
        var key = path.Contains("{publicId}", StringComparison.Ordinal) ? "publicId" : "fpid";
        ctx.Request.Path = path.Replace("{" + key + "}", id);
        if (id != null) ctx.Request.RouteValues[key] = id;
        if (path.Contains("{apid}", StringComparison.Ordinal)) ctx.Request.RouteValues["apid"] = id;
        foreach (var parameter in new[] { "childTable", "attachmentId", "fieldName" })
            if (path.Contains("{" + parameter + "}", StringComparison.Ordinal)) ctx.Request.RouteValues[parameter] = Ids.NewShortId(12);
        if (field != null) ctx.Request.RouteValues[path.Contains("{fieldName}", StringComparison.Ordinal) ? "fieldName" : "fpid"] = field;
        if (record != null) ctx.Request.RouteValues["recordId"] = record;
        if (retry != null) ctx.Request.Headers["Idempotency-Key"] = retry;
        if (child != null) ctx.Request.RouteValues["childTable"] = child;
        if (proof != null) ctx.Request.Headers["X-Form-Parent"] = proof;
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
        if (review != null) ctx.Request.Headers["X-Form-Review"] = review;
        using var input = new SubmissionStream(Encoding.UTF8.GetBytes(body?.ToJsonString() ?? ""), beforeRead);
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
        var response = output.Length == 0 ? null : path.StartsWith("/f/", StringComparison.Ordinal) || path == FormsFragment
            ? JsonValue.Create(Encoding.UTF8.GetString(output.ToArray())) : JsonNode.Parse(output.ToArray());
        return new Response(ctx.Response.StatusCode, response, ctx.Response.Headers.ETag.ToString(),
            ctx.Response.Headers.Allow.ToString(), ctx.Items[AdminAuth.ResolvedKey] as string);
    }

    private const string Admin = "/api/_admin/forms/{fpid}";
    private const string Schema = "/api/forms/{fpid}/schema";

    private async Task<Response> CreateAsync() =>
        await SendAsync("POST", "/api/_admin/forms/drafts", body: new JsonObject { ["tableId"] = _tableId, ["title"] = "Contact us" });

    [Fact]
    public async Task PublicationDetectsChangedRulesAfterOperatorReview()
    {
        var draft = await CreateAsync();
        var id = draft.Body!["id"]!.GetValue<string>();
        var review = draft.Body["reviewHash"]!.GetValue<string>();
        await using var db = TestDb.Open(_connection);
        (await db.Tables.SingleAsync(_ct)).CreateRule = "0";
        await db.SaveChangesAsync(_ct);
        Assert.Equal(412, (await SendAsync("POST", Admin + "/publish", id, tag: draft.Tag, review: review)).Status);
        Assert.False(await db.FormReleases.AnyAsync(_ct));
        var current = await SendAsync("GET", Admin + "/draft", id);
        var published = await SendAsync("POST", Admin + "/publish", id, tag: current.Tag, review: current.Body!["reviewHash"]!.GetValue<string>());
        Assert.Equal(1, published.Body!["latestVersion"]!.GetValue<int>());
    }

    private const string FormsFragment = "/api/_admin/fragments/forms";

    [Fact]
    public async Task ManagementDistinguishesLiveSettingsFromDraftAndWithdrawnVersions()
    {
        async Task<string> Rows() => (await SendAsync("GET", FormsFragment)).Body!.GetValue<string>();
        var draft = await CreateAsync();
        var id = draft.Body!["id"]!.GetValue<string>();
        var rows = await Rows();
        Assert.Contains("Draft", rows);
        Assert.DoesNotContain("data-embed-src", rows);
        var published = await SendAsync("POST", Admin + "/publish", id, tag: draft.Tag);
        rows = await Rows();
        Assert.Contains("Published", rows);
        Assert.Contains("v1", rows);
        Assert.Contains("data-embed-src", rows);
        var doc = draft.Body["document"]!;
        doc["title"] = "New <title>";
        doc["config"]!["audience"] = "authenticated";
        var saved = await SendAsync("PUT", Admin + "/draft", id, doc, published.Tag);
        rows = await Rows();
        Assert.Contains("Unpublished changes", rows);
        Assert.Contains("Public", rows);
        Assert.Contains("Contact us", rows);
        Assert.DoesNotContain("New <title>", rows);
        await SendAsync("POST", Admin + "/unpublish", id, tag: saved.Tag);
        rows = await Rows();
        Assert.Contains("Unpublished", rows);
        Assert.Contains("Sign-in required", rows);
        Assert.Contains("New &lt;title&gt;", rows);
        Assert.DoesNotContain("data-embed-src", rows);
    }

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
        }, tag: (await SendAsync("GET", Admin, id)).Tag);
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
        var posted = await SendAsync("POST", path, id, new JsonObject { ["Subject"] = "Example" });
        Assert.Equal(200, posted.Status);
        var record = (string)posted.Body!["recordId"]!;
        Assert.Equal(404, (await SendAsync("GET", Item, id, record: record)).Status);
        Assert.Equal(404, (await SendAsync("PATCH", Item, id, record: record)).Status);
        Assert.Equal(200, (await SendAsync("GET", path, id)).Status);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/unpublish", id, tag: published.Tag)).Status);
        Assert.Equal(404, (await SendAsync("POST", path, id)).Status);

        await db.Entry(table).ReloadAsync(_ct);
        Assert.Equal(enabled, table.ApiEnabled);
        Assert.Equal(methods, table.ApiMethods);
        Assert.DoesNotContain(Routes, r => r.RoutePattern.RawText!.StartsWith("/api/forms/", StringComparison.Ordinal)
            && r.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Any(m => m is "PUT" or "DELETE" || m == "PATCH" && r.RoutePattern.RawText != Item));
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

    [Theory]
    [InlineData("Yes", true)]
    [InlineData("No", false)]
    public async Task PreviewConditionsUseOnlySampleValues(string choice, bool visible)
    {
        var result = await SendAsync("POST", "/api/_admin/validate-expression", body: new JsonObject
        {
            ["expression"] = "data.Choice == 'Yes'",
            ["fieldNames"] = new JsonArray("Choice"),
            ["sample"] = new JsonObject { ["Choice"] = choice }
        });
        Assert.Equal(visible, (bool?)result.Body!["visible"]);
    }

    [Fact]
    public async Task CustomEntryKeepsItsSelectionAndDefaultsAcrossDraftsAndTableAdditions()
    {
        await using var db = TestDb.Open(_connection);
        db.Fields.AddRange(
            new FieldDefinition { Id = Ids.NewShortId(12), TableId = _tableId, Name = "Status", Position = 1, DefaultValue = "Pending" },
            new FieldDefinition { Id = Ids.NewShortId(12), TableId = _tableId, Name = "Details", Position = 2 });
        await db.SaveChangesAsync(_ct);
        var draft = await CreateAsync();
        var id = (string)draft.Body!["id"]!;
        var doc = draft.Body["document"]!;
        var rows = doc["layout"]!["rows"]!.AsArray();
        Assert.Equal(["Subject", "Status", "Details"], rows.Select(r => (string)r!["cols"]![0]!["items"]![0]!));
        rows.RemoveAt(1);
        rows[0]!["t"] = "group";
        rows[0]!["title"] = "Contact";
        rows[1]!["showIf"] = "data.Subject === \"Other\"";
        doc["layout"]!["fieldSettings"] = JsonNode.Parse("""{"Subject":{"defaultValue":"General"}}""");
        var preview = await SendAsync("POST", Admin + "/preview", id, doc);
        Assert.Equal(200, preview.Status);
        var saved = await SendAsync("PUT", Admin + "/draft", id, doc, draft.Tag);
        var published = await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag);
        Assert.Equal(200, published.Status);
        db.Fields.Add(new() { Id = Ids.NewShortId(12), TableId = _tableId, Name = "Later" });
        await db.SaveChangesAsync(_ct);
        doc["title"] = "Next draft";
        Assert.Equal(200, (await SendAsync("PUT", Admin + "/draft", id, doc, published.Tag)).Status);
        var live = await SendAsync("GET", Schema, id);
        Assert.True(JsonNode.DeepEquals(preview.Body!["table"], live.Body!["table"]));
        Assert.DoesNotContain("Next draft", live.Body.ToString());
        Assert.DoesNotContain("Status", live.Body.ToString());
        Assert.DoesNotContain("Later", live.Body.ToString());
        var values = new JsonObject { ["Status"] = "Forged", ["Later"] = "Unexpected", ["Details"] = "Hidden" };
        Assert.Equal(200, (await SendAsync("POST", Submit, id, values)).Status);
        var record = JsonNode.Parse((await db.Records.SingleAsync(_ct)).JsonData)!;
        Assert.Equal("General", (string?)record["Subject"]);
        Assert.Equal("Pending", (string?)record["Status"]);
        Assert.Null(record["Details"]);
        Assert.Null(record["Later"]);
    }

    [Fact]
    public async Task StepsKeepTheirIdentityAndCannotBypassFinalValidation()
    {
        await using var db = TestDb.Open(_connection);
        db.Fields.Add(new() { Id = Ids.NewShortId(12), TableId = _tableId, Name = "Reason", Position = 1 });
        await db.SaveChangesAsync(_ct);
        var draft = await CreateAsync();
        var id = (string)draft.Body!["id"]!;
        var doc = draft.Body["document"]!;
        var rows = doc["layout"]!["rows"]!;
        rows[0]!["step"] = new JsonObject { ["title"] = "Request" };
        rows[1]!["step"] = new JsonObject { ["title"] = "More information" };
        rows[1]!["showIf"] = "data.Subject === 'Other'";
        doc["layout"]!["fieldSettings"] = JsonNode.Parse("""{"Reason":{"required":true}}""");
        var saved = await SendAsync("PUT", Admin + "/draft", id, doc, draft.Tag);
        doc = saved.Body!["document"]!;
        var step = doc["layout"]!["rows"]![1]!["step"]!;
        var stepId = (string?)step["id"];
        Assert.Equal(12, stepId?.Length);
        step["title"] = "Details";
        var renamed = await SendAsync("PUT", Admin + "/draft", id, doc, saved.Tag);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", id, tag: renamed.Tag)).Status);
        var live = await SendAsync("GET", Schema, id);
        var layout = JsonNode.Parse((string)live.Body!["form"]!["layoutJson"]!)!;
        Assert.True(JsonNode.DeepEquals(step, layout["rows"]![1]!["step"]));
        Assert.Equal(400, (await SendAsync("POST", Submit, id, new JsonObject { ["Subject"] = "Other" })).Status);
        Assert.Empty(db.Records);
        Assert.Equal(200, (await SendAsync("POST", Submit, id, new JsonObject { ["Subject"] = "Order", ["Reason"] = "Ignored" })).Status);
        Assert.DoesNotContain("Ignored", (await db.Records.SingleAsync(_ct)).JsonData);
    }

    [Fact]
    public async Task InactiveLinesAreDiscardedAndActiveLinesRespectTheArraySchema()
    {
        await using var db = TestDb.Open(_connection);
        db.Fields.Add(new()
        {
            Id = Ids.NewShortId(12),
            TableId = _tableId,
            Name = "Items",
            Position = 1,
            DataType = "array",
            Max = 1,
            OptionsJson = """{"fields":[{"name":"Quantity","dataType":"number","isRequired":true}]}"""
        });
        await db.SaveChangesAsync(_ct);
        var draft = await CreateAsync();
        var id = (string)draft.Body!["id"]!;
        var doc = draft.Body["document"]!;
        doc["layout"]!["rows"]![1] = JsonNode.Parse("""
            {"t":"line_items","step":{"title":"Items"},"field":"Items","showIf":"data.Subject === 'Order'"}
            """);
        var saved = await SendAsync("PUT", Admin + "/draft", id, doc, draft.Tag);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag)).Status);
        Task<Response> Send(string subject, string lines) => SendAsync("POST", Submit, id,
            new JsonObject { ["Subject"] = subject, ["Items"] = JsonNode.Parse(lines) });

        const string extra = """[{"Quantity":1},{"Quantity":2}]""";
        Assert.Equal(400, (await Send("Order", extra)).Status);
        Assert.Equal(400, (await Send("Order", "[{}]")).Status);
        Assert.Empty(db.Records);
        Assert.Equal(200, (await Send("Question", extra)).Status);
        Assert.Null(JsonNode.Parse((await db.Records.SingleAsync(_ct)).JsonData)!["Items"]);
    }

    [Fact]
    public async Task InvalidStepDefinitionsBlockPublication()
    {
        var draft = await CreateAsync();
        var id = (string)draft.Body!["id"]!;
        var doc = draft.Body["document"]!;
        var row = doc["layout"]!["rows"]![0]!;
        row["step"] = new JsonObject { ["title"] = "  ", ["id"] = row["id"]!.DeepClone() };
        var saved = await SendAsync("PUT", Admin + "/draft", id, doc, draft.Tag);
        var issues = saved.Body!["diagnostics"]!.ToJsonString();
        Assert.Contains("step.title", issues);
        Assert.Contains("component.id", issues);
        Assert.Equal(422, (await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag)).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StepsCannotNestOrDeclareAnIndependentCondition(bool nested)
    {
        var draft = await CreateAsync();
        var id = (string)draft.Body!["id"]!;
        var doc = draft.Body["document"]!;
        var rows = doc["layout"]!["rows"]!;
        rows[0]!["step"] = new JsonObject { ["title"] = "Request" };
        if (nested)
            rows[0] = new JsonObject { ["t"] = "container", ["rows"] = new JsonArray(rows[0]!.DeepClone()) };
        else
            rows[0]!["step"]!["showIf"] = "false";
        var preview = await SendAsync("POST", Admin + "/preview", id, doc);
        Assert.Equal(422, preview.Status);
        Assert.Contains("step.invalid", preview.Body!.ToJsonString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequiredWhenVisibleUsesActiveAnswersAndDefaultsInDependencyOrder(bool complete)
    {
        await using var db = TestDb.Open(_connection);
        db.Fields.AddRange(
            new FieldDefinition { Id = Ids.NewShortId(12), TableId = _tableId, Name = "Details", Position = 1 },
            new FieldDefinition { Id = Ids.NewShortId(12), TableId = _tableId, Name = "Kind", Position = 2 });
        await db.SaveChangesAsync(_ct);
        var draft = await CreateAsync();
        var id = (string)draft.Body!["id"]!;
        var doc = draft.Body["document"]!;
        var layout = doc["layout"]!;
        layout["rows"]![1]!["showIf"] = "data.Kind !== 'Other'";
        layout["rows"]![2]!["showIf"] = "data.Subject === 'Request'";
        layout["fieldSettings"] = JsonNode.Parse("""{"Subject":{"defaultValue":"Request"},"Details":{"required":true}}""");
        var saved = await SendAsync("PUT", Admin + "/draft", id, doc, draft.Tag);
        Assert.Empty(saved.Body!["diagnostics"]!.AsArray());
        var published = await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag);
        Assert.Equal(200, published.Status);
        var revision = (await db.FormConfigs.SingleAsync(_ct)).PublishedRevision;
        Task<Response> Send(JsonObject answers) => complete
            ? SendAsync("POST", "/api/forms/{fpid}/submissions", id, new JsonObject
            {
                ["publishedRevision"] = revision,
                ["parent"] = answers,
                ["children"] = new JsonObject()
            })
            : SendAsync("POST", Submit, id, answers);

        var missing = await Send(new JsonObject { ["Kind"] = "Quote" });
        Assert.Equal(complete ? 422 : 400, missing.Status);
        Assert.Contains("Details", missing.Body!.ToString());
        Assert.Empty(db.Records);
        Assert.Empty(db.SubmissionReceipts);
        Assert.Equal(200, (await Send(new JsonObject { ["Kind"] = "Quote", ["Details"] = "Active" })).Status);
        Assert.Equal(200, (await Send(new JsonObject { ["Subject"] = "Note", ["Kind"] = "Quote", ["Details"] = "Forged" })).Status);
        Assert.Equal(200, (await Send(new JsonObject { ["Details"] = "Forged" })).Status);
        var records = await db.Records.Select(r => r.JsonData).ToListAsync(_ct);
        Assert.Equal(3, records.Count);
        Assert.Single(records, r => r.Contains("Active"));
        Assert.DoesNotContain(records, r => r.Contains("Forged"));
        Assert.False((await db.Fields.SingleAsync(f => f.Name == "Details", _ct)).IsRequired);
    }

    [Fact]
    public async Task EditsPreserveHiddenAnswersButRequireFreshInputOnReactivation()
    {
        await using var db = TestDb.Open(_connection);
        var owner = await SessionAsync(db);
        db.Fields.Add(new() { Id = Ids.NewShortId(12), TableId = _tableId, Name = "Details", Position = 1 });
        await db.SaveChangesAsync(_ct);
        var draft = await CreateAsync();
        var id = (string)draft.Body!["id"]!;
        var doc = draft.Body["document"]!;
        doc["actions"] = new JsonArray("submit", "view", "update");
        doc["config"] = new JsonObject { ["ownerField"] = "Internal", ["audience"] = "authenticated" };
        doc["layout"]!["rows"]![1]!["showIf"] = "data.Subject === 'Other'";
        doc["layout"]!["fieldSettings"] = JsonNode.Parse("""{"Details":{"required":true}}""");
        var saved = await SendAsync("PUT", Admin + "/draft", id, doc, draft.Tag);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag)).Status);
        var posted = await SendAsync("POST", Submit, id, new JsonObject { ["Subject"] = "Other", ["Details"] = "Old" }, token: owner);
        var record = (string)posted.Body!["recordId"]!;
        Task<Response> View() => SendAsync("GET", Item, id, token: owner, record: record);
        Task<Response> Edit(Response view, JsonObject patch) => SendAsync("PATCH", Item, id, new JsonObject
        {
            ["publishedRevision"] = (string?)view.Body!["publishedRevision"],
            ["parent"] = patch,
            ["children"] = new JsonObject()
        }, view.Tag, owner, record: record, retry: Guid.NewGuid().ToString());

        Assert.Equal(200, (await Edit(await View(), new JsonObject { ["Subject"] = "General" })).Status);
        var inactive = await View();
        Assert.Null(inactive.Body!["parent"]!["Details"]);
        Assert.Contains("Old", (await db.Records.SingleAsync(_ct)).JsonData);
        Assert.Equal(403, (await Edit(inactive, new JsonObject { ["Details"] = "Forged" })).Status);
        Assert.Equal(422, (await Edit(inactive, new JsonObject { ["Subject"] = "Other" })).Status);
        Assert.Equal(200, (await Edit(inactive, new JsonObject { ["Subject"] = "Other", ["Details"] = "New" })).Status);
        Assert.Equal("New", (string?)(await View()).Body!["parent"]!["Details"]);
    }

    [Fact]
    public async Task ReviewTargetsTheRowThatNeedsAFieldCorrection()
    {
        var draft = await CreateAsync();
        var id = (string)draft.Body!["id"]!;
        var doc = draft.Body["document"]!;
        var row = doc["layout"]!["rows"]![0]!;
        doc["layout"]!["fieldSettings"] = JsonNode.Parse("""{"Subject":{"required":true,"readOnly":true}}""");
        var saved = await SendAsync("PUT", Admin + "/draft", id, doc, draft.Tag);
        var issue = saved.Body!["diagnostics"]![0]!;
        Assert.Equal("layout.fieldSettings.Subject", (string?)issue["path"]);
        Assert.Equal((string?)row["id"], (string?)issue["componentId"]);
    }

    [Fact]
    public async Task FieldSettingsApplyToPreviewAndSubmissionWithoutChangingTheTable()
    {
        await using var db = TestDb.Open(_connection);
        db.Fields.Add(new FieldDefinition { TableId = _tableId, Id = Ids.NewShortId(12), Name = "Status", DefaultValue = "Pending" });
        await db.SaveChangesAsync(_ct);
        var draft = await CreateAsync();
        var id = draft.Body!["id"]!.GetValue<string>();
        var document = draft.Body["document"]!;
        document["layout"]!["fieldSettings"] = JsonNode.Parse("""
            {"Subject":{"label":"Topic","helpText":"What happened?","required":true},
             "Status":{"readOnly":true,"defaultValue":"New"}}
            """);
        var preview = await SendAsync("POST", Admin + "/preview", id, document);
        Assert.Equal(200, preview.Status);
        var saved = await SendAsync("PUT", Admin + "/draft", id, document, draft.Tag);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag)).Status);
        var live = await SendAsync("GET", Schema, id);
        Assert.True(JsonNode.DeepEquals(preview.Body!["table"], live.Body!["table"]));
        var fields = live.Body["table"]!["fields"]!.AsArray();
        var subject = fields.Single(f => (string?)f!["name"] == "Subject")!;
        Assert.Equal("Topic", (string?)subject["label"]);
        Assert.Equal("What happened?", (string?)subject["helpText"]);
        Assert.True((bool)subject["isRequired"]!);
        Assert.True((bool)fields.Single(f => (string?)f!["name"] == "Status")!["isReadOnly"]!);
        Assert.Equal(400, (await SendAsync("POST", Submit, id, new JsonObject())).Status);
        var data = new JsonObject { ["Subject"] = "Example", ["Status"] = "Forged" };
        Assert.Equal(200, (await SendAsync("POST", Submit, id, data)).Status);
        Assert.Equal("New", (string?)JsonNode.Parse((await db.Records.SingleAsync(_ct)).JsonData)!["Status"]);
        var original = await db.Fields.AsNoTracking().SingleAsync(f => f.Name == "Status", _ct);
        Assert.Equal("Pending", original.DefaultValue);
        Assert.False(original.IsReadOnly);
    }

    [Theory]
    [InlineData("""{"Internal":{"label":"Hidden"}}""")]
    [InlineData("""{"Subject":{"required":"yes"}}""")]
    [InlineData("""{"Subject":{"required":true,"readOnly":true}}""")]
    [InlineData("""{"Subject":{"isHidden":false}}""")]
    public async Task InvalidFieldSettingsCannotBePublished(string json)
    {
        var draft = await CreateAsync();
        var id = draft.Body!["id"]!.GetValue<string>();
        var document = draft.Body["document"]!;
        document["layout"]!["fieldSettings"] = JsonNode.Parse(json);
        var saved = await SendAsync("PUT", Admin + "/draft", id, document, draft.Tag);
        Assert.Equal(200, saved.Status);
        Assert.Equal(422, (await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag)).Status);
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
    public async Task FailedCommitPreservesTheDraftEditorTagAndLiveRelease()
    {
        var created = await CreateAsync();
        var id = (string)created.Body!["id"]!;
        var first = await SendAsync("POST", Admin + "/publish", id, tag: created.Tag);
        var live = (await SendAsync("GET", Schema, id)).Body;
        var draft = first.Body!["document"]!;
        draft["title"] = "Next edition";
        var saved = await SendAsync("PUT", Admin + "/draft", id, draft, first.Tag);

        // A deferred constraint fails after the release, form and audit writes all succeeded.
        await using var db = TestDb.Open(_connection);
        await db.Database.ExecuteSqlRawAsync("""
            PRAGMA foreign_keys=ON;
            CREATE TABLE commit_check (FormId TEXT REFERENCES _forms(Id) DEFERRABLE INITIALLY DEFERRED);
            CREATE TRIGGER reject_commit AFTER INSERT ON _form_releases
            BEGIN INSERT INTO commit_check VALUES ('missing'); END;
            """, _ct);
        var rejected = await Assert.ThrowsAsync<SqliteException>(() => SendAsync("POST", Admin + "/publish", id, tag: saved.Tag));
        Assert.Equal(787, rejected.SqliteExtendedErrorCode);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_commit", _ct);

        Assert.Single(db.FormReleases);
        Assert.Single(db.AuditLogs);
        Assert.True(JsonNode.DeepEquals(live, (await SendAsync("GET", Schema, id)).Body));
        var retained = await SendAsync("GET", Admin + "/draft", id);
        Assert.Equal(saved.Tag, retained.Tag);
        Assert.Equal("Next edition", (string?)retained.Body!["document"]!["title"]);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag)).Status);
        var versions = await db.FormReleases.OrderBy(r => r.Version).Select(r => r.Version).ToArrayAsync(_ct);
        Assert.Equal([1, 2], versions);
        Assert.Equal(2, await db.AuditLogs.CountAsync(_ct));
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

    [Fact]
    public async Task LegacyWritesAndDeletionRequireTheCurrentEditorTag()
    {
        var created = await CreateAsync();
        var id = (string)created.Body!["id"]!;
        var published = await SendAsync("POST", Admin + "/publish", id, tag: created.Tag);
        var edit = new JsonObject { ["title"] = "Updated" };
        Assert.Equal(400, (await SendAsync("PATCH", Admin, id, edit)).Status);
        Assert.Equal(412, (await SendAsync("PATCH", Admin, id, edit, created.Tag)).Status);
        Assert.Equal(published.Tag, (await SendAsync("GET", Admin, id)).Tag);
        var saved = await SendAsync("PATCH", Admin, id, edit, published.Tag);
        Assert.Equal(200, saved.Status);
        Assert.Equal(200, (await SendAsync("POST", Submit, id, new JsonObject { ["Subject"] = "Example" })).Status);
        const string confirm = "?confirm=true";
        Assert.Equal(400, (await SendAsync("DELETE", Admin, id, query: confirm)).Status);
        Assert.Equal(412, (await SendAsync("DELETE", Admin, id, tag: published.Tag, query: confirm)).Status);
        Assert.Equal(400, (await SendAsync("DELETE", Admin, id, tag: saved.Tag)).Status);
        Assert.Equal(200, (await SendAsync("DELETE", Admin, id, tag: saved.Tag, query: confirm)).Status);
        Assert.Equal(404, (await SendAsync("GET", Schema, id)).Status);
        var history = await SendAsync("GET", Admin + "/releases", id);
        Assert.Equal(2, (int?)history.Body!["total"]);
        Assert.Equal(1, (int?)history.Body["rows"]![0]!["submissionCount"]);
        await using var db = TestDb.Open(_connection);
        Assert.Single(db.Records);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublicationDuringBodyReadRejectsTheOldSubmission(bool complete)
    {
        var created = await CreateAsync();
        var id = (string)created.Body!["id"]!;
        var first = await SendAsync("POST", Admin + "/publish", id, tag: created.Tag);
        var revision = (string)first.Body!["publishedRevision"]!;
        var document = first.Body["document"]!;
        document["title"] = "Next";
        var saved = await SendAsync("PUT", Admin + "/draft", id, document, first.Tag);
        var data = new JsonObject { ["Subject"] = "Example" };
        var body = complete ? new JsonObject { ["publishedRevision"] = revision, ["parent"] = data, ["children"] = new JsonObject() } : data;
        var response = await SendAsync("POST", complete ? "/api/forms/{fpid}/submissions" : Submit, id, body,
            revision: revision, beforeRead: async () =>
            {
                Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag)).Status);
            });
        Assert.Equal(409, response.Status);
        Assert.Contains("Reload", response.Body!.ToString());
        await using var db = TestDb.Open(_connection);
        Assert.Empty(db.Records);
        Assert.Empty(db.SubmissionReceipts);
        Assert.Empty(db.PendingActionRuns);
    }

    private const string TableRoute = "/api/_admin/tables/{publicId}";
    private const string FieldRoute = TableRoute + "/fields/{fpid}";

    [Fact]
    public async Task ReusedNameCannotRedirectAnExistingBindingOrARestoredDraft()
    {
        await using var db = TestDb.Open(_connection);
        var field = await db.Fields.SingleAsync(f => f.Name == "Subject", _ct);
        var created = await CreateAsync();
        var id = (string)created.Body!["id"]!;
        var binding = Assert.Single(created.Body["document"]!["contract"]!["bindings"]!.AsArray());
        Assert.Equal(field.Id, (string?)binding!["fieldId"]);
        var first = await SendAsync("POST", Admin + "/publish", id, tag: created.Tag);
        var release = (await db.FormReleases.SingleAsync(_ct)).Id;
        Assert.Equal(409, (await SendAsync("DELETE", TableRoute, _tableId)).Status);
        Assert.Equal(409, (await SendAsync("DELETE", FieldRoute, _tableId, field: field.Id)).Status);
        Assert.Equal(409, (await SendAsync("PATCH", FieldRoute, _tableId, new JsonObject { ["name"] = "NewName" }, field: field.Id)).Status);
        Assert.Equal(200, (await SendAsync("GET", Schema, id)).Status);
        db.Fields.Remove(field);
        await db.SaveChangesAsync(_ct);
        db.Fields.Add(new() { Id = Ids.NewShortId(12), TableId = _tableId, Name = "Subject" });
        await db.SaveChangesAsync(_ct);
        Assert.Equal(404, (await SendAsync("GET", Schema, id)).Status);
        Assert.Equal(404, (await SendAsync("POST", Submit, id, new JsonObject { ["Subject"] = "Wrong" })).Status);
        var withdrawn = await SendAsync("POST", Admin + "/unpublish", id, tag: first.Tag);
        var restored = await SendAsync("POST", Admin + "/releases/{releaseId}/restore", id, release: release, tag: withdrawn.Tag);
        var issue = Assert.Single(restored.Body!["diagnostics"]!.AsArray());
        Assert.Equal("field.changed", (string?)issue!["code"]);
        Assert.Equal((string?)binding["componentId"], (string?)issue["componentId"]);
        Assert.Equal("layout.rows[0].cols[0].items[0]", (string?)issue["path"]);
        Assert.Contains("fields", restored.Body["comparison"]!["changes"]!.ToString());
        var document = restored.Body["document"]!;
        document.AsObject().Remove("contract");
        var saved = await SendAsync("PUT", Admin + "/draft", id, document, restored.Tag);
        var denied = await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag);
        Assert.Equal(422, denied.Status);
        Assert.Equal("field.changed", (string?)denied.Body!["diagnostics"]![0]!["code"]);
        var reviewed = await SendAsync("PUT", Admin + "/draft", id, document, saved.Tag, query: "?rebind=true");
        Assert.Empty(reviewed.Body!["diagnostics"]!.AsArray());
        Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", id, tag: reviewed.Tag)).Status);
        Assert.Empty(db.Records);
    }

    [Fact]
    public async Task UpgradePinsLegacyChildrenWithoutChangingSubmissionProtocol()
    {
        await using var db = TestDb.Open(_connection);
        var child = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Replies",
            Fields =
            [
                new() { Id = Ids.NewShortId(12), Name = "Parent", DataType = "reference", OptionsJson = $$"""{"tableId":"{{_tableId}}"}""" },
                new() { Id = Ids.NewShortId(12), Name = "Reply" }
            ]
        };
        var form = new FormConfig
        {
            Id = Ids.NewShortId(12),
            TableId = _tableId,
            Title = "Contact",
            LayoutJson = $$"""{"rows":[{"t":"row","cols":[{"items":["Subject"]}]},{"t":"child_table","table":"{{child.Id}}","refField":"Parent"}]}"""
        };
        db.Tables.Add(child);
        db.FormConfigs.Add(form);
        await db.SaveChangesAsync(_ct);
        var revision = form.PublishedRevision;
        await FormReview.UpgradeAsync(db, _ct);
        Assert.NotNull(form.ContractJson);
        Assert.False(FormPlan.Read(form.LayoutJson)!.RequiresSubmission);
        var initial = await SendAsync("GET", Schema, form.Id);
        Assert.Equal(200, initial.Status);
        Assert.Equal(409, (await SendAsync("DELETE", TableRoute, child.Id)).Status);
        foreach (var f in child.Fields)
            Assert.Equal(409, (await SendAsync("DELETE", FieldRoute, child.Id, field: f.Id)).Status);
        child.Fields.Add(new() { Id = Ids.NewShortId(12), Name = "Confidential" });
        await db.SaveChangesAsync(_ct);
        await FormReview.UpgradeAsync(db, _ct);
        var schema = await SendAsync("GET", Schema, form.Id);
        Assert.Equal(revision, (string?)schema.Body!["form"]!["publishedRevision"]);
        Assert.DoesNotContain("Confidential", schema.Body.ToString());
        Assert.True(JsonNode.DeepEquals(initial.Body, schema.Body));
        db.Tables.Remove(child);
        await db.SaveChangesAsync(_ct);
        Assert.Equal(404, (await SendAsync("GET", Hosted, form.Id)).Status);
    }

    [Fact]
    public async Task ReferenceSearchUsesTheLabelForThisSpecificInput()
    {
        await using var db = TestDb.Open(_connection);
        var target = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Options",
            Fields = [new() { Id = Ids.NewShortId(12), Name = "Name" }, new() { Id = Ids.NewShortId(12), Name = "Code" },
                new() { Id = Ids.NewShortId(12), Name = "Protected", ReadRule = "0" }]
        };
        db.Tables.Add(target);
        db.Records.Add(new Record { TableId = target.Id, Id = Ids.NewShortId(12), JsonData = """{"Name":"Sample name","Code":"Sample code"}""" });
        foreach (var name in new[] { "First", "Second" })
            db.Fields.Add(new()
            {
                Id = Ids.NewShortId(12),
                TableId = _tableId,
                Name = name,
                DataType = "reference",
                OptionsJson = $$"""{"tableId":"{{target.Id}}"}"""
            });
        await db.SaveChangesAsync(_ct);
        await RecordIndexes.SyncAsync(db, target);
        var draft = await CreateAsync();
        var id = (string)draft.Body!["id"]!;
        var doc = draft.Body["document"]!;
        var settings = doc["layout"]!["fieldSettings"] = JsonNode.Parse("""{"First":{"referenceLabel":"Name"},"Second":{"referenceLabel":"Code"}}""");
        var saved = await SendAsync("PUT", Admin + "/draft", id, doc, draft.Tag);
        var published = await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag);
        Assert.Equal(200, published.Status);
        async Task<string?> Label(string name) => (string?)(await SendAsync("GET", "/api/forms/{fpid}/reference/{fieldName}", id,
            field: name, query: "?q=Sample")).Body!["rows"]![0]!["label"];
        Assert.Equal("Sample name", await Label("First"));
        Assert.Equal("Sample code", await Label("Second"));
        settings!["First"]!["referenceLabel"] = "Protected";
        var invalid = await SendAsync("PUT", Admin + "/draft", id, doc, published.Tag);
        Assert.Equal(422, (await SendAsync("POST", Admin + "/publish", id, tag: invalid.Tag)).Status);
        Assert.Equal("Sample name", await Label("First"));
    }

    [Fact]
    public async Task ListFiltersLookupAndReferenceTargetsAreProtected()
    {
        await using var db = TestDb.Open(_connection);
        var target = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Products",
            Fields = [new() { Id = Ids.NewShortId(12), Name = "Name" }]
        };
        db.Tables.Add(target);
        var other = new FieldDefinition { Id = Ids.NewShortId(12), TableId = _tableId, Name = "Other" };
        db.Fields.Add(other);
        db.Fields.Add(new()
        {
            Id = Ids.NewShortId(12),
            TableId = _tableId,
            Name = "Product",
            DataType = "reference",
            OptionsJson = $$"""{"tableId":"{{target.Id}}"}"""
        });
        await db.SaveChangesAsync(_ct);
        var form = await PublishAsync(audience: "public");
        Assert.Equal(409, (await SendAsync("DELETE", TableRoute, target.Id)).Status);
        Assert.Equal(409, (await SendAsync("DELETE", FieldRoute, target.Id, field: target.Fields[0].Id)).Status);
        var draft = await SendAsync("GET", Admin + "/draft", form);
        var document = draft.Body!["document"]!;
        document["actions"] = new JsonArray("lookup");
        document["layout"] = new JsonArray();
        var saved = await SendAsync("PUT", Admin + "/draft", form, document, draft.Tag);
        Assert.Contains("actions", saved.Body!["comparison"]!["changes"]!.ToString());
        Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", form, tag: saved.Tag)).Status);
        var subject = await db.Fields.SingleAsync(f => f.Name == "Subject", _ct);
        Assert.Equal(409, (await SendAsync("DELETE", FieldRoute, _tableId, field: subject.Id)).Status);

        var list = await SendAsync("POST", "/api/_admin/forms", body: new JsonObject
        {
            ["tableId"] = _tableId,
            ["kind"] = "list",
            ["title"] = "List",
            ["configJson"] = """{"columns":["Subject"],"filters":[{"field":"Other","op":"eq","value":"1"}]}"""
        });
        Assert.Equal(200, list.Status);
        Assert.Equal(409, (await SendAsync("DELETE", FieldRoute, _tableId, field: other.Id)).Status);
        db.Fields.Remove(other);
        await db.SaveChangesAsync(_ct);
        Assert.Equal(404, (await SendAsync("GET", List, (string?)list.Body!["id"])).Status);
    }

    [Fact]
    public async Task PublicationPinsActionVersionsWithoutCopyingCredentials()
    {
        await using var db = TestDb.Open(_connection);
        var action = new ActionDef
        {
            Id = Ids.NewShortId(12),
            Name = "Send",
            TableId = _tableId,
            StepsJson = """[{"type":"httpRequest","url":"https://example.test","headers":{"Authorization":"private"}}]"""
        };
        db.Actions.Add(action);
        await db.SaveChangesAsync(_ct);
        var created = await CreateAsync();
        var id = (string)created.Body!["id"]!;
        Assert.DoesNotContain("private", created.Body.ToString());
        Assert.Contains(ActionRunner.Hash(action.StepsJson), created.Body.ToString());
        var first = await SendAsync("POST", Admin + "/publish", id, tag: created.Tag);
        Assert.Equal(200, first.Status);
        Assert.Equal(200, (await SendAsync("POST", Submit, id, new JsonObject { ["Subject"] = "Example" })).Status);
        Assert.Equal(ActionRunner.Hash(action.StepsJson), Assert.Single(db.PendingActionRuns).StepsHash);
        Assert.DoesNotContain("private", Assert.Single(db.FormReleases).ContractJson);
        Assert.Equal(409, (await SendAsync("DELETE", "/api/_admin/actions/{apid}", action.Id)).Status);
        action.StepsJson = "[]";
        await db.SaveChangesAsync(_ct);
        Assert.Equal(404, (await SendAsync("GET", Schema, id)).Status);
        var draft = await SendAsync("GET", Admin + "/draft", id);
        Assert.Contains("workflow.changed", draft.Body!["diagnostics"]!.ToString());
        Assert.Contains("actions", draft.Body["comparison"]!["changes"]!.ToString());
        Assert.Equal(422, (await SendAsync("POST", Admin + "/publish", id, tag: first.Tag)).Status);
    }

    [Fact]
    public async Task BoundedDocumentRejectsExcessiveDepthAndOverlongCollections()
    {
        var created = await CreateAsync();
        var id = (string)created.Body!["id"]!;
        var document = created.Body["document"]!;
        var deep = new JsonObject();
        for (var i = 0; i < 15; i++) deep = new JsonObject { ["nested"] = deep };
        document["config"] = deep;
        Assert.Equal(400, (await SendAsync("PUT", Admin + "/draft", id, document, created.Tag)).Status);
        document["config"] = new JsonObject();
        document["layout"] = new JsonArray(Enumerable.Range(0, 257).Select(_ => new JsonObject()).ToArray());
        Assert.Equal(400, (await SendAsync("POST", Admin + "/preview", id, document)).Status);
        Assert.Equal(created.Tag, (await SendAsync("GET", Admin + "/draft", id)).Tag);
    }

    [Fact]
    public async Task LegacyMatrixAndDraftUpgradeRetainSelectionsAndComponentIds()
    {
        await using var db = TestDb.Open(_connection);
        var draft = (await CreateAsync()).Body!["document"]!;
        draft.AsObject().Remove("contract");
        var form = new FormConfig
        {
            Id = Ids.NewShortId(12),
            TableId = _tableId,
            Title = "Contact",
            LayoutJson = """[["Subject","spacer"]]""",
            DraftJson = draft.ToJsonString()
        };
        db.FormConfigs.Add(form);
        await db.SaveChangesAsync(_ct);
        await FormReview.UpgradeAsync(db, _ct);
        var layout = form.LayoutJson;
        var field = await db.Fields.SingleAsync(f => f.Name == "Subject", _ct);
        Assert.Equal(field.Id, Assert.Single(FormContract.Read(form.ContractJson)!.Bindings).FieldId);
        Assert.Equal(field.Id, Assert.Single(FormDocument.Current(form).Contract!.Bindings).FieldId);
        Assert.Equal("Contact us", FormDocument.Current(form).Title);
        await FormReview.UpgradeAsync(db, _ct);
        Assert.Equal(layout, form.LayoutJson);
        Assert.Equal("Contact", (string?)(await SendAsync("GET", Schema, form.Id)).Body!["form"]!["title"]);
    }

    [Fact]
    public async Task DestinationAndAudienceChangesAreVisibleBeforePublication()
    {
        await using var db = TestDb.Open(_connection);
        await SessionAsync(db);
        var table = await db.Tables.SingleAsync(_ct);
        table.IsProxy = true;
        table.ProxyUrl = "https://example.test/first?token=private";
        table.ProxyTokenProtected = "secret";
        await db.SaveChangesAsync(_ct);
        var created = await CreateAsync();
        var id = (string)created.Body!["id"]!;
        var first = await SendAsync("POST", Admin + "/publish", id, tag: created.Tag);
        var doc = first.Body!["document"]!;
        doc["config"]!["audience"] = "authenticated";
        var saved = await SendAsync("PUT", Admin + "/draft", id, doc, first.Tag);
        Assert.Contains("permissions", saved.Body!["comparison"]!["changes"]!.ToString());
        Assert.DoesNotContain("private", saved.Body.ToString());
        Assert.DoesNotContain("secret", saved.Body.ToString());
        table.ProxyUrl = "https://example.test/second";
        await db.SaveChangesAsync(_ct);
        var edited = await SendAsync("GET", Admin + "/draft", id);
        Assert.Contains("destinations", edited.Body!["comparison"]!["changes"]!.ToString());
        Assert.Contains("destination.changed", edited.Body["diagnostics"]!.ToString());
        Assert.Equal(422, (await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag)).Status);
        Assert.Equal(404, (await SendAsync("GET", Schema, id)).Status);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/unpublish", id, tag: saved.Tag)).Status);
    }

    [Fact]
    public async Task BrokenDraftCannotPreventWithdrawalOnAnyVisitorRoute()
    {
        var id = await PublishAsync(audience: "public");
        var editor = await SendAsync("GET", Admin + "/draft", id);
        await using var db = TestDb.Open(_connection);
        var form = await db.FormConfigs.SingleAsync(_ct);
        form.DraftJson = "invalid";
        await db.SaveChangesAsync(_ct);
        var withdrawn = await SendAsync("POST", Admin + "/unpublish", id, tag: editor.Tag);
        Assert.Equal(200, withdrawn.Status);
        Assert.Equal("invalid", await db.FormConfigs.AsNoTracking().Select(f => f.DraftJson).SingleAsync(_ct));
        foreach (var route in new[] { Schema, Hosted, Submit, List, "/api/forms/{fpid}/child/{childTable}",
                     "/api/forms/{fpid}/reference/{fieldName}", "/api/forms/{fpid}/attachments/{attachmentId}" })
            Assert.Equal(404, (await SendAsync("GET", route, id)).Status);
        foreach (var route in new[] { Submit, "/api/forms/{fpid}/child/{childTable}", "/api/forms/{fpid}/submissions" })
            Assert.Equal(404, (await SendAsync("POST", route, id, new JsonObject())).Status);
        Assert.Empty(db.Records);
    }

    private const string Item = Submit + "/{recordId}";

    [Fact]
    public async Task ViewOnlyRequiresSignedInOwnersAndNeverEnablesUpdates()
    {
        await using var db = TestDb.Open(_connection);
        var token = await SessionAsync(db);
        var account = await db.UserAccounts.SingleAsync(_ct);
        var config = new JsonObject { ["ownerField"] = "Internal", ["audience"] = "public" };
        Task<Response> Create(bool readOnly, params string[] actions) => SendAsync("POST", "/api/_admin/forms", body: new JsonObject
        {
            ["title"] = "Read record",
            ["tableId"] = _tableId,
            ["actions"] = new JsonArray(actions.Select(a => (JsonNode)a).ToArray()),
            ["isReadOnly"] = readOnly,
            ["layoutJson"] = """[["Subject"]]""",
            ["configJson"] = config.ToJsonString()
        });
        Assert.Equal(400, (await Create(false, "view")).Status);
        config["audience"] = "authenticated";
        Assert.Equal(400, (await Create(false, "update")).Status);
        Assert.Equal(400, (await Create(true, "view", "update")).Status);
        config["ownerField"] = "Subject";
        Assert.Equal(400, (await Create(false, "view")).Status);
        config["ownerField"] = "Internal";
        var created = await Create(true, "view");
        Assert.True(created.Status == 200, created.Body?.ToString());
        var id = (string)created.Body!["id"]!;
        var record = Ids.NewShortId(12);
        db.Records.Add(new Record
        {
            Id = record,
            TableId = _tableId,
            JsonData = $$"""{"Subject":"Example","Internal":"{{account.Id}}"}"""
        });
        await db.SaveChangesAsync(_ct);
        var viewed = await SendAsync("GET", Item, id, cookie: token, record: record);
        Assert.Equal(200, viewed.Status);
        Assert.False((bool)viewed.Body!["canUpdate"]!);
        Assert.Equal(404, (await SendAsync("PATCH", Item, id, tag: viewed.Tag, token: token, record: record)).Status);
        Assert.DoesNotContain("ownerField", (await SendAsync("GET", Schema, id, token: token)).Body!.ToString());
    }

    [Fact]
    public async Task EditsRecheckReferenceVisibilityAndThePublishedRevision()
    {
        await using var db = TestDb.Open(_connection);
        var token = await SessionAsync(db);
        var table = await db.Tables.Include(t => t.Fields).SingleAsync(_ct);
        var products = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Products",
            ReadRule = "_ROW_.Name = 'Visible'",
            Fields = [new() { Id = Ids.NewShortId(12), Name = "Name" }]
        };
        var hidden = new Record { Id = Ids.NewShortId(12), TableId = products.Id, JsonData = """{"Name":"Private"}""" };
        db.AddRange(products, hidden);
        table.Fields.Add(new()
        {
            Id = Ids.NewShortId(12),
            Name = "Product",
            DataType = "reference",
            OptionsJson = $$"""{"tableId":"{{products.Id}}"}"""
        });
        await db.SaveChangesAsync(_ct);
        var created = await SendAsync("POST", "/api/_admin/forms", body: new JsonObject
        {
            ["title"] = "Order",
            ["tableId"] = table.Id,
            ["actions"] = new JsonArray("submit", "view", "update"),
            ["configJson"] = """{"audience":"authenticated","ownerField":"Internal"}""",
            ["layoutJson"] = """[["Subject","Product"]]"""
        });
        Assert.True(created.Status == 200, created.Body?.ToString());
        var id = (string)created.Body!["id"]!;
        var posted = await SendAsync("POST", Submit, id, new JsonObject { ["Subject"] = "Old" }, token: token);
        var record = (string)posted.Body!["recordId"]!;
        var view = await SendAsync("GET", Item, id, token: token, record: record);
        var edit = new JsonObject
        {
            ["publishedRevision"] = (string?)view.Body!["publishedRevision"],
            ["parent"] = new JsonObject { ["Product"] = hidden.Id },
            ["children"] = new JsonObject()
        };
        Assert.Equal(422, (await SendAsync("PATCH", Item, id, edit, view.Tag, token, record: record, retry: Guid.NewGuid().ToString())).Status);
        edit["parent"] = new JsonObject { ["Subject"] = "Changed" };
        var current = await SendAsync("GET", Admin, id);
        var conflict = await SendAsync("PATCH", Item, id, edit, view.Tag, token, record: record, retry: Guid.NewGuid().ToString(),
            beforeRead: async () => Assert.Equal(200, (await SendAsync("PATCH", Admin, id, new JsonObject { ["title"] = "New" }, current.Tag)).Status));
        Assert.Equal(409, conflict.Status);
        Assert.Equal(view.Body["parent"]?.ToString(), (await SendAsync("GET", Item, id, token: token, record: record)).Body!["parent"]?.ToString());
        Assert.Single(db.SubmissionReceipts);
    }

    [Fact]
    public async Task WithdrawingAndRestoringAnOrderFormInvalidatesOpenEditsButKeepsTheOrder()
    {
        await using var db = TestDb.Open(_connection);
        var owner = await SessionAsync(db);
        var created = await CreateAsync();
        var id = (string)created.Body!["id"]!;
        var draft = created.Body["document"]!;
        draft["actions"] = new JsonArray("submit", "view", "update");
        draft["config"] = new JsonObject { ["ownerField"] = "Internal", ["audience"] = "authenticated" };
        var saved = await SendAsync("PUT", Admin + "/draft", id, draft, created.Tag);
        var live = await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag);
        var release = Assert.Single(db.FormReleases);
        var posted = await SendAsync("POST", Submit, id, new JsonObject { ["Subject"] = "Original" }, token: owner);
        var record = (string)posted.Body!["recordId"]!;
        Task<Response> View() => SendAsync("GET", Item, id, token: owner, record: record);
        var initial = await View();
        Task<Response> Edit(Response view) => SendAsync("PATCH", Item, id, new JsonObject
        {
            ["publishedRevision"] = (string?)view.Body!["publishedRevision"],
            ["parent"] = new JsonObject { ["Subject"] = "Updated" },
            ["children"] = new JsonObject()
        }, view.Tag, owner, record: record, retry: Guid.NewGuid().ToString());

        var withdrawn = await SendAsync("POST", Admin + "/unpublish", id, tag: live.Tag);
        Assert.Equal(200, withdrawn.Status);
        Assert.Equal(404, (await View()).Status);
        Assert.Equal(404, (await Edit(initial)).Status);
        var restored = await SendAsync("POST", Admin + "/releases/{releaseId}/restore", id, tag: withdrawn.Tag, release: release.Id);
        Assert.Equal(200, restored.Status);
        Assert.Equal(404, (await View()).Status);
        Assert.Equal(200, (await SendAsync("POST", Admin + "/publish", id, tag: restored.Tag)).Status);
        Assert.Equal(409, (await Edit(initial)).Status);
        var reopened = await View();
        Assert.NotEqual(initial.Tag, reopened.Tag);
        Assert.Equal("Original", (string?)reopened.Body!["parent"]!["Subject"]);
        Assert.Equal(200, (await Edit(reopened)).Status);
        Assert.Single(db.Records);
        var history = await SendAsync("GET", Admin + "/releases", id);
        var versions = history.Body!["rows"]!.AsArray();
        Assert.Equal(2, versions.Count);
        Assert.Equal(0, (int?)versions[0]!["submissionCount"]);
        Assert.Equal(1, (int?)versions[1]!["submissionCount"]);
        Assert.Equal(release.Id, (string?)versions[1]!["id"]);
    }

    [Fact]
    public async Task OnlyTheOwnerCanEditPendingOrdersAndTheirLines()
    {
        await using var db = TestDb.Open(_connection);
        var owner = await SessionAsync(db);
        var user = await db.UserAccounts.SingleAsync(_ct);
        async Task<string> SignIn(string scope)
        {
            var account = new UserAccount { Id = Ids.NewShortId(12), Username = Ids.NewShortId(), Scope = scope, Role = user.Role };
            db.UserAccounts.Add(account);
            return (await UserTokens.IssueAsync(db, account, DateTime.UtcNow)).AuthToken;
        }
        var colleague = await SignIn("north");
        var outsider = await SignIn("south");
        var table = await db.Tables.Include(t => t.Fields).SingleAsync(_ct);
        table.ScopeField = "Internal";
        table.UpdateRule = "_USER_.role = 'user'";
        db.Actions.Add(new ActionDef { Id = Ids.NewShortId(12), TableId = table.Id, Name = "Updated", TriggerKind = ActionTriggers.OnUpdate });
        table.Fields.AddRange([
            new() { Id = Ids.NewShortId(12), Name = "Owner", IsHidden = true },
            new() { Id = Ids.NewShortId(12), Name = "Status", IsHidden = true, DefaultValue = "Pending" },
            new() { Id = Ids.NewShortId(12), Name = "Restricted", ReadRule = "0", WriteRule = "0" }
        ]);
        var lines = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Lines",
            Fields =
            [
                new() { Id = Ids.NewShortId(12), Name = "Parent", DataType = "reference", OptionsJson = $$"""{"tableId":"{{_tableId}}"}""" },
                new() { Id = Ids.NewShortId(12), Name = "Sku", IsRequired = true },
                new() { Id = Ids.NewShortId(12), Name = "Qty", DataType = "number", DefaultValue = "1" },
                new() { Id = Ids.NewShortId(12), Name = "Total", DataType = "calculated", Expression = "data.Qty * 3" }
            ]
        };
        db.Tables.Add(lines);
        await db.SaveChangesAsync(_ct);
        await RecordIndexes.SyncAsync(db, table);
        await RecordIndexes.SyncAsync(db, lines);
        var created = await CreateAsync();
        var id = (string)created.Body!["id"]!;
        var doc = created.Body["document"]!;
        doc["actions"] = new JsonArray("submit", "lookup", "view", "update");
        var config = LookupConfig();
        config["audience"] = "authenticated";
        config["ownerField"] = "Owner";
        config["statusField"] = "Status";
        config["editableStatuses"] = new JsonArray("Pending");
        doc["config"] = config;
        const string component = "orderLines01";
        doc["layout"]!["rows"]!.AsArray().Add(new JsonObject
        {
            ["t"] = "child_table",
            ["id"] = component,
            ["table"] = lines.Id,
            ["refField"] = "Parent",
            ["columns"] = new JsonArray("Sku", "Qty", "Total")
        });
        var saved = await SendAsync("PUT", Admin + "/draft", id, doc, created.Tag, query: "?rebind=true");
        Assert.True(saved.Status == 200, saved.Body?.ToString());
        var publication = await SendAsync("POST", Admin + "/publish", id, tag: saved.Tag);
        Assert.True(publication.Status == 200, publication.Body?.ToString());
        var revision = (string)publication.Body!["publishedRevision"]!;
        JsonObject Body(string parent, string operations = "[]") => new()
        {
            ["publishedRevision"] = revision,
            ["parent"] = JsonNode.Parse(parent),
            ["children"] = new JsonObject { [component] = JsonNode.Parse(operations) }
        };
        var order = await SendAsync("POST", "/api/forms/{fpid}/submissions", id,
            Body("""{"Subject":"Example","Owner":"forged","Status":"Accepted","Internal":"south"}""", """[{"Sku":"X"}]"""), token: owner);
        Assert.True(order.Status == 200, order.Body?.ToString());
        var record = (string)order.Body!["recordId"]!;
        var stored = await db.Records.SingleAsync(r => r.Id == record, _ct);
        var data = JsonNode.Parse(stored.JsonData)!;
        Assert.Equal(user.Id, (string?)data["Owner"]);
        Assert.Equal("north", (string?)data["Internal"]);
        Assert.Equal("Pending", (string?)data["Status"]);
        Task<Response> View(string? token) => SendAsync("GET", Item, id, token: token, record: record);
        Task<Response> Patch(string? token, string? tag, JsonObject body, string? key = null) =>
            SendAsync("PATCH", Item, id, body, tag, token, record: record, retry: key ?? Guid.NewGuid().ToString());
        var lookup = await SendAsync("GET", Submit, id, token: owner);
        var proof = (string)lookup.Body!["childToken"]!;
        Task<Response> Children(string token) => SendAsync("GET", "/api/forms/{fpid}/child/{childTable}", id,
            token: token, query: "?refId=" + record, child: lines.Id, proof: proof);
        Assert.Equal(200, (await Children(owner)).Status);
        Assert.Equal(404, (await Children(colleague)).Status);
        Assert.Equal(404, (await Children(outsider)).Status);
        var view = await View(owner);
        Assert.Equal(200, view.Status);
        Assert.True((bool)view.Body!["canUpdate"]!);
        Assert.DoesNotContain("Restricted", view.Body["parent"]!.ToString());
        Assert.DoesNotContain("Owner", view.Body["parent"]!.ToString());
        var line = (string)view.Body["children"]![component]![0]!["id"]!;
        var edit = Body("""{"Subject":"Edited"}""", $$$"""[{"op":"change","id":"{{{line}}}","values":{"Sku":"Y","Qty":2}},{"op":"add","values":{"Sku":"Z"}}]""");
        foreach (var other in new string?[] { null, colleague, outsider })
        {
            Assert.Equal(404, (await View(other)).Status);
            Assert.Equal(404, (await SendAsync("GET", Hosted, id, token: other, query: "?record=" + record)).Status);
            Assert.Equal(404, (await Patch(other, view.Tag, edit)).Status);
            Assert.Equal(404, (await SendAsync("GET", Submit, id, token: other)).Status);
        }
        foreach (var invalid in new string?[] { null, "*", "W/" + view.Tag, view.Tag + ", " + view.Tag })
            Assert.Equal(400, (await Patch(owner, invalid, edit)).Status);
        Assert.Equal(412, (await Patch(owner, publication.Tag, edit)).Status);
        Assert.Equal(403, (await Patch(owner, view.Tag, Body("""{"Restricted":"no"}"""))).Status);
        Assert.Equal(403, (await Patch(owner, view.Tag, Body("""{"Owner":"other"}"""))).Status);
        Assert.Equal(404, (await Patch(owner, view.Tag, Body("{}", """[{"op":"remove","id":"unknown"}]"""))).Status);
        Assert.Equal(422, (await Patch(owner, view.Tag, Body("""{"Subject":"lost"}""", """[{"op":"add","values":{}}]"""))).Status);
        Assert.Equal(view.Tag, (await View(owner)).Tag);
        Assert.Empty(db.PendingActionRuns);
        Assert.Equal(403, (await Patch(owner, view.Tag, Body("""{"Status":"Pending"}"""))).Status);
        Assert.Equal(403, (await Patch(owner, view.Tag, Body("""{"Internal":"south"}"""))).Status);
        Assert.Equal(403, (await Patch(owner, view.Tag, Body("{}", """[{"op":"add","values":{"Parent":"other","Sku":"X"}}]"""))).Status);
        Assert.Equal(403, (await Patch(owner, view.Tag, Body("{}", """[{"op":"add","values":{"Total":0,"Sku":"X"}}]"""))).Status);
        var unrelated = new Record { TableId = lines.Id, Id = Ids.NewShortId(12), JsonData = """{"Parent":"other","Sku":"Y"}""" };
        db.Records.Add(unrelated);
        await db.SaveChangesAsync(_ct);
        Assert.Equal(404, (await Patch(owner, view.Tag, Body("{}", $$"""[{"op":"remove","id":"{{unrelated.Id}}"}]"""))).Status);
        db.Records.Remove(unrelated);
        await db.SaveChangesAsync(_ct);
        var changed = await SendAsync("PATCH", Item, id, edit, view.Tag, owner, record: record, retry: Guid.NewGuid().ToString(),
            beforeRead: async () => { user.Role = AccountRoles.Consumer; await db.SaveChangesAsync(_ct); });
        Assert.Equal(404, changed.Status);
        Assert.False((bool)(await View(owner)).Body!["canUpdate"]!);
        user.Role = AccountRoles.User;
        await db.SaveChangesAsync(_ct);
        var key = Guid.NewGuid().ToString();
        var success = await Patch(owner, view.Tag, edit, key);
        Assert.True(success.Status == 200, success.Body?.ToString());
        Assert.Equal(success.Tag, (await View(owner)).Tag);
        Assert.NotEqual(view.Tag, success.Tag);
        Assert.True(JsonNode.DeepEquals(success.Body, (await Patch(owner, view.Tag, edit, key)).Body));
        Assert.Equal(409, (await Patch(owner, view.Tag, Body("{}"), key)).Status);
        Assert.Equal(2, await db.Records.CountAsync(r => r.TableId == lines.Id, _ct));
        var row = await db.Records.SingleAsync(r => r.Id == line, _ct);
        var values = JsonNode.Parse(row.JsonData)!;
        Assert.Equal("Y", (string?)values["Sku"]);
        Assert.Equal(6d, (double?)values["Total"]);
        values["Sku"] = "Intervening";
        row.JsonData = values.ToJsonString();
        await db.SaveChangesAsync(_ct);
        Assert.Equal(412, (await Patch(owner, success.Tag, edit)).Status);
        var remove = Body("{}", $$"""[{"op":"remove","id":"{{line}}"}]""");
        Assert.Equal(200, (await Patch(owner, (await View(owner)).Tag, remove)).Status);
        Assert.Single(await db.Records.Where(r => r.TableId == lines.Id).ToListAsync(_ct));
        var before = await View(owner);
        await db.Entry(stored).ReloadAsync(_ct);
        data = JsonNode.Parse(stored.JsonData)!;
        Assert.Equal("Edited", (string?)data["Subject"]);
        data["Status"] = "Accepted";
        stored.JsonData = data.ToJsonString();
        await db.SaveChangesAsync(_ct);
        Assert.Equal(412, (await Patch(owner, before.Tag, edit)).Status);
        var locked = await View(owner);
        Assert.False((bool)locked.Body!["canUpdate"]!);
        Assert.Equal(403, (await Patch(owner, locked.Tag, Body("""{"Status":"Pending"}"""))).Status);
        Assert.Equal(403, (await Patch(owner, locked.Tag, Body("""{"Subject":"no"}"""))).Status);
        Assert.Equal(user.Id, Assert.Single(db.PendingActionRuns).ActorId);
        await db.Entry(stored).ReloadAsync(_ct);
        Assert.Equal("Accepted", (string?)JsonNode.Parse(stored.JsonData)!["Status"]);
        Assert.Equal("Edited", (string?)JsonNode.Parse(stored.JsonData)!["Subject"]);
        Assert.Equal(2, await db.SubmissionReceipts.CountAsync(r => r.ResultTag != null && r.ActorId == user.Id, _ct));
    }
}
