using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Baseport.Tests;

public abstract class FormTestHost : IDisposable
{
    protected const string FormsRoute = "/api/_admin/forms";
    protected const string DraftsRoute = FormsRoute + "/drafts";
    protected const string FormRoute = FormsRoute + "/{fpid}";
    protected const string ReleasesRoute = FormRoute + "/releases";
    protected const string ReleaseRoute = ReleasesRoute + "/{releaseId}";
    protected const string RestoreRoute = ReleaseRoute + "/restore";
    protected const string TableRoute = "/api/_admin/tables/{publicId}";
    protected const string FieldRoute = TableRoute + "/fields/{fpid}";
    protected const string FormListFragment = "/api/_admin/fragments/forms";

    protected const string SchemaRoute = "/api/forms/{fpid}/schema";
    protected const string SubmitRoute = "/api/forms/{fpid}/form";
    protected const string RecordRoute = SubmitRoute + "/{recordId}";
    protected const string SubmissionsRoute = "/api/forms/{fpid}/submissions";
    protected const string QuoteRoute = "/api/forms/{fpid}/quote";
    protected const string RecordQuoteRoute = RecordRoute + "/quote";
    protected const string ListRoute = "/api/forms/{fpid}/list";
    protected const string ChildRoute = "/api/forms/{fpid}/child/{childTable}";
    protected const string ReferenceRoute = "/api/forms/{fpid}/reference/{fieldName}";
    protected const string AttachmentRoute = "/api/forms/{fpid}/attachments/{attachmentId}";
    protected const string HostedRoute = "/f/{fpid}";

    protected static readonly IReadOnlyList<RouteEndpoint> Routes = ApiContractTests.Endpoints();

    private readonly IDataProtectionProvider _proofs = new EphemeralDataProtectionProvider();

    protected SqliteConnection Connection { get; } = new("Filename=:memory:");
    protected string ContactsId { get; } = Ids.NewShortId(12);
    protected CancellationToken Ct { get; } = TestContext.Current.CancellationToken;

    protected FormTestHost()
    {
        Connection.Open();
        using var db = TestDb.Open(Connection);
        db.Database.EnsureCreated();
        db.Tables.Add(new TableDefinition
        {
            Id = ContactsId,
            Name = "Contacts",
            Fields =
            [
                new() { Id = Ids.NewShortId(12), Name = "Subject", DataType = "text" },
                new() { Id = Ids.NewShortId(12), Name = "Internal", DataType = "text", IsHidden = true }
            ]
        });
        db.SaveChanges();
    }

    public virtual void Dispose()
    {
        Connection.Dispose();
        GC.SuppressFinalize(this);
    }

    protected sealed record Response(int Status, JsonNode? Body, string Tag, string Allow, string? Actor, string Location = "")
    {
        public string Id => (string)Body!["id"]!;
        public string RecordId => (string)Body!["recordId"]!;
        public string Revision => (string)Body!["publishedRevision"]!;
        public JsonNode Document => Body!["document"]!;
        public JsonArray Diagnostics => Body!["diagnostics"]!.AsArray();
        public string Changes => Body!["comparison"]!["changes"]!.ToString();
        public string? FormTitle => (string?)Body!["form"]!["title"];
    }

    private sealed record BodyFeature(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;

    private sealed class RequestStream(byte[] data, Func<Task>? beforeRead) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == 0 && beforeRead != null) await beforeRead();
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    protected async Task<Response> SendAsync(
        string method,
        string path,
        string? id = null,
        JsonNode? body = null,
        string? tag = null,
        string? token = null,
        string? cookie = null,
        string? release = null,
        string? query = null,
        string? revision = null,
        Func<Task>? beforeRead = null,
        string? field = null,
        string? record = null,
        string? retry = null,
        string? child = null,
        string? proof = null,
        string? review = null,
        HttpContent? content = null,
        string? attachment = null,
        string? bucket = null,
        string? name = null,
        string? quote = null,
        string? approval = null,
        string? run = null,
        string? app = null,
        string? screen = null,
        string? appRevision = null,
        string? user = null,
        string? context = null,
        string? eventId = null,
        string? block = null)
    {
        var route = Routes.Single(e => e.RoutePattern.RawText!.TrimEnd('/') == path &&
            e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));
        await using var db = TestDb.Open(Connection);
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(db)
            .AddSingleton(_proofs)
            .AddHttpClient()
            .BuildServiceProvider();
        var ctx = new DefaultHttpContext { RequestServices = services, RequestAborted = Ct };
        var request = ctx.Request;
        var values = request.RouteValues;
        bool HasParameter(string name) => path.Contains("{" + name + "}", StringComparison.Ordinal);

