using System.Threading.Channels;
using Xunit;
using Baseport;

namespace Baseport.Tests;

public sealed class ShutdownTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RunningJobFinishes()
    {
        var started = new TaskCompletionSource();
        var finished = false;
        using var scheduler = new JobScheduler(async (_, work) =>
        {
            started.TrySetResult();
            await Task.Delay(300, work);
            finished = true;
        }, TimeSpan.FromMilliseconds(10));

        await scheduler.StartAsync(Ct);
        await started.Task.WaitAsync(Ct);
        await scheduler.StopAsync(Ct);

        Assert.True(finished);
    }

    [Fact]
    public async Task HostShutdownDeadlineCancelsJob()
    {
        var started = new TaskCompletionSource();
        var cancelled = false;
        using var scheduler = new JobScheduler(async (_, work) =>
        {
            started.TrySetResult();
            try { await Task.Delay(TimeSpan.FromSeconds(30), work); }
            catch (OperationCanceledException) { cancelled = true; throw; }
        }, TimeSpan.FromMilliseconds(10));

        await scheduler.StartAsync(Ct);
        await started.Task.WaitAsync(Ct);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await scheduler.StopAsync(deadline.Token);
        await Task.Delay(100, Ct);

        Assert.True(cancelled);
    }

    [Fact]
    public async Task StreamSendsHeadersBeforeFirstEvent()
    {
        var response = new Microsoft.AspNetCore.Http.DefaultHttpContext().Response;
        var body = new FlushProbe();
        response.Body = body;
        using var stopping = new CancellationTokenSource();

        await using var stream = PublicApiEndpoints.Stream(Channel.CreateUnbounded<RecordEvent>(), response, null!, "t", default, stopping.Token, Ct).GetAsyncEnumerator(Ct);
        var next = stream.MoveNextAsync();

        Assert.True(body.Flushed);
        Assert.False(next.IsCompleted);
        await stopping.CancelAsync();
        Assert.False(await next);
    }

    [Fact]
    public async Task QuietStreamSendsKeepAlive()
    {
        var response = new Microsoft.AspNetCore.Http.DefaultHttpContext().Response;
        var body = new MemoryStream();
        response.Body = body;
        using var stopping = new CancellationTokenSource();

        await using var stream = PublicApiEndpoints.Stream(Channel.CreateUnbounded<RecordEvent>(), response, null!, "t", default, stopping.Token, Ct,
            TimeSpan.FromMilliseconds(20)).GetAsyncEnumerator(Ct);
        var next = stream.MoveNextAsync().AsTask();
        while (body.Length == 0) await Task.Delay(10, Ct);
        await stopping.CancelAsync();

        Assert.False(await next);
        Assert.StartsWith(": keep-alive\n\n", System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }

    private sealed class FlushProbe : MemoryStream
    {
        public bool Flushed { get; private set; }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            Flushed = true;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task StreamEndsOnStop()
    {
        var channel = Channel.CreateUnbounded<RecordEvent>();
        using var stopping = new CancellationTokenSource();
        var stream = PublicApiEndpoints.Stream(channel, new Microsoft.AspNetCore.Http.DefaultHttpContext().Response, null!, "t", default, stopping.Token, Ct);

        var drain = Task.Run(async () => { await foreach (var _ in stream) { } }, Ct);
        await stopping.CancelAsync();

        await drain.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(drain.IsCompletedSuccessfully);
    }
}
