using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Baseport.Tests;

public sealed class ReservedFieldNameTests : IDisposable
{
    private const string Tables = "/api/_admin/tables";
    private const string Fields = Tables + "/{publicId}/fields";
    private const string Field = Fields + "/{fpid}";
    private const string Imports = "/api/_admin/imports";
    private const string ValidateField = "/api/_admin/validate-field";

    private static readonly IReadOnlyList<RouteEndpoint> Routes = ApiContractTests.Endpoints();

    private readonly SqliteConnection _connection = new("Filename=:memory:");
    private readonly AppDbContext _db;

    public ReservedFieldNameTests()
    {
        _connection.Open();
        _db = TestDb.Open(_connection);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Reply(int Status, JsonNode Body);

    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    private sealed class Remote(string json) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }

    private async Task<Reply> SendAsync(string method, string route, HttpContent body, string? table = null, string? field = null, string remote = "[]")
    {
        var endpoint = Routes.Single(e => e.RoutePattern.RawText == route &&
            e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));
        await using var db = TestDb.Open(_connection);
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(db)
            .AddSingleton<IHttpClientFactory>(new Remote(remote))
            .AddSingleton<ImportRunner>()
            .BuildServiceProvider();
        var ctx = new DefaultHttpContext { RequestServices = services, RequestAborted = Ct };
        ctx.Request.Method = method;
        ctx.Request.RouteValues["publicId"] = table;
        ctx.Request.RouteValues["fpid"] = field;
        ctx.Request.ContentType = body.Headers.ContentType!.ToString();
        ctx.Request.Body = await body.ReadAsStreamAsync(Ct);
        ctx.Request.ContentLength = ctx.Request.Body.Length;
        ctx.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
        using var output = new MemoryStream();
        ctx.Response.Body = output;

        await endpoint.RequestDelegate!(ctx);

