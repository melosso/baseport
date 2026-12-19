using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Baseport.Tests;

public sealed class OutboundHttpTests : IAsyncDisposable
{
    private readonly TestListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serving;

    public OutboundHttpTests()
    {
        _serving = ServeAsync();
    }

    private int Port => _listener.Port;

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                using var stream = await _listener.AcceptAsync(_stop.Token);
                var buffer = new byte[4096];
                var request = "";
                while (!request.Contains("\r\n\r\n"))
                {
                    var read = await stream.ReadAsync(buffer, _stop.Token);
                    if (read == 0) break;
                    request += Encoding.ASCII.GetString(buffer, 0, read);
                }
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    "HTTP/1.1 302 Found\r\nLocation: http://203.0.113.9/elsewhere\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), _stop.Token);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Dispose();
        await _serving;
        _stop.Dispose();
    }

    [Fact]
    public async Task RedirectIsNotFollowed()
    {
        var handler = ProxyTarget.Handler(allowPrivate: true);
        if (_listener.InMemory) handler.ConnectCallback = (_, ct) => _listener.ConnectAsync(ct);
        using var http = new HttpClient(handler);

        using var response = await http.GetAsync($"http://127.0.0.1:{Port}/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public async Task PrivateAddressIsRefused(string host)
    {
        using var http = new HttpClient(ProxyTarget.Handler(allowPrivate: false));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync($"http://{host}:{Port}/", TestContext.Current.CancellationToken));
        Assert.Contains("private or loopback", ex.ToString());
    }

    [Fact]
    public async Task DefaultClientRefusesPrivateAddress()
    {
        ProxyTarget.Configure(new AppSettings());
        var registrations = new ServiceCollection().AddOutboundHttp();
        if (_listener.InMemory)
            registrations.AddHttpClient(ProxyTarget.OidcClient).ConfigurePrimaryHttpMessageHandler((handler, _) =>
            {
                var sockets = Assert.IsType<SocketsHttpHandler>(handler);
                Assert.Null(sockets.ConnectCallback);
                sockets.ConnectCallback = (_, ct) => _listener.ConnectAsync(ct);
            });
        using var services = registrations.BuildServiceProvider();
        var factory = services.GetRequiredService<IHttpClientFactory>();

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            factory.CreateClient().GetAsync($"http://127.0.0.1:{Port}/", TestContext.Current.CancellationToken));
        Assert.Contains("private or loopback", ex.ToString());

        using var response = await factory.CreateClient(ProxyTarget.OidcClient).GetAsync($"http://127.0.0.1:{Port}/", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
    }
}
