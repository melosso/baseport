using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Baseport.Providers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Baseport.Tests;

// Keep TCP coverage on normal hosts. Only a denied loopback bind selects the pipe transport.
internal sealed class TestListener : IWireListener
{
    private readonly WireListener? _tcp;
    private readonly Channel<Stream> _pending = Channel.CreateUnbounded<Stream>();

    public TestListener()
    {
        try { _tcp = new WireListener(new IPEndPoint(IPAddress.Loopback, 0)); }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AccessDenied) { }
    }

    internal bool InMemory => _tcp == null;
    internal int Port => _tcp?.Endpoint.Port ?? 80;

    public ValueTask<Stream> AcceptAsync(CancellationToken ct) =>
        _tcp?.AcceptAsync(ct) ?? _pending.Reader.ReadAsync(ct);

    internal async ValueTask<Stream> ConnectAsync(CancellationToken ct)
    {
        if (_tcp != null)
        {
            var client = new TcpClient();
            try
            {
                await client.ConnectAsync(_tcp.Endpoint, ct);
                return client.GetStream();
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        var request = new Pipe();
        var reply = new Pipe();
        await _pending.Writer.WriteAsync(new PipeStream(request.Reader.AsStream(), reply.Writer.AsStream()), ct);
        return new PipeStream(reply.Reader.AsStream(), request.Writer.AsStream());
    }

    public void Dispose()
    {
        _tcp?.Dispose();
        _pending.Writer.TryComplete();
        while (_pending.Reader.TryRead(out var stream)) stream.Dispose();
    }

    private sealed class PipeStream(Stream reader, Stream writer) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() => writer.Flush();
        public override int Read(byte[] buffer, int offset, int count) => reader.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => writer.Write(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => reader.ReadAsync(buffer, ct);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => writer.WriteAsync(buffer, ct);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                reader.Dispose();
                writer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

internal sealed class TestConnection(Func<Stream, IServiceScopeFactory, CancellationToken, Task> handle,
    IServiceScopeFactory scopes) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private Stream? _client;
    private Task? _server;

    internal async Task<Stream> OpenAsync()
    {
        using var listener = new TestListener();
        var ct = TestContext.Current.CancellationToken;
        _client = await listener.ConnectAsync(ct);
        _server = ServeAsync(await listener.AcceptAsync(ct));
        return _client;
    }

    private async Task ServeAsync(Stream server)
    {
        using (server)
            try { await handle(server, scopes, _stop.Token); }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            if (_server != null) await _server;
        }
        finally
        {
            _client?.Dispose();
            _stop.Dispose();
        }
    }
}
