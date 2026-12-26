using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class FormAccessTests : FormTestHost
{
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"audience":null}""")]
    [InlineData("""{"audience":"everyone"}""")]
    [InlineData("""{"audience":"authenticated","audience":"public"}""")]
    public async Task PatchRejectsMissingOrInvalidAudience(string config)
    {
        await using var db = TestDb.Open(Connection);
        var token = await SignInAsync(db);
        var id = await CreatePublishedFormAsync();
        var result = await SendAsync("PATCH", FormRoute, id, new JsonObject
        {
            ["actions"] = new JsonArray("submit"),
            ["configJson"] = config
        }, tag: (await SendAsync("GET", FormRoute, id)).Tag);
        AssertStatus(400, result);
        AssertStatus(404, await GetSchemaAsync(id));
        AssertStatus(200, await GetSchemaAsync(id, token: token));
    }

    [Fact]
    public async Task PublishRejectsDraftWithoutAudience()
    {
        await using var db = TestDb.Open(Connection);
        await SignInAsync(db);
        var id = await CreatePublishedFormAsync();
        var draft = await GetDraftAsync(id);
        var document = draft.Document;
        document["config"]!.AsObject().Remove("audience");
        var saved = await SaveDraftAsync(id, document, draft.Tag);
        AssertStatus(422, await PublishAsync(id, saved.Tag));
        AssertStatus(404, await GetSchemaAsync(id));
    }

    [Fact]
    public async Task PublicProxyFormRejectsUpdateMethod()
    {
        await using var db = TestDb.Open(Connection);
        var table = await db.Tables.SingleAsync(Ct);
        table.IsProxy = true;
        table.ProxyUrl = "https://example.test/submit";
        table.ProxyMethod = "POST";
        await db.SaveChangesAsync(Ct);

        var created = await CreateDraftAsync();
        var id = created.Id;
        AssertStatus(200, await PublishAsync(id, created.Tag));

        var result = await SendAsync("PATCH", TableRoute, ContactsId, new JsonObject { ["proxyMethod"] = "PATCH" });
        AssertStatus(400, result);
        Assert.Contains("authenticated", result.Body!["errors"]!.ToString());
    }

    [Fact]
    public async Task AuthenticatedFormReturns404WithoutSession()
    {
        await using var db = TestDb.Open(Connection);
        var token = await SignInAsync(db);
        var form = await CreatePublishedFormAsync();
        var list = await CreatePublishedFormAsync("list");

        foreach (var route in new[] { SchemaRoute, HostedRoute, SubmitRoute })
            AssertStatus(404, await SendAsync("GET", route, form));
        foreach (var route in new[] { ListRoute, HostedRoute })
            AssertStatus(404, await SendAsync("GET", route, list));
        AssertStatus(404, await SubmitAsync(form));
        AssertStatus(404, await GetSchemaAsync(form, token: "invalid", cookie: token));
        Assert.Empty(db.Records);
    }

    [Fact]
    public async Task AuthenticatedFormAcceptsCookieOrBearerToken()
    {
        await using var db = TestDb.Open(Connection);
        var token = await SignInAsync(db);
        var id = await CreatePublishedFormAsync();
        var user = await db.UserAccounts.SingleAsync(Ct);

        AssertStatus(200, await GetSchemaAsync(id, cookie: token));
        Assert.Equal(user.Id, (await GetSchemaAsync(id, token: token)).Actor);
    }

    [Theory]
    [InlineData("anonymous account")]
    [InlineData("disabled account")]
    [InlineData("password change required")]
    [InlineData("public sign-in disabled")]
    [InlineData("session revoked")]
    public async Task AuthenticatedFormReturns404ForRevokedAccess(string reason)
    {
        await using var db = TestDb.Open(Connection);
        var token = await SignInAsync(db);
        var id = await CreatePublishedFormAsync();
        AssertStatus(200, await GetSchemaAsync(id, token: token));

        var user = await db.UserAccounts.SingleAsync(Ct);
        switch (reason)
        {
            case "anonymous account": user.IsAnonymous = true; break;
            case "disabled account": user.IsDisabled = true; break;
            case "password change required": user.MustChangePassword = true; break;
            case "public sign-in disabled": (await db.AppSettings.SingleAsync(Ct)).PublicAuthEnabled = false; break;
            case "session revoked": await db.UserSessions.ExecuteDeleteAsync(Ct); break;
            default: throw new ArgumentOutOfRangeException(nameof(reason), reason, null);
        }
        await db.SaveChangesAsync(Ct);

        AssertStatus(404, await GetSchemaAsync(id, token: token));
    }

    [Fact]
    public async Task SubmitAppliesCurrentRulesAndAccountScope()
    {
        await using var db = TestDb.Open(Connection);
        var token = await SignInAsync(db);
        var table = await db.Tables.Include(t => t.Fields).SingleAsync(Ct);
        table.ScopeField = "Internal";
        table.CreateRule = "_USER_.role = 'user' AND _REQ_.Internal = _USER_.scope";
        var field = table.Fields.Single(f => f.Name == "Subject");
        field.WriteRule = "_REQ_.Subject <> 'blocked'";
        await db.SaveChangesAsync(Ct);

        var id = await CreatePublishedFormAsync();
        var data = new JsonObject { ["Subject"] = "blocked", ["Internal"] = "south", ["role"] = "admin" };
        AssertStatus(403, await SubmitAsync(id, data, token: token));

        data["Subject"] = "Example";
        var ok = await SubmitAsync(id, data, token: token);
        AssertStatus(200, ok);

        var user = await db.UserAccounts.SingleAsync(Ct);
        Assert.Equal(user.Id, ok.Actor);

        user.Role = AccountRoles.Admin;
        await db.SaveChangesAsync(Ct);
        AssertStatus(403, await SubmitAsync(id, data, token: token));

        var row = JsonNode.Parse((await db.Records.SingleAsync(Ct)).JsonData)!;
        Assert.Equal("north", (string?)row["Internal"]);
        Assert.Null(row["role"]);
    }

    [Fact]
    public async Task LookupAndListApplyScopeAndReadRules()
    {
        await using var db = TestDb.Open(Connection);
        var token = await SignInAsync(db);
        var table = await db.Tables.Include(t => t.Fields).SingleAsync(Ct);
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
        await db.SaveChangesAsync(Ct);
        await RecordIndexes.SyncAsync(db, table);

        var id = await CreatePublishedFormAsync();
        var list = await CreatePublishedFormAsync("list", columns: ["Subject", "Private"]);
        var lookup = await SendAsync("GET", SubmitRoute, id, token: token);
        Assert.Equal(allowed.Id, lookup.Id);

        var page = await SendAsync("GET", ListRoute, list, token: token);
        Assert.Equal(1, (int?)page.Body!["total"]);
        Assert.Equal(allowed.Id, (string?)page.Body!["rows"]![0]!["id"]);
        Assert.DoesNotContain("secret", page.Body!.ToString());

        var html = (await SendAsync("GET", HostedRoute, list, token: token)).Body!.ToString();
        Assert.Contains("Example", html);
        Assert.DoesNotContain("secret", html);
        Assert.DoesNotContain("Refused", html);
    }

    [Fact]
    public async Task PublicFormIgnoresSessionCookie()
    {
        await using var db = TestDb.Open(Connection);
        var token = await SignInAsync(db);
        var table = await db.Tables.SingleAsync(Ct);
        table.CreateRule = "_USER_.id IS NOT NULL";
        await db.SaveChangesAsync(Ct);

        var id = await CreatePublishedFormAsync(audience: "public");
        var refused = await SubmitAsync(id, new JsonObject { ["Subject"] = "Example" }, cookie: token);
        AssertStatus(403, refused);
        Assert.Equal("", refused.Actor);
        Assert.False(await db.Records.AnyAsync(Ct));
    }

    [Fact]
    public async Task PublishedFormBlocksProxyMethodChange()
    {
        await using var db = TestDb.Open(Connection);
        var table = await db.Tables.SingleAsync(Ct);
        table.IsProxy = true;
        table.ProxyUrl = "https://example.test/write";
        table.ProxyMethod = "POST";
        await db.SaveChangesAsync(Ct);

        var created = await CreateDraftAsync();
        var id = created.Id;
        var published = await PublishAsync(id, created.Tag);
        AssertStatus(200, published);

        var patch = new JsonObject { ["proxyMethod"] = "DELETE" };
        var refused = await SendAsync("PATCH", TableRoute, ContactsId, patch);
        AssertStatus(400, refused);
        Assert.Contains("Published form", refused.Body!["errors"]!.ToString());

        await db.Entry(table).ReloadAsync(Ct);
        Assert.Equal("POST", table.ProxyMethod);
        AssertStatus(200, await UnpublishAsync(id, published.Tag));
        AssertStatus(200, await SendAsync("PATCH", TableRoute, ContactsId, patch));
    }

    [Theory]
    [InlineData("submit", "GET", "POST")]
    [InlineData("lookup", "POST", "GET")]
    public async Task DisabledActionReturns405WithAllowHeader(string action, string denied, string allowed)
    {
        var created = await CreateDraftAsync();
        var id = created.Id;
        var draft = created.Document;
        draft["actions"] = new JsonArray(action);
        draft["config"] = LookupConfig();
        var saved = await SaveDraftAsync(id, draft, created.Tag);
        AssertStatus(200, await PublishAsync(id, saved.Tag));

        var refusal = await SendAsync(denied, SubmitRoute, id);
        AssertStatus(405, refusal);
        Assert.Equal(allowed, refusal.Allow);

        await using var db = TestDb.Open(Connection);
        Assert.False(await db.Records.AnyAsync(Ct));
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "GET")]
    public async Task PublishKeepsTableApiSettings(bool enabled, string methods)
    {
        await using var db = TestDb.Open(Connection);
        var table = await db.Tables.Include(t => t.Fields).SingleAsync(Ct);
        table.ApiEnabled = enabled;
        table.ApiName = "contacts";
        table.ApiMethods = methods;
        await RecordIndexes.SyncAsync(db, table);
        await db.SaveChangesAsync(Ct);

        var created = await CreateDraftAsync();
        var id = created.Id;
        var draft = created.Document;
        draft["actions"] = new JsonArray("submit", "lookup");
        draft["config"] = LookupConfig();
        var saved = await SaveDraftAsync(id, draft, created.Tag);
        var published = await PublishAsync(id, saved.Tag);
        AssertStatus(200, published);

        var posted = await SubmitAsync(id, new JsonObject { ["Subject"] = "Example" });
        AssertStatus(200, posted);

        var record = posted.RecordId;
        AssertStatus(404, await SendAsync("GET", RecordRoute, id, record: record));
        AssertStatus(404, await SendAsync("PATCH", RecordRoute, id, record: record));
        AssertStatus(200, await SendAsync("GET", SubmitRoute, id));
        AssertStatus(200, await UnpublishAsync(id, published.Tag));
        AssertStatus(404, await SubmitAsync(id));

        await db.Entry(table).ReloadAsync(Ct);
        Assert.Equal(enabled, table.ApiEnabled);
        Assert.Equal(methods, table.ApiMethods);
        Assert.DoesNotContain(Routes, r => r.RoutePattern.RawText!.StartsWith("/api/forms/", StringComparison.Ordinal)
            && r.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Any(m => m is "PUT" or "DELETE" || m == "PATCH" && r.RoutePattern.RawText != RecordRoute));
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
    public async Task PublishValidatesProxyOperations(string kind, string actions, string verb, bool canRead, bool valid)
    {
        await using var db = TestDb.Open(Connection);
        var table = await db.Tables.Include(t => t.Fields).SingleAsync(Ct);
        table.IsProxy = true;
        table.ProxyUrl = "https://example.test/write";
        var token = verb is "PATCH" or "PUT" ? await SignInAsync(db) : null;
        table.ProxyMethod = verb;
        table.ProxyReadUrl = canRead ? "https://example.test/read" : "";
        await db.SaveChangesAsync(Ct);

        var created = await SendAsync("POST", DraftsRoute, body: new JsonObject { ["tableId"] = ContactsId, ["kind"] = kind });
        var id = created.Id;
        var draft = created.Document;
        if (kind == FormKinds.Form)
        {
            draft["actions"] = new JsonArray(actions.Split(',').Select(a => (JsonNode)a).ToArray());
            draft["config"] = LookupConfig();
            if (token is not null) draft["config"]!["audience"] = "authenticated";
        }
        var saved = await SaveDraftAsync(id, draft, created.Tag);
        AssertStatus(200, saved);

        var result = await PublishAsync(id, saved.Tag);
        AssertStatus(valid ? 200 : 422, result);
        AssertStatus(valid ? 200 : 404, await GetSchemaAsync(id, token: token));
    }

    [Fact]
    public async Task UnpublishAcceptsInvalidDraftAndClosesPublicRoutes()
    {
        var id = await CreatePublishedFormAsync(audience: "public");
        var editor = await GetDraftAsync(id);
        await using var db = TestDb.Open(Connection);
        var form = await db.FormConfigs.SingleAsync(Ct);
        form.DraftJson = "invalid";
        await db.SaveChangesAsync(Ct);

        var withdrawn = await UnpublishAsync(id, editor.Tag);
        AssertStatus(200, withdrawn);
        Assert.Equal("invalid", await db.FormConfigs.AsNoTracking().Select(f => f.DraftJson).SingleAsync(Ct));
        foreach (var route in new[] { SchemaRoute, HostedRoute, SubmitRoute, ListRoute, ChildRoute,
                     ReferenceRoute, "/api/forms/{fpid}/attachments/{attachmentId}" })
            AssertStatus(404, await SendAsync("GET", route, id));
        foreach (var route in new[] { SubmitRoute, ChildRoute, SubmissionsRoute })
            AssertStatus(404, await SendAsync("POST", route, id, new JsonObject()));
        Assert.Empty(db.Records);
    }
}
