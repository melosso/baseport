using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Baseport.Providers.Postgres;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Baseport.Tests;

public class PostgresProviderTests : IAsyncLifetime
{
    private const string Token = "wire-test-token";
    private string _accountId = "";
    private SqliteConnection _connection = null!;
    private ServiceProvider _services = null!;
    private TestConnection _wire = null!;

    public async ValueTask InitializeAsync()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        await _connection.OpenAsync();

        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection));
        _services = services.BuildServiceProvider();

        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.Tables.Add(new TableDefinition { Id = Ids.NewShortId(12), Name = "Orders", ApiEnabled = true, ApiName = "orders" });
            _accountId = Ids.NewShortId(12);
            db.UserAccounts.Add(new UserAccount
            {
                Id = _accountId,
                Username = "wire-test",
                Email = "wire@test.local",
                ApiEnabled = true,
                ApiTokenHash = ApiAuth.HashToken(Token),
            });
            await db.SaveChangesAsync();
        }
        _wire = new TestConnection(PostgresConnection.HandleAsync, _services.GetRequiredService<IServiceScopeFactory>());
    }

    public async ValueTask DisposeAsync()
    {
        await _wire.DisposeAsync();
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WireMatchesSqlEngine()
    {
        const string sql = "SELECT tablename FROM pg_catalog.pg_tables WHERE schemaname = 'public'";
        var stream = await ConnectAsync();
        var (columns, rows) = await RunQueryAsync(stream, sql);

        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var direct = await SqlEngine.ReadAsync(db, sql, conn => WireCatalog.Apply(conn, WireDialect.Postgres, new UserAccount { Id = _accountId }), ct: TestContext.Current.CancellationToken);

        Assert.Equal(direct.Columns, columns);
        Assert.Equal(direct.Rows, rows);
        Assert.Equal("Orders", Assert.Single(Assert.Single(rows)));
    }

    [Theory]
    [InlineData("SELECT authsigningkey FROM _settings")]
    [InlineData("SELECT passwordhash FROM _users")]
    [InlineData("SELECT * FROM _records")]
    [InlineData("SELECT name FROM sqlite_master")]
    public async Task SystemTableIsRefused(string sql)
    {
        var stream = await ConnectAsync();
        await SendQueryAsync(stream, sql);
        Assert.Equal('E', (await ReadMessageAsync(stream))!.Value.Type);
    }

    [Fact]
    public async Task WrongTokenIsRefused()
    {
        var stream = await _wire.OpenAsync();
        await SendStartupAsync(stream);
        var auth = await ReadMessageAsync(stream);
        Assert.Equal('R', auth!.Value.Type);

        await SendPasswordAsync(stream, "not-the-token");
        var reply = await ReadMessageAsync(stream);
        Assert.Equal('E', reply!.Value.Type);
    }

    [Fact]
    public async Task NpgsqlReadsWithTheDocumentedConnectionString()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptSocketAsync(ct);
            await PostgresConnection.HandleAsync(socket, _services.GetRequiredService<IServiceScopeFactory>(), ct);
        }, ct);

        await using (var source = Npgsql.NpgsqlDataSource.Create($"Host=127.0.0.1;Port={port};Username=baseport;Password={Token};SSL Mode=Disable"))
        {
            // The second round reuses the pooled connection after its reset.
            for (var round = 0; round < 2; round++)
            {
                await using var connection = await source.OpenConnectionAsync(ct);
                await using var command = new Npgsql.NpgsqlCommand("SELECT tablename FROM pg_catalog.pg_tables WHERE tablename = $1 AND 1 = $2", connection)
                {
                    Parameters = { new() { Value = "Orders" }, new() { Value = 1 } }
                };
                Assert.Equal("Orders", await command.ExecuteScalarAsync(ct));
            }
        }
        await server;
    }

    [Fact]
    public async Task BatchStopsAtTheFirstError()
    {
        var stream = await ConnectAsync();
        await SendQueryAsync(stream, "SELECT 1; SELECT passwordhash FROM _users; SELECT 2");

        var types = new List<char>();
        do types.Add((await ReadMessageAsync(stream))!.Value.Type); while (types[^1] != 'Z');

        Assert.Equal(['T', 'D', 'C', 'E', 'Z'], types);
    }

    [Fact]
    public async Task BrokenQueryKeepsConnection()
    {
        var stream = await ConnectAsync();

        await SendQueryAsync(stream, "SELECT NoSuchColumn FROM \"Orders\"");
        var errorMsg = await ReadMessageAsync(stream);
        Assert.Equal('E', errorMsg!.Value.Type);
        var ready = await ReadMessageAsync(stream);
        Assert.Equal('Z', ready!.Value.Type);

        var (columns, rows) = await RunQueryAsync(stream, "SELECT tablename FROM pg_catalog.pg_tables WHERE schemaname = 'public'");
        Assert.Equal(new[] { "tablename" }, columns);
        Assert.Single(rows);
    }

    [Theory]
    [InlineData("SET extra_float_digits = 3")]
    [InlineData("SET application_name = 'psql'")]
    [InlineData("RESET ALL")]
    [InlineData("begin")]
    [InlineData("commit")]
    public async Task SessionStatementReturnsWithoutEffect(string sql)
    {
        var stream = await ConnectAsync();
        await SendQueryAsync(stream, sql);

        var reply = await ReadMessageAsync(stream);
        Assert.Equal('C', reply!.Value.Type);
        Assert.Equal('Z', (await ReadMessageAsync(stream))!.Value.Type);
    }

    [Theory]
    [InlineData("SELECT table_name FROM information_schema.tables")]
    [InlineData("SELECT relname FROM pg_catalog.pg_class WHERE relkind = 'r'")]
    [InlineData("SELECT tablename FROM pg_catalog.pg_tables WHERE schemaname = 'public'")]
    public async Task CatalogFindsTable(string sql)
    {
        var stream = await ConnectAsync();
        var (_, rows) = await RunQueryAsync(stream, sql);
        Assert.Equal("Orders", Assert.Single(Assert.Single(rows)));
    }

    [Fact]
    public async Task ColumnQueryReturnsFields()
    {
        var stream = await ConnectAsync();
        var (_, rows) = await RunQueryAsync(stream,
            "SELECT column_name FROM information_schema.columns WHERE table_name = 'Orders' ORDER BY ordinal_position");
        Assert.Equal(new[] { "_created_at", "_updated_at", "_id" }, rows.Select(r => r[0]));
    }

    [Theory]
    [InlineData("SELECT * FROM pg_stat_activity")]
    [InlineData("SELECT * FROM pg_catalog.pg_largeobject")]
    public async Task UnknownCatalogIsEmpty(string sql)
    {
        var stream = await ConnectAsync();
        var (columns, rows) = await RunQueryAsync(stream, sql);
        Assert.Single(columns);
        Assert.Empty(rows);
    }

    [Theory]
    [InlineData("SELECT version()", "version", "PostgreSQL 15.0 (Baseport)")]
    [InlineData("SELECT current_schema()", "current_schema", "public")]
    [InlineData("SELECT current_database()", "current_database", "baseport")]
    public async Task IdentityQueryMatchesPostgres(string sql, string column, string value)
    {
        var stream = await ConnectAsync();
        var (columns, rows) = await RunQueryAsync(stream, sql);
        Assert.Equal(column, Assert.Single(columns));
        Assert.Equal(value, Assert.Single(Assert.Single(rows)));
    }

    [Theory]
    [InlineData("SHOW search_path", "search_path", "public")]
    [InlineData("SHOW TRANSACTION ISOLATION LEVEL", "transaction_isolation", "read committed")]
    [InlineData("SHOW nonsense_setting", "nonsense_setting", "")]
    public async Task ShowStatementReturnsValue(string sql, string column, string value)
    {
        var stream = await ConnectAsync();
        var (columns, rows) = await RunQueryAsync(stream, sql);
        Assert.Equal(column, Assert.Single(columns));
        Assert.Equal(value, Assert.Single(Assert.Single(rows)));
    }

    [Fact]
    public async Task UnpublishedTableIsHidden()
    {
        await SeedTableAsync("Drafts", apiEnabled: false, readRule: "");

        var stream = await ConnectAsync();
        var (_, rows) = await RunQueryAsync(stream, "SELECT tablename FROM pg_catalog.pg_tables WHERE schemaname = 'public'");
        Assert.DoesNotContain("Drafts", rows.Select(r => r[0]));

        await SendQueryAsync(stream, "SELECT * FROM \"Drafts\"");
        Assert.Equal('E', (await ReadMessageAsync(stream))!.Value.Type);
    }

    [Fact]
    public async Task ReadRuleFiltersRows()
    {
        var tableId = await SeedTableAsync("Tickets", apiEnabled: true, readRule: "_ROW_.owner = _USER_.id", "owner", "subject");
        await SeedRecordAsync(tableId, $$"""{"owner":"{{_accountId}}","subject":"mine"}""");
        await SeedRecordAsync(tableId, """{"owner":"somebody-else","subject":"theirs"}""");

        var stream = await ConnectAsync();
        var (_, rows) = await RunQueryAsync(stream, "SELECT subject FROM \"Tickets\" ORDER BY subject");
        Assert.Equal("mine", Assert.Single(Assert.Single(rows)));
    }

    [Fact]
    public async Task OversizedMessageClosesConnection()
    {
        var stream = await _wire.OpenAsync();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, (1 << 20) + 5);
        await stream.WriteAsync(header, TestContext.Current.CancellationToken);

        using var wait = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        wait.CancelAfter(TimeSpan.FromSeconds(2));
        Assert.Equal(0, await stream.ReadAsync(new byte[1], wait.Token));
    }

    [Fact]
    public async Task RevokedTokenIsRefused()
    {
        var stream = await ConnectAsync();
        await UpdateAccountAsync(a => a.ApiEnabled = false);

        await SendQueryAsync(stream, "SELECT 1");
        Assert.Equal('E', (await ReadMessageAsync(stream))!.Value.Type);
    }

    [Fact]
    public async Task TableWithoutGetIsHidden()
    {
        var tableId = await SeedTableAsync("Inbox", apiEnabled: true, readRule: "");
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Tables.SingleAsync(t => t.Id == tableId, TestContext.Current.CancellationToken)).ApiMethods = "POST";
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var stream = await ConnectAsync();
        var (_, rows) = await RunQueryAsync(stream, "SELECT tablename FROM pg_catalog.pg_tables WHERE schemaname = 'public'");
        Assert.Equal(new[] { "Orders" }, rows.Select(r => r[0]));
    }

    [Fact]
    public async Task KeyWithoutGetListsNoTables()
    {
        await UpdateAccountAsync(a => a.ApiTokenMethods = "POST");

        var stream = await ConnectAsync();
        var (_, rows) = await RunQueryAsync(stream, "SELECT tablename FROM pg_catalog.pg_tables WHERE schemaname = 'public'");
        Assert.Empty(rows);
    }

    [Fact]
    public async Task WirePragmaIsRefused()
    {
        var stream = await ConnectAsync();
        await SendQueryAsync(stream, "PRAGMA locking_mode = EXCLUSIVE");
        Assert.Equal('E', (await ReadMessageAsync(stream))!.Value.Type);
    }

    private async Task UpdateAccountAsync(Action<UserAccount> change)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        change(await db.UserAccounts.SingleAsync(a => a.Id == _accountId, TestContext.Current.CancellationToken));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "Lindenlaan 47")]
    public async Task SensitiveColumnFollowsTheAccountPermission(bool allowed, string? expected)
    {
        var tableId = await SeedTableAsync("People", apiEnabled: true, readRule: "", "street");
        await SeedRecordAsync(tableId, """{"street":"Lindenlaan 47"}""");
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Fields.Where(f => f.TableId == tableId).ExecuteUpdateAsync(f => f.SetProperty(x => x.IsSensitive, true), TestContext.Current.CancellationToken);
            await db.UserAccounts.Where(a => a.Id == _accountId).ExecuteUpdateAsync(a => a.SetProperty(x => x.CanReadSensitive, allowed), TestContext.Current.CancellationToken);
        }

        var stream = await ConnectAsync();
        var (_, rows) = await RunQueryAsync(stream, "SELECT street FROM \"People\"");

        Assert.Equal(expected, Assert.Single(Assert.Single(rows)));
    }

    private async Task<string> SeedTableAsync(string name, bool apiEnabled, string readRule, params string[] fields)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = Ids.NewShortId(12);
        db.Tables.Add(new TableDefinition { Id = id, Name = name, ApiEnabled = apiEnabled, ApiName = name.ToLowerInvariant(), ReadRule = readRule });
        foreach (var (field, position) in fields.Select((f, i) => (f, i)))
            db.Fields.Add(new FieldDefinition { Id = Ids.NewShortId(12), TableId = id, Name = field, Position = position });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task SeedRecordAsync(string tableId, string json)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Records.Add(new Record { Id = Ids.NewShortId(12), TableId = tableId, JsonData = json, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    private async Task<Stream> ConnectAsync()
    {
        var stream = await _wire.OpenAsync();
        await SendStartupAsync(stream);
        Assert.Equal('R', (await ReadMessageAsync(stream))!.Value.Type);

        await SendPasswordAsync(stream, Token);
        Assert.Equal('R', (await ReadMessageAsync(stream))!.Value.Type);
        while (true)
        {
            var msg = (await ReadMessageAsync(stream))!.Value;
            if (msg.Type == 'Z') break;
        }
        return stream;
    }

    private static async Task<(List<string> Columns, List<List<string?>> Rows)> RunQueryAsync(Stream stream, string sql)
    {
        await SendQueryAsync(stream, sql);

        var rowDesc = (await ReadMessageAsync(stream))!.Value;
        Assert.Equal('T', rowDesc.Type);
        var i = 0;
        var count = ReadI16(rowDesc.Payload, ref i);
        var columns = new List<string>();
        for (var c = 0; c < count; c++)
        {
            columns.Add(ReadCString(rowDesc.Payload, ref i));
            i += 4 + 2 + 4 + 2 + 4 + 2;
        }

        var rows = new List<List<string?>>();
        while (true)
        {
            var msg = (await ReadMessageAsync(stream))!.Value;
            if (msg.Type == 'C')
            {
                Assert.Equal('Z', (await ReadMessageAsync(stream))!.Value.Type);
                break;
            }
            Assert.Equal('D', msg.Type);
            var j = 0;
            var fieldCount = ReadI16(msg.Payload, ref j);
            var row = new List<string?>();
            for (var f = 0; f < fieldCount; f++)
            {
                var len = BinaryPrimitives.ReadInt32BigEndian(msg.Payload.AsSpan(j, 4));
                j += 4;
                if (len < 0) { row.Add(null); continue; }
                row.Add(Encoding.UTF8.GetString(msg.Payload, j, len));
                j += len;
            }
            rows.Add(row);
        }
        return (columns, rows);
    }

    private static async Task SendStartupAsync(Stream stream)
    {
        using var ms = new MemoryStream();
        WriteI32(ms, 0);
        WriteI32(ms, 196608);
        WriteCString(ms, "user"); WriteCString(ms, "wire-test");
        WriteCString(ms, "database"); WriteCString(ms, "baseport");
        ms.WriteByte(0);
        var bytes = ms.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(0, 4), bytes.Length);
        await stream.WriteAsync(bytes);
    }

    private static Task SendPasswordAsync(Stream stream, string password)
    {
        using var ms = new MemoryStream();
        WriteCString(ms, password);
        return WriteMessageAsync(stream, (byte)'p', ms.ToArray());
    }

    private static Task SendQueryAsync(Stream stream, string sql)
    {
        using var ms = new MemoryStream();
        WriteCString(ms, sql);
        return WriteMessageAsync(stream, (byte)'Q', ms.ToArray());
    }

    private static async Task WriteMessageAsync(Stream stream, byte type, byte[] payload)
    {
        var header = new byte[5];
        header[0] = type;
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1), payload.Length + 4);
        await stream.WriteAsync(header);
        await stream.WriteAsync(payload);
    }

    private static async Task<(char Type, byte[] Payload)?> ReadMessageAsync(Stream stream)
    {
        var typeBuf = await ReadExactAsync(stream, 1);
        if (typeBuf is null) return null;
        var lenBuf = await ReadExactAsync(stream, 4);
        if (lenBuf is null) return null;
        var length = BinaryPrimitives.ReadInt32BigEndian(lenBuf);
        var payload = await ReadExactAsync(stream, length - 4) ?? Array.Empty<byte>();
        return ((char)typeBuf[0], payload);
    }

    private static async Task<byte[]?> ReadExactAsync(Stream stream, int count)
    {
        if (count <= 0) return Array.Empty<byte>();
        var buf = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var read = await stream.ReadAsync(buf.AsMemory(offset, count - offset));
            if (read == 0) return null;
            offset += read;
        }
        return buf;
    }

    private static void WriteCString(MemoryStream ms, string s)
    {
        ms.Write(Encoding.UTF8.GetBytes(s));
        ms.WriteByte(0);
    }

    private static void WriteI32(MemoryStream ms, int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, value);
        ms.Write(buf);
    }

    private static string ReadCString(byte[] buf, ref int i)
    {
        var start = i;
        while (buf[i] != 0) i++;
        var s = Encoding.UTF8.GetString(buf, start, i - start);
        i++;
        return s;
    }

    private static short ReadI16(byte[] buf, ref int i)
    {
        var v = BinaryPrimitives.ReadInt16BigEndian(buf.AsSpan(i, 2));
        i += 2;
        return v;
    }
}
