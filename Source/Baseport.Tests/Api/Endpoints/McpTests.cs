using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Baseport.Tests;

public sealed class McpHost : IAsyncLifetime
{
    internal const string Token = "mcp-test-token";
    internal const string ReadToken = "mcp-read-token";

    private readonly string _root = Directory.CreateTempSubdirectory("baseport-mcp-").FullName;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private WebApplication _app = null!;

    private string Database => "Data Source=" + Path.Combine(_root, "baseport.db");
    internal string Url { get; private set; } = "";
    internal string UserToken { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        await using (var db = TestDb.Open(Database))
        {
            await db.Database.EnsureCreatedAsync(_ct);
            var clients = Table("clients", Field("Name", "text", required: true));
            var orders = Table("orders", Field("OrderNo", "text", required: true, unique: true), Field("Total", "number"),
                Field("Client", "reference", options: $$"""{"tableId":"{{clients.Id}}"}"""), Field("Pin", "password"));
            var mine = Table("mine", Field("Owner", "text"));
            mine.ReadRule = "_ROW_.Owner = _USER_.id";
            var draft = Table("draft", Field("Name", "text"));
            draft.ApiEnabled = false;
            var proxy = Table("remote", Field("Name", "text"));
            proxy.IsProxy = true;
            db.Tables.AddRange(clients, orders, mine, draft, proxy);
            db.Buckets.AddRange(
                new Bucket { Id = "b1", Name = "open", ApiEnabled = true },
                new Bucket { Id = "b2", Name = "closed" });
            var user = Account("mcp-user", null, ApiMethods.Default);
            user.Role = AccountRoles.User;
            db.UserAccounts.AddRange(Account("mcp-agent", Token, ApiMethods.Default), Account("mcp-reader", ReadToken, "GET"), user);
            db.AppSettings.Add(new AppSettings { PublicAuthEnabled = true, OpenApiEnabled = false });
            await db.SaveChangesAsync(_ct);
            foreach (var table in new[] { clients, orders, mine }) await RecordIndexes.SyncAsync(db, table);
            FileStore.Initialize(Database);
            UserTokens.Initialize(null);
            UserTokens.Configure(new AppSettings());
            UserToken = (await UserTokens.IssueAsync(db, user, DateTime.UtcNow)).AuthToken;
        }
        (_app, Url) = await StartAsync(enabled: true);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        FileStore.Initialize("Data Source=baseport.db");
        Directory.Delete(_root, recursive: true);
    }

    private static FieldDefinition Field(string name, string type, bool required = false, bool unique = false, string options = "") => new()
    {
        Id = Ids.NewShortId(12),
        Name = name,
        DataType = type,
        IsRequired = required,
        IsUnique = unique,
        OptionsJson = options
    };

    private static TableDefinition Table(string apiName, params FieldDefinition[] fields) => new()
    {
        Id = Ids.NewShortId(12),
        Name = "Internal " + apiName,
        ApiName = apiName,
        ApiEnabled = true,
        Fields = [.. fields]
    };

    private static UserAccount Account(string id, string? token, string methods) => new()
    {
        Id = id,
        Username = id,
        Role = AccountRoles.Consumer,
        ApiEnabled = token is not null,
        ApiTokenMethods = methods,
        ApiTokenHash = token is null ? "" : ApiAuth.HashToken(token),
        ApiTokenExpiresAt = DateTime.UtcNow.AddDays(1)
    };

    internal async Task<(WebApplication App, string Url)> StartAsync(bool enabled)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration[McpEndpoints.EnabledKey] = enabled.ToString();
        builder.Services.AddDbContext<AppDbContext>(o => AppDbContext.Configure(o, Database));
        builder.Services.AddOutboundHttp();
        builder.Services.AddBaseportRateLimiter();
        builder.Services.AddBaseportTimeouts();
        builder.Services.AddBaseportMcp();
        builder.Services.AddSingleton<AuditLogWriter>();
        builder.Services.AddSingleton<ImportRunner>();
        var app = builder.Build();
        app.UseRequestTimeouts();
        app.MapBaseportEndpoints();
        await app.StartAsync(_ct);
        return (app, app.Urls.Single());
    }
}

