using System.Net;
using System.Net.Sockets;
using Baseport.Providers;
using Baseport.Providers.Postgres;
using Baseport.Providers.Tds;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Baseport.Tests;

[CollectionDefinition(nameof(WireLimitsTests), DisableParallelization = true)]
public class WireLimitsCollection;

[Collection(nameof(WireLimitsTests))]
public class WireLimitsTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private ServiceProvider _services = null!;

    public async ValueTask InitializeAsync()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        await _connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => AppDbContext.Configure(o, _connection));
        _services = services.BuildServiceProvider();
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static async Task<bool> ClosedByServerAsync(Stream client, TimeSpan within)
    {
        var buffer = new byte[1];
        using var cts = new CancellationTokenSource(within);
        try { return await client.ReadAsync(buffer, cts.Token) == 0; }
        catch (IOException ex) when (ex.InnerException is SocketException) { return true; }
        catch (OperationCanceledException) { return false; }
    }

    [Fact]
    public async Task SilentClientIsDisconnected()
    {
        var saved = NetStreamExtensions.HandshakeTimeout;
        NetStreamExtensions.HandshakeTimeout = TimeSpan.FromMilliseconds(200);
        try
        {
            var scopes = _services.GetRequiredService<IServiceScopeFactory>();
            await using var connection = new TestConnection(async (stream, services, ct) =>
            {
                try { await PostgresConnection.HandleAsync(stream, services, ct); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }, scopes);
            var client = await connection.OpenAsync();
            Assert.True(await ClosedByServerAsync(client, TimeSpan.FromSeconds(5)));
        }
        finally
        {
            NetStreamExtensions.HandshakeTimeout = saved;
        }
    }

    private async Task EnableListenersAsync(string address, int port)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AppSettings.Add(new AppSettings
        {
            PostgresEnabled = true,
            PostgresPort = port,
            PostgresBindAddress = address,
            TdsEnabled = true,
            TdsPort = port,
            TdsBindAddress = address
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(WireDialect.Postgres)]
    [InlineData(WireDialect.Tds)]
    public async Task ConnectionsOverLimitAreClosed(WireDialect dialect)
    {
        using var listener = new TestListener();
        await EnableListenersAsync("127.0.0.1", listener.Port);
        var scopes = _services.GetRequiredService<IServiceScopeFactory>();
        using BackgroundService server = dialect == WireDialect.Postgres
            ? new PostgresServer(scopes) { Listen = _ => listener }
            : new TdsServer(scopes) { Listen = _ => listener };
        var ct = TestContext.Current.CancellationToken;
        await server.StartAsync(ct);
        var held = new List<Stream>();
        try
        {
            while (held.Count < NetStreamExtensions.MaxConnections)
                held.Add(await listener.ConnectAsync(ct));

            using var extra = await listener.ConnectAsync(ct);
            Assert.True(await ClosedByServerAsync(extra, TimeSpan.FromSeconds(2)));
            Assert.False(await ClosedByServerAsync(held[0], TimeSpan.FromMilliseconds(200)));
        }
        finally
        {
            foreach (var stream in held) stream.Dispose();
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StoredPublicAddressIsNotBound()
    {
        await EnableListenersAsync("0.0.0.0", 5432);
        // Observe the bind attempt itself. A machine denying every socket must not make this test pass.
        var attempts = new List<IPEndPoint>();
        IWireListener Observe(IPEndPoint endpoint)
        {
            attempts.Add(endpoint);
            throw new InvalidOperationException("Bind intercepted by test.");
        }
        var ct = TestContext.Current.CancellationToken;
        var scopes = _services.GetRequiredService<IServiceScopeFactory>();
        using var postgres = new PostgresServer(scopes) { Listen = Observe };
        using var tds = new TdsServer(scopes) { Listen = Observe };
        await postgres.ReconcileAsync(ct);
        await tds.ReconcileAsync(ct);
        Assert.Empty(attempts);

        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.AppSettings.ExecuteUpdateAsync(s => s.SetProperty(a => a.PostgresBindAddress, "127.0.0.1")
            .SetProperty(a => a.TdsBindAddress, "127.0.0.1"), ct);
        await postgres.ReconcileAsync(ct);
        await tds.ReconcileAsync(ct);
        Assert.Equal(2, attempts.Count);
        Assert.All(attempts, endpoint => Assert.Equal(IPAddress.Loopback, endpoint.Address));
    }

    [Fact]
    public async Task RunawayQueryIsStopped()
    {
        var saved = SqlEngine.StatementDeadline;
        SqlEngine.StatementDeadline = TimeSpan.FromMilliseconds(300);
        try
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var watch = System.Diagnostics.Stopwatch.StartNew();

            var result = await SqlEngine.ReadAsync(db,
                "WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c) SELECT count(*) FROM c", ct: TestContext.Current.CancellationToken);

            Assert.Contains("longer than", result.Error);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        }
        finally
        {
            SqlEngine.StatementDeadline = saved;
        }
    }

    [Fact]
    public async Task NormalQueryCompletes()
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var result = await SqlEngine.ReadAsync(db, "SELECT 1 AS one", ct: TestContext.Current.CancellationToken);

        Assert.Null(result.Error);
        Assert.Equal("1", Assert.Single(result.Rows)[0]);
    }
}

public class WireBindTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    public void LoopbackIsAllowed(string address) =>
        Assert.Null(WireBind.Problem(address, "Postgres", remoteAllowed: false));

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("192.168.1.10")]
    [InlineData("::")]
    public void PublicBindIsRefused(string address) =>
        Assert.Contains("Baseport:AllowRemoteProviders", WireBind.Problem(address, "Postgres", remoteAllowed: false));

    [Fact]
    public void PublicBindIsAllowedWithSetting() =>
        Assert.Null(WireBind.Problem("0.0.0.0", "Postgres", remoteAllowed: true));

    [Fact]
    public void MalformedAddressIsRefused() =>
        Assert.Contains("valid IP address", WireBind.Problem("not-an-ip", "TDS", remoteAllowed: true));

    [Fact]
    public void SettingsPatchRejectsPublicAddress()
    {
        var settings = new AppSettings();
        var body = new System.Text.Json.Nodes.JsonObject { ["tdsBindAddress"] = "0.0.0.0" };

        Assert.Contains("Baseport:AllowRemoteProviders", AdminEndpoints.ApplyProviderSettings(body, settings));
        Assert.Equal("127.0.0.1", settings.TdsBindAddress);
    }
}
