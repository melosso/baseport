using Xunit;
using Baseport;
using Microsoft.Data.Sqlite;

namespace Baseport.Tests;

public class WireIsolationTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"baseport-wire-{Guid.NewGuid():N}.db");
    private readonly AppDbContext _db;

    public WireIsolationTests()
    {
        _db = TestDb.Open($"Data Source={_path}");
        _db.Database.EnsureCreated();

        var hidden = new TableDefinition { Id = Ids.NewShortId(12), Name = "Payroll" };
        var published = new TableDefinition { Id = Ids.NewShortId(12), Name = "Notes", ApiEnabled = true, ApiName = "notes" };
        _db.Tables.AddRange(hidden, published);
        _db.Fields.Add(new FieldDefinition { Id = Ids.NewShortId(12), TableId = hidden.Id, Name = "Salary", DataType = "number" });
        _db.Records.Add(new Record { Id = Ids.NewShortId(12), TableId = hidden.Id, JsonData = """{"Salary":1}""", CreatedAt = DateTime.UtcNow });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Database.EnsureDeleted();
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task WireCannotReadAdminView()
    {
        var admin = await SqlEngine.ReadAsync(_db, "SELECT COUNT(*) FROM \"Payroll\"", WireCatalog.Views, restrict: false, ct: TestContext.Current.CancellationToken);
        Assert.Null(admin.Error);

        var wire = await SqlEngine.ReadAsync(_db, "SELECT * FROM temp.\"Payroll\"", conn => WireCatalog.Apply(conn, WireDialect.Postgres, null), ct: TestContext.Current.CancellationToken);

        Assert.NotNull(wire.Error);
        Assert.Empty(wire.Rows);
    }

    [Theory]
    [InlineData("WITH v AS (SELECT * FROM _settings) SELECT * FROM v")]
    [InlineData("WITH v AS (SELECT * FROM main.\"_users\") SELECT * FROM v")]
    [InlineData("WITH Notes AS (SELECT * FROM [_RECORDS]) SELECT * FROM Notes")]
    [InlineData("SELECT * FROM (WITH v AS (SELECT sql FROM sqlite_master) SELECT * FROM v)")]
    [InlineData("WITH v AS (SELECT sql FROM main.sqlite_schema) SELECT * FROM v")]
    public async Task NamedSubqueryCannotReadStoredTables(string sql)
    {
        foreach (var dialect in new[] { WireDialect.Postgres, WireDialect.Tds })
        {
            var result = await SqlEngine.ReadAsync(_db, sql, conn => WireCatalog.Apply(conn, dialect, null), ct: TestContext.Current.CancellationToken);

            Assert.NotNull(result.Error);
            Assert.Empty(result.Rows);
        }
    }

    [Fact]
    public async Task NamedSubqueryReadsPublishedTable()
    {
        var notes = _db.Tables.Single(t => t.Name == "Notes");
        _db.Records.Add(new Record { Id = Ids.NewShortId(12), TableId = notes.Id, JsonData = "{}", CreatedAt = DateTime.UtcNow });
        _db.SaveChanges();

        var result = await SqlEngine.ReadAsync(_db, "WITH v AS (SELECT _id FROM Notes) SELECT * FROM v",
            conn => WireCatalog.Apply(conn, WireDialect.Postgres, null), ct: TestContext.Current.CancellationToken);

        Assert.Null(result.Error);
        Assert.Single(result.Rows);
    }
}