        var key = HasParameter("publicId") ? "publicId" : HasParameter("tableId") ? "tableId" : "fpid";
        request.Method = method;
        request.Path = path.Replace("{" + key + "}", id);
        if (id != null) values[key] = id;
        if (HasParameter("apid")) values["apid"] = id;
        if (HasParameter("reviewId")) values["reviewId"] = id;
        foreach (var parameter in new[] { "childTable", "attachmentId", "fieldName" })
            if (HasParameter(parameter)) values[parameter] = Ids.NewShortId(12);
        if (field != null) values[HasParameter("fieldName") ? "fieldName" : "fpid"] = field;
        if (record != null) values["recordId"] = record;
        if (child != null) values["childTable"] = child;
        if (release != null) values["releaseId"] = release;
        if (HasParameter("id")) values["id"] = id;
        if (bucket != null) values["bucket"] = bucket;
        if (name != null) values["name"] = name;
        if (attachment != null) values["attachmentId"] = attachment;
        if (approval != null) values["approvalId"] = approval;
        if (run != null) values["runId"] = run;
        if (app != null) values["appId"] = app;
        if (screen != null) values["screenId"] = screen;
        if (user != null) values["userId"] = user;
        if (block != null) values["blockId"] = block;
        if (eventId != null) request.Headers[AutomationEndpoints.EventHeader] = eventId;
        if (context != null) request.Headers[PortalSubject.Header] = context;
        if (appRevision != null) request.Headers[PortalAccess.RevisionHeader] = appRevision;

        if (query != null) request.QueryString = new QueryString(query);
        if (method == "GET" && path == SubmitRoute) request.QueryString = new QueryString("?q=Example");

        if (path is SubmissionsRoute or QuoteRoute or RecordQuoteRoute || path.EndsWith("/submissions", StringComparison.Ordinal))
        {
            request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString();
            request.Headers["X-Form-Session"] = Guid.NewGuid().ToString();
        }
        if (quote != null) request.Headers[OrderPricing.Header] = quote;
        if (retry != null) request.Headers["Idempotency-Key"] = retry;
        if (proof != null) request.Headers["X-Form-Parent"] = proof;
        if (revision != null) request.Headers["X-Form-Revision"] = revision;
        if (review != null) request.Headers["X-Form-Review"] = review;
        if (token != null) request.Headers.Authorization = "Bearer " + token;
        if (path == HostedRoute) request.Headers.Accept = "text/html";
        if (cookie != null) request.Headers.Cookie = $"{AdminAuth.AuthCookie}={cookie}";
        if (tag != null) request.Headers.IfMatch = tag;

