using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Baseport.Tests;

public sealed class RateLimitTests
{
    [Fact]
    public async Task RecordSlotsSeparateReadsFromWritesAndReleaseCapacity()
    {
        var services = new ServiceCollection();
        services.AddBaseportRateLimiter();
        await using var provider = services.BuildServiceProvider();

        Task<RateLimitLease> Slot(string method)
        {
            var ctx = new DefaultHttpContext { RequestServices = provider };
            ctx.Request.Method = method;
            return RateLimit.RecordSlotAsync(ctx).AsTask();
        }

        var reads = Enumerable.Range(0, 100).Select(_ => Slot("GET")).ToArray();
        var rejectedReads = reads.Where(t => t.IsCompleted && !t.Result.IsAcquired).ToArray();
        Assert.InRange(100 - rejectedReads.Length - 64, 1, 16);

        var writes = Enumerable.Range(0, 100).Select(i => Slot(i % 2 == 0 ? "POST" : "DELETE")).ToArray();
        Assert.Equal(2, writes.Count(t => t.IsCompleted && t.Result.IsAcquired));
        Assert.Equal(100 - 2 - 64, writes.Count(t => t.IsCompleted && !t.Result.IsAcquired));

        foreach (var pending in reads.Concat(writes))
            (await pending.WaitAsync(TestContext.Current.CancellationToken)).Dispose();
        using var read = await Slot("GET");
        using var write = await Slot("POST");
        Assert.True(read.IsAcquired && write.IsAcquired);
    }
}