        return new(ctx.Response.StatusCode, JsonNode.Parse(output.ToArray())!);
    }

    private static StringContent Json(object body) =>
        new(System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static MultipartFormDataContent Csv(string csv)
    {
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        return new MultipartFormDataContent
        {
            { file, "file", "Parts.csv" },
            { new StringContent("true"), "withRecords" }
        };
    }

    private async Task<(string Table, string Field)> SeedAsync(string field, bool proxy = false)
    {
        var table = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Legacy",
            IsProxy = proxy,
            Fields = [new() { Id = Ids.NewShortId(12), Name = field, DataType = "text" }]
        };
        _db.Tables.Add(table);
        await _db.SaveChangesAsync(Ct);
        return (table.Id, table.Fields.Single().Id);
    }

    private async Task<StringContent> ConnectionImportAsync()
    {
        var connection = new Connection { Id = Ids.NewShortId(12), Name = "Remote", BaseUrl = "https://93.184.216.34/api" };
        _db.Connections.Add(connection);
        await _db.SaveChangesAsync(Ct);
        return Json(new { connectionId = connection.Id, path = "items", tableName = "Remote" });
    }

    private Task<SqlEngine.Result> QueryAsync(string sql) =>
        SqlEngine.ReadAsync(_db, sql, WireCatalog.Views, restrict: false, ct: Ct);

    private static void AssertReserved(Reply reply)
    {
        Assert.Equal(400, reply.Status);
        Assert.Contains("reserved", reply.Body["errors"]!.ToJsonString());
    }

    [Theory]
    [InlineData("_id")]
    [InlineData("_ID")]
    [InlineData("_anything")]
    public async Task NewNamesCannotUseThePrefix(string name)
    {
        var (table, field) = await SeedAsync("Title");

        AssertReserved(await SendAsync("POST", Tables, Json(new { name = "New", fields = new[] { new { name, dataType = "text" } } })));
        AssertReserved(await SendAsync("POST", Fields, Json(new { name, dataType = "text" }), table));
        AssertReserved(await SendAsync("PATCH", Field, Json(new { name }), table, field));
        var check = await SendAsync("POST", ValidateField, Json(new { tableId = table, name, dataType = "text" }));
        Assert.False((bool)check.Body["valid"]!);

        Assert.Equal("Title", (await _db.Fields.AsNoTracking().SingleAsync(Ct)).Name);
    }

    [Fact]
    public async Task ExistingPrefixedFieldStaysEditable()
    {
        var (table, field) = await SeedAsync("_note");

        Assert.Equal(200, (await SendAsync("PATCH", Field, Json(new { name = "_note", label = "Note" }), table, field)).Status);
        var check = await SendAsync("POST", ValidateField, Json(new { tableId = table, fieldId = field, name = "_note", dataType = "text" }));
        Assert.True((bool)check.Body["valid"]!);
        AssertReserved(await SendAsync("PATCH", Field, Json(new { name = "_other" }), table, field));
    }

    [Fact]
    public async Task ProxyFieldsMayUseThePrefix()
    {
        var (table, _) = await SeedAsync("Title", proxy: true);

        Assert.Equal(200, (await SendAsync("POST", Fields, Json(new { name = "_id", dataType = "text" }), table)).Status);
    }

    [Fact]
    public async Task ImportKeepsSourceIdBesideRecordId()
    {
        var reply = await SendAsync("POST", Tables + "/import", Csv("id,created_at,name\n41,2020-01-02,Bolt\n42,2020-01-03,Nut\n"));
        Assert.Equal(200, reply.Status);

        var record = await _db.Records.AsNoTracking().OrderBy(r => r.JsonData).LastAsync(Ct);
        var result = await QueryAsync("SELECT * FROM Parts WHERE id = 42");

        Assert.Null(result.Error);
        Assert.Equal(new[] { "id", "created_at", "name", "_created_at", "_updated_at", "_id" }, result.Columns);
        var row = Assert.Single(result.Rows);
        Assert.Equal(record.Id, row[^1]);
        Assert.Equal(new[] { "42", "2020-01-03", "Nut" }, row.Take(3));
    }

    [Fact]
    public async Task ImportHeadersLoseThePrefix()
    {
        var reply = await SendAsync("POST", Tables + "/import", Csv("_id,id\na,b\n"));
        Assert.Equal(200, reply.Status);

        var result = await QueryAsync("SELECT id, id_2 FROM Parts");
        Assert.Equal(new[] { "a", "b" }, Assert.Single(result.Rows));
    }

    [Theory]
    [InlineData(Imports + "/preview")]
    [InlineData(Imports)]
    public async Task ConnectionImportHeadersLoseThePrefix(string route)
    {
        var reply = await SendAsync("POST", route, await ConnectionImportAsync(), remote: """[{"_id":"a","id":"b"}]""");

        Assert.Equal(200, reply.Status);
        var fields = (reply.Body["fields"] ?? reply.Body["table"]!["fields"])!.AsArray();
        Assert.Equal(new[] { "id", "id_2" }, fields.Select(f => (string)f!["name"]!));
        Assert.Equal(new[] { "_id", "id" }, fields.Select(f => (string)f!["label"]!));
    }

    [Fact]
    public async Task ConnectionImportValidatesItsFields()
    {
        // The label keeps the original header, so an overlong one is a field error no header cleanup can fix.
        var remote = $$"""[{"{{new string('a', 129)}}":"x"}]""";
        var body = await ConnectionImportAsync();
        var text = await body.ReadAsStringAsync(Ct);

        var preview = await SendAsync("POST", Imports + "/preview", body, remote: remote);
        var commit = await SendAsync("POST", Imports, new StringContent(text, Encoding.UTF8, "application/json"), remote: remote);

        Assert.Contains("label is too long", preview.Body["errors"]!.ToJsonString());
        Assert.Equal(400, commit.Status);
        Assert.Contains("label is too long", commit.Body["errors"]!.ToJsonString());
        Assert.False(await _db.Tables.AnyAsync(Ct));
    }

    [Theory]
    [InlineData(WireDialect.Postgres)]
    [InlineData(WireDialect.Tds)]
    public async Task StoredFieldNamedLikeASystemColumnGetsASuffix(WireDialect dialect)
    {
        var (id, _) = await SeedAsync("_id");
        var table = await _db.Tables.SingleAsync(Ct);
        table.ApiEnabled = true;
        table.ApiName = "legacy";
        var record = new Record { Id = Ids.NewShortId(12), TableId = id, JsonData = """{"_id":"42"}""" };
        _db.Records.Add(record);
        await _db.SaveChangesAsync(Ct);
        Task<SqlEngine.Result> Wire(string sql) =>
            SqlEngine.ReadAsync(_db, sql, conn => WireCatalog.Apply(conn, dialect, null), ct: Ct);

        var rows = await Wire("SELECT _id, _id_2 FROM Legacy");
        var columns = await Wire(dialect == WireDialect.Postgres
            ? "SELECT column_name FROM information_schema.columns ORDER BY ordinal_position"
            : "SELECT name FROM sys.columns ORDER BY column_id");

        Assert.Equal(new[] { record.Id, "42" }, Assert.Single(rows.Rows));
        Assert.Equal(new[] { "_id_2", "_created_at", "_updated_at", "_id" }, columns.Rows.Select(r => r[0]));
    }
}