        using var input = new RequestStream(Encoding.UTF8.GetBytes(body?.ToJsonString() ?? ""), beforeRead);
        if (body != null)
        {
            ctx.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyFeature(true));
            request.ContentType = "application/json";
            request.ContentLength = input.Length;
            request.Body = input;
        }

        if (content != null)
        {
            request.ContentType = content.Headers.ContentType!.ToString();
            request.Body = await content.ReadAsStreamAsync(Ct);
            request.ContentLength = request.Body.Length;
        }

        using var output = new MemoryStream();
        ctx.Response.Body = output;
        await route.RequestDelegate!(ctx);

        var isHtml = path == HostedRoute || path.StartsWith("/portal", StringComparison.Ordinal) || path.StartsWith("/api/_admin/fragments/", StringComparison.Ordinal);
        JsonNode? reply = output.Length == 0 ? null
            : isHtml || ctx.Response.ContentType == "application/octet-stream" ? JsonValue.Create(Encoding.UTF8.GetString(output.ToArray()))
            : JsonNode.Parse(output.ToArray());
        return new Response(ctx.Response.StatusCode, reply, ctx.Response.Headers.ETag.ToString(),
            ctx.Response.Headers.Allow.ToString(), ctx.Items[AdminAuth.ResolvedKey] as string, ctx.Response.Headers.Location.ToString());
    }

    protected static void AssertStatus(int expected, Response response) =>
        Assert.True(response.Status == expected, $"Expected status {expected}, received {response.Status}: {response.Body}");

    protected Task<Response> CreateDraftAsync() =>
        SendAsync("POST", DraftsRoute, body: new JsonObject { ["tableId"] = ContactsId, ["title"] = "Contact us" });

    protected Task<Response> GetDraftAsync(string id) => SendAsync("GET", FormRoute + "/draft", id);

    protected Task<Response> SaveDraftAsync(string id, JsonNode document, string? tag = null, bool rebind = false) =>
        SendAsync("PUT", FormRoute + "/draft", id, document, tag, query: rebind ? "?rebind=true" : null);

    protected Task<Response> PreviewAsync(string id, JsonNode document) => SendAsync("POST", FormRoute + "/preview", id, document);

    protected Task<Response> PublishAsync(string id, string tag, string? review = null) =>
        SendAsync("POST", FormRoute + "/publish", id, tag: tag, review: review);

    protected Task<Response> UnpublishAsync(string id, string tag) => SendAsync("POST", FormRoute + "/unpublish", id, tag: tag);

    protected Task<Response> GetSchemaAsync(string? id, string? token = null, string? cookie = null) =>
        SendAsync("GET", SchemaRoute, id, token: token, cookie: cookie);

    protected Task<Response> SubmitAsync(string id, JsonNode? answers = null, string? token = null, string? cookie = null, string? revision = null) =>
        SendAsync("POST", SubmitRoute, id, answers, token: token, cookie: cookie, revision: revision);

    protected static JsonObject SubmissionBody(string? revision, JsonNode? parent, JsonObject? children = null) => new()
    {
        ["publishedRevision"] = revision,
        ["parent"] = parent,
        ["children"] = children ?? []
    };

    protected static JsonObject LookupConfig() => new()
    {
        ["matchFields"] = new JsonArray("Subject"),
        ["resultFields"] = new JsonArray("Subject")
    };

    protected static FieldDefinition ReferenceField(string name, string targetId, string tableId = "") => new()
    {
        Id = Ids.NewShortId(12),
        TableId = tableId,
        Name = name,
        DataType = "reference",
        OptionsJson = $$"""{"tableId":"{{targetId}}"}"""
    };

    protected async Task<string> CreatePublishedFormAsync(string kind = "form", string audience = "authenticated", params string[] columns)
    {
        var created = await SendAsync("POST", DraftsRoute, body: new JsonObject { ["tableId"] = ContactsId, ["kind"] = kind });
        var document = created.Document;
        if (kind == "form")
        {
            document["actions"] = new JsonArray("submit", "lookup");
            document["config"] = LookupConfig();
        }
        if (columns.Length > 0) document["config"]!["columns"] = new JsonArray([.. columns]);
        document["config"]!["audience"] = audience;
        var saved = await SaveDraftAsync(created.Id, document, created.Tag);
        AssertStatus(200, await PublishAsync(created.Id, saved.Tag));
        return created.Id;
    }

    protected static async Task<string> SignInAsync(AppDbContext db)
    {
        UserTokens.Initialize(null);
        var settings = new AppSettings { PublicAuthEnabled = true };
        db.AppSettings.Add(settings);
        UserTokens.Configure(settings);
        var user = new UserAccount { Id = Ids.NewShortId(12), Username = "jane", Role = AccountRoles.User, Scope = "north" };
        db.UserAccounts.Add(user);
        return (await UserTokens.IssueAsync(db, user, DateTime.UtcNow)).AuthToken;
    }
}
