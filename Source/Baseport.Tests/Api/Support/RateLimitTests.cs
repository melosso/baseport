using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Baseport.Tests;

public sealed class RateLimitTests
{
    [Fact]
    public async Task BusyRecordRoutesLeaveRoomForTheConsoleAndReleaseCapacity()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddBaseportRateLimiter();
        builder.Services.AddDbContext<AppDbContext>();
        await using var app = builder.Build();
        app.MapPublicApiEndpoints();
        app.MapTransactionEndpoints();
        app.MapFragmentEndpoints();
        app.MapConsoleEndpoints();
        app.UseRouting();
        app.UseRateLimiter();

        // Hold requests after admission, before any database work.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var admitted = 0;
        app.Run(ctx =>
        {
            if (ctx.Request.Path != "/api/v1/busy/records") return Task.CompletedTask;
            Interlocked.Increment(ref admitted);
            return release.Task;
        });
        var pipeline = ((IApplicationBuilder)app).Build();

        async Task<HttpResponse> Send(string method, string path)
        {
            var ctx = new DefaultHttpContext { RequestServices = app.Services };
            ctx.Request.Method = method;
            ctx.Request.Path = path;
            if (method == "POST") ctx.Request.ContentType = "application/json";
            ctx.Response.Body = new MemoryStream();
            await pipeline(ctx);
            return ctx.Response;
        }

        async Task Rejected(string method, string path, string retry)
        {
            var response = await Send(method, path).WaitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(429, response.StatusCode);
            Assert.Equal(retry, response.Headers.RetryAfter.ToString());
            Assert.Equal(ApiProblems.ContentType, response.ContentType);
        }

        const string other = "/api/v1/other/records";
        var reads = Enumerable.Range(0, 100).Select(_ => Send("GET", "/api/v1/busy/records")).ToArray();
        var readers = admitted;
        Assert.InRange(readers, 1, 16);
        await Rejected("GET", other, "1");
        await Rejected("GET", other + "/row", "1");
        Assert.Equal(200, (await Send("POST", other)).StatusCode);

        var writes = Enumerable.Range(0, 100).Select(_ => Send("POST", "/api/v1/busy/records")).ToArray();
        Assert.Equal(readers + 2, admitted);
        await Rejected("POST", "/api/transaction/v1/execute", "1");
        foreach (var method in new[] { "PATCH", "PUT", "DELETE" })
            await Rejected(method, other + "/row", "1");

        foreach (var path in new[] { "/_/admin", "/api/_admin/fragments/tables", "/api/v1/other/subscribe" })
            Assert.Equal(200, (await Send("GET", path)).StatusCode);

        release.SetResult();
        var results = await Task.WhenAll(reads.Concat(writes));
        Assert.Equal(readers + 2 + 2 * 64, results.Count(r => r.StatusCode == 200));
        Assert.Equal(200, (await Send("GET", other)).StatusCode);
        Assert.Equal(200, (await Send("POST", other)).StatusCode);

        for (var i = 0; i < 60; i++) await Send("GET", "/api/openapi.json");
        await Rejected("GET", "/api/openapi.json", "60");
    }
}
