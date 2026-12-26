using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class HttpRfcTests : IAsyncDisposable
{
    private const string Collection = "/api/v1/notes/records";
    private const string Body = """{"Title":"Draft"}""";
    private readonly SqliteConnection _connection = new("Filename=:memory:");
    private readonly WebApplication _app;
    private readonly RequestDelegate _send;

    public HttpRfcTests()
    {
        _connection.Open();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<AppDbContext>(o => AppDbContext.Configure(o, _connection));
        builder.Services.AddBaseportRateLimiter();
        builder.Services.AddHttpClient();
        builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
        _app = builder.Build();
        _app.UseRouting();
        _app.UseApiHttp();
        _app.UseBodyLimits();
        _app.UseSecurityHeaders();
        _app.UseRateLimiter();
        _app.UseAdminAuth();
        _app.MapPublicApiEndpoints();
        _app.MapTransactionEndpoints();
        _app.MapUserAuthEndpoints();
        _app.MapStorageEndpoints();
        _app.MapFormEndpoints();
        _app.MapConsoleEndpoints();
        _app.MapGet("/api/v1/old", () => Results.NoContent()).WithMetadata(new ApiRetirement(
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), new Uri("https://example.org/upgrade")));
        _app.MapGet("/api/v1/required", () => Results.StatusCode(428));
        _app.MapGet("/api/v1/headers", () => Results.StatusCode(431));
        _app.MapGet("/api/v1/fault", IResult () => throw new InvalidOperationException("private detail"));
        _app.UseEndpoints(_ => { });
        _send = ((IApplicationBuilder)_app).Build();

        using var db = TestDb.Open(_connection);
        db.Database.Migrate();
        db.Add(new AppSettings());
        db.Add(new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Notes",
            ApiEnabled = true,
            ApiName = "notes",
            Fields = [new() { Id = Ids.NewShortId(12), Name = "Title", DataType = "text", IsRequired = true }]
        });
        foreach (var key in new[] { "owner", "reader" })
            db.Add(new UserAccount
            {
                Id = Ids.NewShortId(12),
                Username = key,
                ApiEnabled = true,
                ApiTokenHash = ApiAuth.HashToken(key),
                ApiTokenExpiresAt = DateTime.UtcNow.AddDays(1),
                ApiTokenMethods = key == "reader" ? "GET" : ApiMethods.Default
            });
        db.SaveChanges();
    }

    private sealed record Detection(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;
    private sealed record Reply(int Status, IHeaderDictionary Headers, string Text)
    {
        public JsonNode Json => JsonNode.Parse(Text)!;
    }

    private async Task<Reply> Send(string method, string path, string? body = null, string? match = null,
        string? none = null, string? accept = null, string type = "application/json", string key = "owner", byte[]? bytes = null, Stream? stream = null)
    {
        using var scope = _app.Services.CreateScope();
        var ctx = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var req = ctx.Request;
        req.Method = method;
        req.Path = path;
        req.Scheme = "https";
        req.Host = new HostString("example.org");
        req.QueryString = new QueryString("?private=secret");
        req.Headers.Authorization = "Bearer " + key;
        if (match != null) req.Headers.IfMatch = match;
        if (none != null) req.Headers.IfNoneMatch = none;
        if (accept != null) req.Headers.Accept = accept;
        if (body != null || bytes != null || stream != null)
        {
            req.ContentType = type;
            req.Body = stream ?? new MemoryStream(bytes ?? Encoding.UTF8.GetBytes(body!));
            req.ContentLength = stream == null ? req.Body.Length : 1000;
            ctx.Features.Set<IHttpRequestBodyDetectionFeature>(new Detection(true));
        }
        using var output = new MemoryStream();
        ctx.Response.Body = output;
        await _send(ctx);
        return new(ctx.Response.StatusCode, ctx.Response.Headers, Encoding.UTF8.GetString(output.ToArray()));
    }

    private static void Problem(Reply response, int status)
    {
        Assert.Equal(status, response.Status);
        Assert.Equal("application/problem+json", response.Headers.ContentType.ToString());
        var json = response.Json;
        Assert.Equal(status, (int)json["status"]!);
        Assert.StartsWith("urn:baseport:problem:", (string?)json["type"]);
        Assert.False(string.IsNullOrEmpty((string?)json["title"]));
        Assert.False(string.IsNullOrEmpty((string?)json["detail"]));
        Assert.StartsWith("/api/", (string?)json["instance"]);
        Assert.NotEmpty(json["errors"]!.AsArray());
        Assert.DoesNotContain("secret", response.Text);
        Assert.DoesNotContain("private detail", response.Text);
    }

    [Fact]
    public async Task Rfc9110And9111ValidatorsFollowPrecedence()
    {
        var created = await Send("POST", Collection, Body);
        Assert.Equal(201, created.Status);
        var path = created.Headers.Location.ToString();
        Assert.Equal(Collection + "/" + (string?)created.Json["id"], path);
        var get = await Send("GET", path);
        var tag = get.Headers.ETag.ToString();
        Assert.StartsWith("\"", tag);
        Assert.Equal(created.Headers.ETag, get.Headers.ETag);
        var cached = await Send("GET", path, none: $"\"opaque,tag\", W/{tag}");
        Assert.Equal(304, cached.Status);
        Assert.Empty(cached.Text);
        Assert.Equal(get.Headers.ETag, cached.Headers.ETag);
        Assert.Equal("private, no-cache", cached.Headers.CacheControl.ToString());
        Assert.Equal(get.Headers.Vary, cached.Headers.Vary);
        Problem(await Send("GET", path, match: "\"wrong\"", none: "*"), 412);
        Problem(await Send("PATCH", path, Body, match: "W/" + tag), 412);
        Problem(await Send("PUT", path, Body, none: "*"), 412);
        Problem(await Send("DELETE", path, none: "W/" + tag), 412);
        var patch = await Send("PATCH", path, """{"Title":"Final"}""", match: $"\"a,b\", {tag}");
        Assert.Equal(200, patch.Status);
        Assert.NotEqual(tag, patch.Headers.ETag.ToString());
        Problem(await Send("DELETE", path, match: tag), 412);
        Assert.Equal("Final", (string?)(await Send("GET", path)).Json["data"]!["Title"]);
        var put = await Send("PUT", path, Body, match: "*");
        Assert.Equal(200, put.Status);
        Assert.False(put.Headers.ContainsKey("ETag"));
        Assert.Equal(put.Json["data"]!.ToJsonString(), (await Send("PUT", path, Body)).Json["data"]!.ToJsonString());
        Assert.Equal(200, (await Send("DELETE", path, match: "*")).Status);
        Problem(await Send("DELETE", path), 404);
        Problem(await Send("GET", path), 404);
    }

    [Fact]
    public async Task Rfc5789PatchDiscoveryRespectsTheKey()
    {
        var path = Collection + "/item";
        var options = await Send("OPTIONS", path);
        Assert.Equal(204, options.Status);
        Assert.Empty(options.Text);
        Assert.Contains("PATCH", options.Headers.Allow.ToString());
        Assert.DoesNotContain("POST", options.Headers.Allow.ToString());
        Assert.Contains("application/json", options.Headers["Accept-Patch"].ToString());
        var denied = await Send("PATCH", path, Body, key: "reader");
        Problem(denied, 405);
        Assert.Equal("GET, OPTIONS", denied.Headers.Allow.ToString());
        Assert.False(denied.Headers.ContainsKey("Accept-Patch"));
        Assert.Equal(denied.Headers.Allow, (await Send("OPTIONS", path, key: "reader")).Headers.Allow);
    }

    [Fact]
    public async Task Rfc9457ProblemsAreReturnedByRoutingBindingAndHandlers()
    {
        var unauthorized = await Send("GET", Collection, key: "invalid");
        Problem(unauthorized, 401);
        Assert.Equal("Bearer", unauthorized.Headers.WWWAuthenticate.ToString());
        Assert.Equal("no-store", unauthorized.Headers.CacheControl.ToString());
        Problem(await Send("GET", "/api/auth/v1/status"), 404);
        Problem(await Send("GET", "/api/v1/missing"), 404);
        Problem(await Send("GET", "/api/v1/fault"), 500);
        Problem(await Send("POST", "/api/transaction/v1/execute", "{"), 400);
        Problem(await Send("POST", "/api/transaction/v1/execute", Body, type: "text/plain"), 415);
        var validation = await Send("POST", Collection, "{}");
        Problem(validation, 422);
        Assert.Equal("Title", (string?)validation.Json["invalid"]![0]);
        Assert.Equal("/Title", (string?)validation.Json["pointers"]![0]);
        var method = await Send("PUT", Collection, Body);
        Problem(method, 405);
        Assert.Contains("POST", method.Headers.Allow.ToString());
    }

    [Theory]
    [InlineData("GET", "/api/forms/AAAAAAAAAAAA/schema", 404)]
    [InlineData("POST", "/api/forms/AAAAAAAAAAAA/form", 404)]
    [InlineData("DELETE", "/api/forms/AAAAAAAAAAAA/form", 405)]
    public async Task FormRefusalHasProblemBody(string method, string path, int status) =>
        Problem(await Send(method, path), status);

    [Fact]
    public async Task Rfc9110NegotiationAppliesSpecificExclusions()
    {
        Problem(await Send("GET", Collection, accept: "application/json;q=0, */*;q=1"), 406);
        Problem(await Send("GET", Collection, accept: "text/event-stream"), 406);
        Problem(await Send("GET", Collection, accept: "application/problem+json"), 406);
        Problem(await Send("GET", "/api/v1/notes/subscribe", accept: "application/json"), 406);
        Assert.Equal(200, (await Send("GET", Collection, accept: "application/*;q=0.5")).Status);
    }

    [Fact]
    public async Task Rfc8259InvalidInputDoesNotWrite()
    {
        foreach (var data in new[] { "[]", "null", """{"Title":"a",}""", """{"Title":/*comment*/"a"}""", """{"Title":"a","Title":"b"}""" })
            Problem(await Send("POST", Collection, data), 400);
        foreach (var type in new[] { "text/notjson", "application/json-patch+json", "application/json; charset=utf-16" })
            Problem(await Send("POST", Collection, Body, type: type), 415);
        Problem(await Send("POST", Collection, bytes: [.. "{\"Title\":\""u8, 0xff, .. "\"}"u8]), 400);
        Assert.Empty((await Send("GET", Collection)).Json["rows"]!.AsArray());
        Assert.Equal(201, (await Send("POST", Collection, Body, type: "application/json; charset=utf-8")).Status);
    }

    [Fact]
    public async Task Rfc9745And8594RequireAnExplicitSchedule()
    {
        var live = await Send("GET", Collection);
        Assert.False(live.Headers.ContainsKey("Deprecation"));
        Assert.False(live.Headers.ContainsKey("Sunset"));
        var old = await Send("GET", "/api/v1/old");
        Assert.Equal("@0", old.Headers["Deprecation"].ToString());
        Assert.Equal("Fri, 02 Jan 1970 00:00:00 GMT", old.Headers["Sunset"].ToString());
        Assert.Equal("<https://example.org/upgrade>; rel=\"deprecation\"", old.Headers["Link"].ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ApiRetirement(
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(-1), new Uri("https://example.org")));
    }

    [Fact]
    public async Task Rfc6585LimitsCannotBeCached()
    {
        foreach (var (path, status) in new[] { ("/api/v1/required", 428), ("/api/v1/headers", 431) })
        {
            var response = await Send("GET", path);
            Problem(response, status);
            Assert.Equal("no-store", response.Headers.CacheControl.ToString());
        }
        for (var i = 0; i < 10; i++) await Send("POST", "/api/auth/v1/anonymous");
        var limited = await Send("POST", "/api/auth/v1/anonymous");
        Problem(limited, 429);
        Assert.Equal("60", limited.Headers.RetryAfter.ToString());
        Assert.Equal("no-store", limited.Headers.CacheControl.ToString());
    }

    [Theory]
    [InlineData("POST", "/api/transaction/v1/execute", "invalid")]
    [InlineData("POST", Collection, "owner")]
    [InlineData("PATCH", null, "owner")]
    public async Task StalledBodiesDoNotBlockWrites(string method, string? path, string key)
    {
        var ct = TestContext.Current.CancellationToken;
        path ??= (await Send("POST", Collection, Body)).Headers.Location.ToString();
        var pipes = Enumerable.Range(0, 3).Select(_ => new Pipe()).ToArray();
        var stalled = pipes.Select(p => Send(method, path, key: key, stream: p.Reader.AsStream())).ToArray();
        Assert.Equal(201, (await Send("POST", Collection, Body).WaitAsync(TimeSpan.FromSeconds(10), ct)).Status);
        Assert.DoesNotContain(stalled, t => t.IsCompleted);
        foreach (var pipe in pipes) await pipe.Writer.CompleteAsync();
        await Task.WhenAll(stalled);
    }

    [Fact]
    public async Task FullRecordQueuesReturn429()
    {
        async Task Full(string slots, params (string Method, string Path, string? Body)[] requests)
        {
            var ctx = new DefaultHttpContext { RequestServices = _app.Services };
            ctx.Request.Method = slots;
            var held = Enumerable.Range(0, 100).Select(_ => RateLimit.RecordSlotAsync(ctx).AsTask()).ToArray();
            foreach (var (method, path, body) in requests)
            {
                var busy = await Send(method, path, body);
                Problem(busy, 429);
                Assert.Equal("1", busy.Headers.RetryAfter.ToString());
            }
            foreach (var slot in held) (await slot).Dispose();
        }

        var item = (await Send("POST", Collection, Body)).Headers.Location.ToString();
        await Full("GET", ("GET", Collection, null), ("GET", item, null));
        await Full("POST", ("POST", Collection, Body), ("PATCH", item, Body), ("PUT", item, Body), ("DELETE", item, null), ("OPTIONS", item, null),
            ("POST", "/api/transaction/v1/execute", """{"operations":[{"op":"delete","apiName":"notes","recordId":"x"}]}"""));
        Assert.Equal(200, (await Send("GET", item)).Status);
    }

    [Fact]
    public async Task ValidatorsTrackTheVisibleRepresentation()
    {
        using var db = TestDb.Open(_connection);
        var field = await db.Fields.SingleAsync(TestContext.Current.CancellationToken);
        field.ReadRule = "1";
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var created = await Send("POST", Collection, Body);
        var path = created.Headers.Location.ToString();
        var tag = created.Headers.ETag.ToString();
        Assert.Equal(304, (await Send("GET", path, none: tag)).Status);
        field.ReadRule = "0";
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var hidden = await Send("GET", path, none: tag);
        Assert.Equal(200, hidden.Status);
        Assert.Null(hidden.Json["data"]!["Title"]);
        Assert.NotEqual(tag, hidden.Headers.ETag.ToString());
    }

    [Fact]
    public void Rfc6901EscapesFieldNames()
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.ContentType = "application/json";
        var problem = ApiProblems.Body(ctx, ApiProblem.Unprocessable, "invalid", invalid: ["a~/b"]);
        Assert.Equal("/a~0~1b", Assert.Single(Assert.IsType<string[]>(problem["pointers"])));
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
