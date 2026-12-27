using System.Text;
using System.Text.Json.Nodes;
using Baseport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Baseport.Tests;

public sealed class SchemaChangeTests : IAsyncLifetime
{
    private const string Tables = "/api/_admin/tables";
    private readonly SqliteConnection _connection = new("Filename=:memory:");
    private WebApplication _app = null!;
    private RequestDelegate _send = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _connection.OpenAsync(Ct);
        await using (var db = TestDb.Open(_connection))
        {
            await SchemaBootstrap.ApplyAsync(db);
            db.UserAccounts.Add(new()
            {
                Id = "consumer",
                Username = "consumer",
                ApiEnabled = true,
                ApiTokenHash = ApiAuth.HashToken("consumer"),
                ApiTokenExpiresAt = DateTime.UtcNow.AddDays(1),
                ApiTokenMethods = ApiMethods.Default
            });
            await db.SaveChangesAsync(Ct);
        }
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<AppDbContext>(o => AppDbContext.Configure(o, _connection));
        builder.Services.AddBaseportRateLimiter();
        builder.Services.AddHttpClient();
        _app = builder.Build();
        _app.UseApiHttp();
        _app.UseRouting();
        _app.MapPublicApiEndpoints();
        _app.MapTransactionEndpoints();
        _app.MapTableEndpoints();
        _app.UseEndpoints(_ => { });
        _send = ((IApplicationBuilder)_app).Build();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task<(int Status, JsonNode? Body)> SendAsync(string method, string path, string? body = null)
    {
        using var scope = _app.Services.CreateScope();
        var ctx = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        ctx.Request.Method = method;
        var parts = path.Split('?', 2);
        ctx.Request.Path = parts[0];
        if (parts.Length == 2) ctx.Request.QueryString = new QueryString("?" + parts[1]);
        ctx.Request.Headers.Authorization = "Bearer consumer";
        if (body != null)
        {
            ctx.Request.ContentType = "application/json";
            ctx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            ctx.Request.ContentLength = ctx.Request.Body.Length;
            ctx.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
        }
        var output = new MemoryStream();
        ctx.Response.Body = output;
        await _send(ctx);
        return (ctx.Response.StatusCode, output.Length == 0 ? null : JsonNode.Parse(output.ToArray()));
    }

    private async Task<string> TableAsync(string body)
    {
        var (status, table) = await SendAsync("POST", Tables, body);
        Assert.True(status == 200, table?.ToJsonString());
        return (string)table!["id"]!;
    }

    private async Task<TableDefinition> StoredAsync(string id)
    {
        await using var db = TestDb.Open(_connection);
        return await db.Tables.AsNoTracking().Include(t => t.Fields).SingleAsync(t => t.Id == id, Ct);
    }

    private async Task<string> FieldPathAsync(string table, string field) =>
        $"{Tables}/{table}/fields/{(await StoredAsync(table)).Fields.Single(f => f.Name == field).Id}";

    private async Task<string> RecordAsync(string apiName, string json)
    {
        var (status, record) = await SendAsync("POST", $"/api/v1/{apiName}/records", json);
        Assert.True(status == 201, record?.ToJsonString());
        return (string)record!["id"]!;
    }

    [Fact]
    public async Task SecondTableCannotTakeApiName()
    {
        await TableAsync("""{"name":"E1","apiName":"same","apiEnabled":true}""");

        Assert.Equal(400, (await SendAsync("POST", Tables, """{"name":"E2","apiName":"SAME"}""")).Status);

        var other = await TableAsync("""{"name":"E2","apiName":"other"}""");
        Assert.Equal(400, (await SendAsync("PATCH", $"{Tables}/{other}", """{"apiName":"same"}""")).Status);
    }

    [Fact]
    public async Task TableWithDuplicateApiNameCanBeUnpublished()
    {
        await TableAsync("""{"name":"E1","apiName":"same","apiEnabled":true}""");
        var other = await TableAsync("""{"name":"E2","apiName":"other","apiEnabled":true}""");
        await using (var db = TestDb.Open(_connection))
            await db.Tables.Where(t => t.Id == other).ExecuteUpdateAsync(t => t.SetProperty(x => x.ApiName, "same"), Ct);

        Assert.Equal(200, (await SendAsync("PATCH", $"{Tables}/{other}", """{"apiEnabled":false}""")).Status);
        Assert.Equal(400, (await SendAsync("PATCH", $"{Tables}/{other}", """{"apiEnabled":true}""")).Status);
    }

    [Fact]
    public async Task RenameUpdatesEveryReference()
    {
        var id = await TableAsync("""
            {"name":"Notes","apiName":"notes","apiEnabled":true,"readRule":"_ROW_.Price = 5 AND _USER_.id <> 'Price'","fields":[
              {"name":"Price","dataType":"number","validationExpr":"Price > 0"},
              {"name":"Total","dataType":"calculated","expression":"Price * 2 + data.Price + data['Price'] + min(1, 2)"},
              {"name":"Ref","dataType":"slug","optionsJson":"{\"sourceField\":\"Price\"}"},
              {"name":"Memo","dataType":"text","writeRule":"_REQ_.\"Price\" = 5"}]}
            """);
        await RecordAsync("notes", """{"Price":5,"Memo":"x"}""");

        Assert.Equal(200, (await SendAsync("PATCH", await FieldPathAsync(id, "Price"), """{"name":"Cost"}""")).Status);

        var table = await StoredAsync(id);
        FieldDefinition Field(string name) => table.Fields.Single(f => f.Name == name);
        Assert.Equal("""_ROW_."Cost" = 5 AND _USER_.id <> 'Price'""", table.ReadRule);
        Assert.Equal("Cost > 0", Field("Cost").ValidationExpr);
        Assert.Equal("Cost * 2 + data.Cost + data['Cost'] + min(1, 2)", Field("Total").Expression);
        Assert.Equal("Cost", FieldValidation.SlugSourceField(Field("Ref").OptionsJson));
        Assert.Equal("""_REQ_."Cost" = 5""", Field("Memo").WriteRule);
        var row = (await SendAsync("GET", "/api/v1/notes/records")).Body!["rows"]![0]!["data"]!;
        Assert.Equal((5, 21), ((int)row["Cost"]!, (int)row["Total"]!));
    }

