using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace Baseport;

// Streams form uploads to a local clamd before they are stored. Off unless Baseport:FileScanner is set.
internal static class FileScanner
{
    internal enum Verdict { Clean, Infected, Unavailable }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    // host:port, or the path of a Unix socket.
    internal static string Address { get; set; } = "";

    internal static async Task<Verdict> ScanAsync(byte[] content, CancellationToken ct)
    {
        if (Address.Length == 0) return Verdict.Clean;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Limit);
        try
        {
            using var socket = await ConnectAsync(timeout.Token);
            await using var stream = new NetworkStream(socket);
            await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), timeout.Token);
            var size = new byte[4];
            for (var offset = 0; offset < content.Length; offset += 65536)
            {
                var chunk = content.AsMemory(offset, Math.Min(65536, content.Length - offset));
                BinaryPrimitives.WriteInt32BigEndian(size, chunk.Length);
                await stream.WriteAsync(size, timeout.Token);
                await stream.WriteAsync(chunk, timeout.Token);
            }
            BinaryPrimitives.WriteInt32BigEndian(size, 0);
            await stream.WriteAsync(size, timeout.Token);

            using var reader = new StreamReader(stream, Encoding.ASCII);
            var reply = (await reader.ReadToEndAsync(timeout.Token)).TrimEnd('\0', '\n');
            if (reply == "stream: OK") return Verdict.Clean;
            if (reply.EndsWith(" FOUND", StringComparison.Ordinal))
            {
                Serilog.Log.Warning("The file scanner refused a form upload: {Reply}", ClientErrorEndpoints.Clean(reply, 200));
                return Verdict.Infected;
            }
            Serilog.Log.Error("The file scanner gave no verdict: {Reply}", ClientErrorEndpoints.Clean(reply, 200));
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            Serilog.Log.Error(ex, "The file scanner at {Address} did not answer", Address);
        }
        return Verdict.Unavailable;
    }

    private static async Task<Socket> ConnectAsync(CancellationToken ct)
    {
        var unix = Address.StartsWith('/');
        var socket = unix ? new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) : new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (unix) await socket.ConnectAsync(new UnixDomainSocketEndPoint(Address), ct);
            else
            {
                var split = Address.LastIndexOf(':');
                await socket.ConnectAsync(Address[..split], int.Parse(Address.AsSpan(split + 1), System.Globalization.CultureInfo.InvariantCulture), ct);
            }
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static string? Problem(string? address) =>
        string.IsNullOrWhiteSpace(address) || address.StartsWith('/') ||
        address.LastIndexOf(':') is > 0 and var split && ushort.TryParse(address.AsSpan(split + 1), out _)
            ? null
            : "Baseport:FileScanner must be host:port or the path of a Unix socket.";
}