[Collection(nameof(UserAuthTests))]
public sealed class McpTests(McpHost host) : IClassFixture<McpHost>
{
    private static readonly HttpClient Http = new();

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private Task<McpClient> ConnectAsync(string token) =>
        McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(host.Url + McpEndpoints.Route),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
        }), cancellationToken: _ct);

    private async Task<(bool Failed, JsonNode Body)> CallAsync(string tool, object? arguments = null, string token = McpHost.Token)
    {
        await using var client = await ConnectAsync(token);
        var values = arguments is null ? null : ((JsonObject)System.Text.Json.JsonSerializer.SerializeToNode(arguments)!)
            .ToDictionary(p => p.Key, p => (object?)p.Value);
        var result = await client.CallToolAsync(tool, values, cancellationToken: _ct);
        var text = ((TextContentBlock)result.Content.Single()).Text;
        return (result.IsError == true, text.StartsWith('{') || text.StartsWith('[') ? JsonNode.Parse(text)! : JsonValue.Create(text));
    }

    private async Task<JsonNode> OrderAsync(string number) =>
        (await CallAsync("create_record", new { table = "orders", values = new { OrderNo = number, Total = 10, Pin = "secret-pin" } })).Body;

    private async Task<int> StatusAsync(string url, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url + McpEndpoints.Route)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Accept", "application/json, text/event-stream");
        if (token is not null) request.Headers.Add("Authorization", "Bearer " + token);
        using var response = await Http.SendAsync(request, _ct);
        return (int)response.StatusCode;
    }

    [Theory]
    [InlineData(null, 401)]
    [InlineData("wrong", 401)]
    [InlineData(McpHost.Token, 200)]
    public async Task EndpointRequiresToken(string? token, int expected) => Assert.Equal(expected, await StatusAsync(host.Url, token));

    [Fact]
    public async Task EndpointIsAbsentWhenDisabled()
    {
        var (app, url) = await host.StartAsync(enabled: false);
        await using var _ = app;

        Assert.Equal((int)HttpStatusCode.NotFound, await StatusAsync(url, McpHost.Token));
    }

    [Fact]
    public void EndpointHasRequestBudget() =>
        Assert.All(ApiContractTests.Endpoints().Where(e => e.RoutePattern.RawText!.TrimEnd('/') == McpEndpoints.Route),
            e => Assert.Equal(RateLimit.Mcp, e.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName));

    [Fact]
    public async Task ToolSchemasHaveOnlyCallerArguments()
    {
        await using var client = await ConnectAsync(McpHost.Token);
        string[] known = ["table", "id", "values", "etag", "expand", "search", "filter", "sort", "order", "page", "pageSize", "cursor",
            "operations", "atomic", "bucket", "name", "fileName", "contentBase64"];

        var arguments = (await client.ListToolsAsync(cancellationToken: _ct))
            .SelectMany(t => JsonNode.Parse(t.JsonSchema.GetRawText())!["properties"]!.AsObject().Select(p => p.Key));

        Assert.All(arguments, name => Assert.Contains(name, known));
    }

    [Fact]
    public async Task SkillNamesExistingTools()
    {
        await using var client = await ConnectAsync(McpHost.Token);
        var tools = (await client.ListToolsAsync(cancellationToken: _ct)).Select(t => t.Name).Order().ToList();

        var named = Regex.Matches(McpEndpoints.Skill, "`((?:list|describe|get|create|update|replace|delete|run|upload)_[a-z]+)`")
            .Select(m => m.Groups[1].Value).Distinct().Order().ToList();

        Assert.Equal(tools, named);
    }

    [Fact]
    public async Task SkillDigestMatchesResource()
    {
        await using var client = await ConnectAsync(McpHost.Token);
        var listed = McpEndpoints.SkillList()["skills"]![0]!;

        var result = await client.ReadResourceAsync((string)listed["uri"]!, cancellationToken: _ct);
        var resource = (TextResourceContents)result.Contents.Single();

        Assert.Equal((string)listed["resources"]![0]!["digest"]!, "sha256:" + ApiAuth.HashToken(resource.Text));
        Assert.Equal(CacheScope.Public, result.CacheScope);
        Assert.Equal("baseport", (string)listed["frontmatter"]!["name"]!);
    }

    [Fact]
    public async Task CatalogListsPublishedTables()
    {
        var (_, body) = await CallAsync("list_tables");

        Assert.Equal(["clients", "mine", "orders"], body.AsArray().Select(t => (string)t!["table"]!));
        Assert.DoesNotContain("Internal", body.ToJsonString());
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("remote")]
    [InlineData("_users")]
    public async Task HiddenTableIsNotDescribed(string table) => Assert.True((await CallAsync("describe_table", new { table })).Failed);

    [Fact]
    public async Task DescribeNamesReferencedTable()
    {
        var (_, body) = await CallAsync("describe_table", new { table = "orders" });

        Assert.Equal("clients", (string)body["references"]!["Client"]!);
        Assert.Equal(["OrderNo"], body["schema"]!["required"]!.AsArray().Select(f => (string)f!));
    }

    [Theory]
    [InlineData("list_tables")]
    [InlineData("list_buckets")]
    public async Task UserTokenCannotReadUnpublishedCatalog(string tool) => Assert.True((await CallAsync(tool, token: host.UserToken)).Failed);

    [Fact]
    public async Task ReadOnlyKeyCannotWrite()
    {
        var (failed, body) = await CallAsync("create_record", new { table = "orders", values = new { OrderNo = "A" } }, McpHost.ReadToken);
        var (_, tables) = await CallAsync("list_tables", token: McpHost.ReadToken);

        Assert.True(failed);
        Assert.Equal(405, (int)body["status"]!);
        Assert.All(tables.AsArray(), t => Assert.Equal("[\"GET\"]", t!["methods"]!.ToJsonString()));
    }

    [Fact]
    public async Task ReadRuleFiltersRecords()
    {
        await CallAsync("create_record", new { table = "mine", values = new { Owner = "mcp-agent" } });
        var other = await CallAsync("create_record", new { table = "mine", values = new { Owner = "somebody" } });

        var (_, list) = await CallAsync("list_records", new { table = "mine" });
        var (refused, body) = await CallAsync("get_record", new { table = "mine", id = (string)other.Body["record"]!["id"]! });

        Assert.Equal("mcp-agent", (string)list["rows"]!.AsArray().Single()!["data"]!["Owner"]!);
        Assert.True(refused);
        Assert.Equal(403, (int)body["status"]!);
    }

    [Fact]
    public async Task SecretFieldIsNotReturned() => Assert.DoesNotContain("Pin", (await OrderAsync("secret")).ToJsonString());

    [Fact]
    public async Task StaleEtagIsRefused()
    {
        var created = await OrderAsync("stale");
        var id = (string)created["record"]!["id"]!;
        var etag = (string)created["etag"]!;

        var first = await CallAsync("update_record", new { table = "orders", id, values = new { Total = 11 }, etag });
        var second = await CallAsync("update_record", new { table = "orders", id, values = new { Total = 12 }, etag });

        Assert.False(first.Failed);
        Assert.Equal(412, (int)second.Body["status"]!);
    }

    [Fact]
    public async Task InvalidRecordNamesField()
    {
        var (failed, body) = await CallAsync("create_record", new { table = "orders", values = new { Total = "x" } });

        Assert.True(failed);
        Assert.Equal(["OrderNo", "Total"], body["invalid"]!.AsArray().Select(f => (string)f!).Order());
    }

    [Fact]
    public async Task FilterAndCursorSelectRecords()
    {
        await OrderAsync("filter-1");
        await OrderAsync("filter-2");

        var (_, first) = await CallAsync("list_records", new { table = "orders", search = "filter-", pageSize = 1 });
        var (_, next) = await CallAsync("list_records", new { table = "orders", search = "filter-", pageSize = 1, cursor = (string)first["nextCursor"]! });
        var (_, match) = await CallAsync("list_records", new { table = "orders", filter = new[] { "OrderNo:filter-1" } });

        Assert.Equal("filter-1", (string)next["rows"]![0]!["data"]!["OrderNo"]!);
        Assert.Equal(1, (int)match["total"]!);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task FailedTransactionKeepsRecordsUnlessAtomic(bool atomic, int kept)
    {
        var create = new { op = "create", apiName = "orders", value = new { OrderNo = "batch-" + atomic } };

        var (failed, body) = await CallAsync("run_transaction", new { operations = new[] { create, create }, atomic });
        var (_, list) = await CallAsync("list_records", new { table = "orders", filter = new[] { "OrderNo:batch-" + atomic } });

        Assert.True(failed);
        Assert.Equal(1, (int)body["index"]!);
        Assert.Equal(kept, (int)list["total"]!);
    }

    [Fact]
    public async Task MissingArgumentIsNamed()
    {
        var (failed, body) = await CallAsync("create_record", new { table = "orders" });

        Assert.True(failed);
        Assert.Contains("'values'", (string)body!);
    }

    [Fact]
    public async Task DeletedRecordIsAbsent()
    {
        var id = (string)(await OrderAsync("deleted"))["record"]!["id"]!;

        await CallAsync("delete_record", new { table = "orders", id });

        Assert.Equal(404, (int)(await CallAsync("get_record", new { table = "orders", id })).Body["status"]!);
    }

    [Fact]
    public async Task UploadedFileIsReadAndDeleted()
    {
        var (_, stored) = await CallAsync("upload_file", new { bucket = "open", fileName = "note.txt", contentBase64 = "aGVsbG8=" });
        var file = new { bucket = "open", name = (string)stored["name"]! };

        var read = await CallAsync("get_file", file);
        await CallAsync("delete_file", file);

        Assert.Equal("hello", (string)read.Body!);
        Assert.Equal(404, (int)(await CallAsync("get_file", file)).Body["status"]!);
    }

    [Theory]
    [InlineData("closed", "aGVsbG8=")]
    [InlineData("open", "not base64")]
    public async Task InvalidUploadIsRefused(string bucket, string contentBase64) =>
        Assert.True((await CallAsync("upload_file", new { bucket, fileName = "note.txt", contentBase64 })).Failed);
}