    [Theory]
    [InlineData(""" "readRule":"_ROW_.Z IS NULL" """, "")]
    [InlineData(""" "createRule":"_REQ_.\"Z\" = 1" """, "")]
    [InlineData(""" "name":"Notes" """, """ "readRule":"_ROW_.Z = 1" """)]
    [InlineData(""" "name":"Notes" """, """ "validationExpr":"Z != 1" """)]
    public async Task ReferencedFieldCannotBeDeleted(string tableSetting, string fieldSetting)
    {
        var separator = fieldSetting.Length == 0 ? "" : ",";
        var name = tableSetting.Contains("name") ? "" : "\"name\":\"Notes\",";
        var id = await TableAsync($$"""{ {{name}}{{tableSetting}},"fields":[{"name":"Z"},{"name":"Other"{{separator}}{{fieldSetting}}}]}""");

        Assert.Equal(409, (await SendAsync("DELETE", await FieldPathAsync(id, "Z"))).Status);
        Assert.Equal(200, (await SendAsync("DELETE", await FieldPathAsync(id, "Other"))).Status);
    }

    [Fact]
    public async Task PatchRefusesStoredBrokenRule()
    {
        var id = await TableAsync("""{"name":"Notes","fields":[{"name":"Z"}]}""");
        await using (var db = TestDb.Open(_connection))
            await db.Tables.Where(t => t.Id == id).ExecuteUpdateAsync(t => t.SetProperty(x => x.ReadRule, "_ROW_.gone IS NULL"), Ct);

        Assert.Equal(400, (await SendAsync("PATCH", $"{Tables}/{id}", """{"description":"x"}""")).Status);
        Assert.Equal(200, (await SendAsync("PATCH", $"{Tables}/{id}", """{"description":"x","readRule":""}""")).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CallerCannotLinkUnreadableRecord(bool transaction)
    {
        var customers = await TableAsync("""{"name":"Customers","apiName":"customers","apiEnabled":true,"readRule":"_ROW_.Owner = 'me'","fields":[{"name":"Owner"}]}""");
        await TableAsync($$"""{"name":"Orders","apiName":"orders","apiEnabled":true,"fields":[{"name":"Memo"},{"name":"Customer","dataType":"reference","optionsJson":"{\"tableId\":\"{{customers}}\"}"}]}""");
        var mine = await RecordAsync("customers", """{"Owner":"me"}""");
        var hidden = await RecordAsync("customers", """{"Owner":"other"}""");

        async Task<int> CreateAsync(string customer) => transaction
            ? (await SendAsync("POST", "/api/transaction/v1/execute", $$$"""{"operations":[{"op":"create","apiName":"orders","value":{"Customer":"{{{customer}}}"}}]}""")).Status
            : (await SendAsync("POST", "/api/v1/orders/records", $$"""{"Customer":"{{customer}}"}""")).Status;
        Assert.InRange(await CreateAsync(mine), 200, 201);
        Assert.InRange(await CreateAsync(hidden), 400, 422);
    }

    [Fact]
    public async Task UnreadableTargetHasNoLinkAndStaysStored()
    {
        var customers = await TableAsync("""{"name":"Customers","apiName":"customers","apiEnabled":true,"readRule":"_ROW_.Owner = 'me'","fields":[{"name":"Owner"}]}""");
        var orders = await TableAsync($$"""{"name":"Orders","apiName":"orders","apiEnabled":true,"fields":[{"name":"Memo"},{"name":"Customer","dataType":"reference","optionsJson":"{\"tableId\":\"{{customers}}\"}"}]}""");
        var mine = await RecordAsync("customers", """{"Owner":"me"}""");
        await RecordAsync("orders", $$"""{"Customer":"{{mine}}"}""");
        var hidden = await RecordAsync("customers", """{"Owner":"other"}""");
        await using (var db = TestDb.Open(_connection))
        {
            db.Records.Add(new() { Id = "order", TableId = orders, JsonData = $$"""{"Customer":"{{hidden}}"}""", CreatedAt = DateTime.UtcNow.AddMinutes(1) });
            await db.SaveChangesAsync(Ct);
        }

        var rows = (await SendAsync("GET", "/api/v1/orders/records")).Body!["rows"]!;

        Assert.Null(rows[0]!["links"]!["Customer"]);
        Assert.Equal($"/api/v1/customers/records/{mine}", (string?)rows[1]!["links"]!["Customer"]);
        Assert.Equal(200, (await SendAsync("PATCH", "/api/v1/orders/records/order", """{"Memo":"x"}""")).Status);
    }

    [Fact]
    public async Task SlowSearchPatternIsBadRequest()
    {
        await TableAsync("""{"name":"Notes","apiName":"notes","apiEnabled":true,"fields":[{"name":"Memo"}]}""");
        await RecordAsync("notes", $$"""{"Memo":"{{new string('a', 60)}}!"}""");

        var (status, body) = await SendAsync("GET", "/api/v1/notes/records?q=" + Uri.EscapeDataString("/(?=a)(a+)+$/"));

        Assert.Equal(400, status);
        Assert.Contains("pattern", (string)body!["detail"]!);
    }

    private sealed class HasBody : IHttpRequestBodyDetectionFeature { public bool CanHaveBody => true; }
}
