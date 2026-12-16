using System.Net;
using System.Net.Sockets;

namespace Baseport.Providers;

internal interface IWireListener : IDisposable
{
    ValueTask<Stream> AcceptAsync(CancellationToken ct);
}

internal sealed class WireListener : IWireListener
{
    private readonly TcpListener _listener;

    internal WireListener(IPEndPoint endpoint)
    {
        _listener = new TcpListener(endpoint);
        _listener.Start();
    }

    internal IPEndPoint Endpoint => (IPEndPoint)_listener.LocalEndpoint;

    public async ValueTask<Stream> AcceptAsync(CancellationToken ct)
    {
        while (true)
        {
            var socket = await _listener.AcceptSocketAsync(ct);
            try
            {
                socket.NoDelay = true;
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is SocketException or IOException)
            {
                // A peer can disconnect before stream setup. Keep accepting other clients.
                socket.Dispose();
            }
        }
    }

    public void Dispose() => _listener.Dispose();
}
