using System.Text;
using Baseport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Baseport.Tests;

public sealed class RecordConcurrencyTests : IAsyncLifetime
{
    private const string TableId = "notestable01";
    private const string SkuId = "skufield0001";
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"baseport-concurrency-{Guid.NewGuid():N}.db");
    private readonly FailingSave _failure = new();
    private WebApplication _app = null!;
    private RequestDelegate _send = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AppDbContext Db() => TestDb.Open($"Data Source={_path}");

    public async ValueTask InitializeAsync()
    {
        await using var db = Db();
        await SchemaBootstrap.ApplyAsync(db);
        var table = new TableDefinition
        {
            Id = TableId,
            Name = "Notes",
            ApiEnabled = true,
            ApiName = "notes",
            ApiMethods = ApiMethods.Default,
            CreatedAt = DateTime.UtcNow,
            Fields = [new() { Id = SkuId, Name = "Sku", IsUnique = true }]
        };
        db.Tables.Add(table);
        db.UserAccounts.Add(new()
        {
            Id = Ids.NewShortId(12),
            Username = "owner",
            ApiEnabled = true,
            ApiTokenHash = ApiAuth.HashToken("owner"),
            ApiTokenExpiresAt = DateTime.UtcNow.AddDays(1),
            ApiTokenMethods = ApiMethods.Default
        });
        await db.SaveChangesAsync(Ct);
        await RecordIndexes.SyncAsync(db, table);

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<AppDbContext>(o =>
        {
            AppDbContext.Configure(o, $"Data Source={_path}");
            o.AddInterceptors(_failure);
        });
        builder.Services.AddBaseportRateLimiter();
        builder.Services.AddHttpClient();
        _app = builder.Build();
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
        SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_path) + "*")) File.Delete(file);
    }

    private async Task<int> SendAsync(string method, string path, string? body = null)
    {
        using var scope = _app.Services.CreateScope();
        var ctx = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        ctx.Request.Method = method;
        ctx.Request.Path = path;
        ctx.Request.Headers.Authorization = "Bearer owner";
        if (body != null)
        {
            ctx.Request.ContentType = "application/json";
            ctx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            ctx.Request.ContentLength = ctx.Request.Body.Length;
            ctx.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
        }
        ctx.Response.Body = new MemoryStream();
        await _send(ctx);
        return ctx.Response.StatusCode;
    }

    private async Task<List<string>> StoredAsync()
    {
        await using var db = Db();
        return await db.Records.AsNoTracking().OrderBy(r => r.Id).Select(r => r.JsonData).ToListAsync(Ct);
    }

    [Theory]
    [InlineData("/api/v1/notes/records", """{"Sku":"K#"}""")]
    [InlineData("/api/transaction/v1/execute", """{"operations":[{"op":"create","apiName":"notes","value":{"Sku":"K#"}}]}""")]
    [InlineData("/api/_admin/tables/notestable01/records", """{"Sku":"K#"}""")]
    public async Task ParallelCreatesStoreUniqueValueOnce(string path, string body)
    {
        for (var i = 0; i < 30; i++)
        {
            var json = body.Replace("#", i.ToString(), StringComparison.Ordinal);
            var codes = await Task.WhenAll(Task.Run(() => SendAsync("POST", path, json), Ct), Task.Run(() => SendAsync("POST", path, json), Ct));
            Assert.Single(codes, c => c is 200 or 201);
            Assert.Single(codes, c => c is 400 or 409);
        }

        Assert.Equal(30, (await StoredAsync()).Count);
    }

    [Fact]
    public async Task ParallelUpdatesStoreUniqueValueOnce()
    {
        await using (var db = Db())
        {
            db.Records.AddRange(
                new() { Id = "first", TableId = TableId, JsonData = "{}", CreatedAt = DateTime.UtcNow },
                new() { Id = "second", TableId = TableId, JsonData = "{}", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(Ct);
        }

        for (var i = 0; i < 30; i++)
        {
            var json = $$"""{"Sku":"K{{i}}"}""";
            await Task.WhenAll(new[] { "first", "second" }.Select(id => Task.Run(() => SendAsync("PATCH", $"/api/v1/notes/records/{id}", json), Ct)));
            Assert.Equal(2, (await StoredAsync()).Distinct().Count());
        }
    }

    [Theory]
    [InlineData("PATCH", """{"name":"Code"}""")]
    [InlineData("DELETE", null)]
    public async Task FailedFieldChangeKeepsFieldAndValues(string method, string? body)
    {
        await SendAsync("POST", "/api/v1/notes/records", """{"Sku":"A"}""");
        _failure.Enabled = true;

        await Assert.ThrowsAsync<DbUpdateException>(() => SendAsync(method, $"/api/_admin/tables/{TableId}/fields/{SkuId}", body));

        await using var db = Db();
        Assert.Equal("Sku", (await db.Fields.SingleAsync(f => f.TableId == TableId, Ct)).Name);
        Assert.Equal(["""{"Sku":"A"}"""], await StoredAsync());
    }

    [Fact]
    public async Task RenameMovesStoredValues()
    {
        await SendAsync("POST", "/api/v1/notes/records", """{"Sku":"A"}""");

        Assert.Equal(200, await SendAsync("PATCH", $"/api/_admin/tables/{TableId}/fields/{SkuId}", """{"name":"Code"}"""));

        Assert.Equal(["""{"Code":"A"}"""], await StoredAsync());
        Assert.Equal(409, await SendAsync("POST", "/api/v1/notes/records", """{"Code":"A"}"""));
    }

    private sealed class HasBody : IHttpRequestBodyDetectionFeature { public bool CanHaveBody => true; }

    private sealed class FailingSave : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data, InterceptionResult<int> result, CancellationToken ct = default) =>
            Enabled && data.Context!.ChangeTracker.Entries<Record>().Any(e => e.State == EntityState.Modified)
                ? throw new DbUpdateException("lost the race")
                : ValueTask.FromResult(result);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public async Task ParallelTransactionUpdatesDoNotFail(string transaction)
    {
        await using (var db = Db())
        {
            db.Records.Add(new() { Id = "first", TableId = TableId, JsonData = "{}", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(Ct);
        }

        for (var i = 0; i < 30; i++)
        {
            var codes = await Task.WhenAll(new[] { "A", "B" }.Select(sku => Task.Run(() => SendAsync("POST", "/api/transaction/v1/execute",
                $$$"""{"transaction":{{{transaction}}},"operations":[{"op":"update","apiName":"notes","recordId":"first","value":{"Sku":"{{{sku}}}{{{i}}}"}}]}"""), Ct)));
            Assert.Equal([200, 200], codes);
        }
    }
}
