using Xunit;
using System.Text.Json.Nodes;
using Baseport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Baseport.Tests;

public class ListFilterTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly TableDefinition _table;
    private readonly List<FieldDefinition> _fields;

    public ListFilterTests()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        _db = TestDb.Open(_connection);
        _db.Database.EnsureCreated();

        _fields = new List<FieldDefinition>
        {
            new() { Id = Ids.NewShortId(12), Name = "OrderNo", DataType = "text" },
            new() { Id = Ids.NewShortId(12), Name = "Status", DataType = "select" },
            new() { Id = Ids.NewShortId(12), Name = "Total", DataType = "number" }
        };
        _table = new TableDefinition { Id = Ids.NewShortId(12), Name = "Orders", Fields = _fields };
        _db.Tables.Add(_table);
        _db.SaveChanges();
        RecordIndexes.SyncAsync(_db, _table).GetAwaiter().GetResult();

        Add("A-1", "open", 10);
        Add("A-2", "open", 250);
        Add("A-3", "closed", 30);
        Add("A-4", "shipped", 40);
        _db.SaveChanges();
    }

    private void Add(string no, string status, int total) =>
        _db.Records.Add(new Record
        {
            TableId = _table.Id,
            Id = Ids.NewShortId(12),
            JsonData = $$"""{"OrderNo":"{{no}}","Status":"{{status}}","Total":{{total}}}""",
            CreatedAt = DateTime.UtcNow
        });

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private IReadOnlyList<QueryEngine.Filter> Filters(string json) =>
        QueryEngine.ParseFilters(_fields, JsonNode.Parse(json));

    private Task<QueryEngine.ListPage> List(string? search, IReadOnlyList<QueryEngine.Filter> filters) =>
        QueryEngine.ListAsync(_db, _table, Array.Empty<FieldDefinition>(), null, true, search, 1, 50, filters);

    [Fact]
    public async Task EqualityFilterReturnsMatchingRows()
    {
        var page = await List(null, Filters("""[{"field":"Status","op":"eq","value":"open"}]"""));
        Assert.Equal(2, page.Total);
    }

    [Fact]
    public async Task NotEqualFilterExcludesMatchingRows()
    {
        var page = await List(null, Filters("""[{"field":"Status","op":"ne","value":"open"}]"""));
        Assert.Equal(2, page.Total);
    }

    [Fact]
    public async Task NumericFilterComparesNumbers()
    {

        var page = await List(null, Filters("""[{"field":"Total","op":"gt","value":"100"}]"""));
        Assert.Equal(1, page.Total);
    }

    [Fact]
    public async Task ContainsFilterMatchesSubstring()
    {
        var page = await List(null, Filters("""[{"field":"OrderNo","op":"contains","value":"A-"}]"""));
        Assert.Equal(4, page.Total);
    }

    [Fact]
    public async Task FiltersAndSearchCombine()
    {
        var page = await List("A-2", Filters("""[{"field":"Status","op":"eq","value":"open"}]"""));
        Assert.Equal(1, page.Total);
    }

    [Fact]
    public async Task SearchWorksWithoutFilters()
    {
        var page = await List("closed", Array.Empty<QueryEngine.Filter>());
        Assert.Equal(1, page.Total);
    }

    [Theory]
    [InlineData("Status", "eq", "open", 2)]
    [InlineData("Status", "ne", "open", 2)]
    [InlineData("Total", "gt", "100", 1)]
    [InlineData("Total", "lt", "35", 2)]
    [InlineData("OrderNo", "contains", "A-", 4)]
    public void ProxyListAppliesFilters(string field, string op, string value, int expected)
    {

        var records = new[]
        {
            """{"OrderNo":"A-1","Status":"open","Total":10}""",
            """{"OrderNo":"A-2","Status":"open","Total":250}""",
            """{"OrderNo":"A-3","Status":"closed","Total":30}""",
            """{"OrderNo":"A-4","Status":"shipped","Total":40}"""
        }.Select(j => (JsonObject)JsonNode.Parse(j)!).ToList();

        var filter = QueryEngine.ParseFilters(_fields, JsonNode.Parse(
            $$"""[{"field":"{{field}}","op":"{{op}}","value":"{{value}}"}]"""))[0];

        var matched = records.Count(r => ProxyQuery.MatchesFilter(r[filter.Field.Name], filter));
        Assert.Equal(expected, matched);
    }

    [Fact]
    public void FilterOnDeletedFieldIsIgnored()
    {
        var parsed = Filters("""[{"field":"Ghost","op":"eq","value":"x"},{"field":"Status","op":"eq","value":"open"}]""");
        Assert.Single(parsed);
        Assert.Equal("Status", parsed[0].Field.Name);
    }

    [Fact]
    public void UnknownOperatorIsTreatedAsEquality()
    {
        var parsed = Filters("""[{"field":"Status","op":"; DROP TABLE","value":"open"}]""");
        Assert.Equal("eq", parsed[0].Operator);
    }

    [Theory]
    [InlineData("date", "gt", "2026-03-01", 1)]
    [InlineData("date", "lt", "2026-03-01", 2)]
    [InlineData("datetime", "gt", "2026-01-10T00:30:00+01:00", 2)]
    public async Task RangeFilterComparesDates(string type, string op, string value, int expected)
    {
        var due = new FieldDefinition { Id = Ids.NewShortId(12), TableId = _table.Id, Name = "Due", DataType = type };
        _db.Fields.Add(due);
        var rows = new[] { "2026-01-10", "2026-06-10", "2025-12-31", "" }.Select(d => $$"""{"Due":"{{d}}"}""").ToList();
        foreach (var json in rows)
            _db.Records.Add(new Record { Id = Ids.NewShortId(12), TableId = _table.Id, JsonData = json, CreatedAt = DateTime.UtcNow });
        _db.SaveChanges();
        await RecordIndexes.SyncAsync(_db, _table);
        var filter = new QueryEngine.Filter(due, op, value);

        Assert.Equal(expected, (await List(null, [filter])).Total);
        Assert.Equal(expected, rows.Count(r => ProxyQuery.MatchesFilter(JsonNode.Parse(r)!["Due"], filter)));
    }

    [Theory]
    [InlineData("50%", 1)]
    [InlineData("A_", 1)]
    [InlineData("a\\b", 1)]
    [InlineData("50", 2)]
    public async Task ContainsReadsWildcardsAsText(string value, int expected)
    {
        foreach (var note in new[] { "50% off", "500", "A_1", "a\\b" })
            _db.Records.Add(new Record
            {
                Id = Ids.NewShortId(12),
                TableId = _table.Id,
                JsonData = new JsonObject { ["Status"] = note }.ToJsonString(),
                CreatedAt = DateTime.UtcNow
            });
        _db.SaveChanges();

        Assert.Equal(expected, (await List(null, [new(_fields[1], "contains", value)])).Total);
    }
}
