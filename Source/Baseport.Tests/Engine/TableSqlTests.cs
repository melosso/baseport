using Microsoft.Data.Sqlite;
using Xunit;

namespace Baseport.Tests;

public sealed class TableSqlTests
{
    private static FieldDefinition Field(string name, string type, int position, Action<FieldDefinition>? configure = null)
    {
        var field = new FieldDefinition { Id = Ids.NewShortId(12), Name = name, DataType = type, Position = position };
        configure?.Invoke(field);
        return field;
    }

    private static readonly TableDefinition Orders = new()
    {
        Id = "orders",
        Name = "Orders",
        Fields =
        [
            Field("Total", "currency", 3, f => { f.Min = 0; f.Max = 99.5; f.DefaultValue = "7.5"; }),
            Field("Ref", "text", 1, f => { f.IsRequired = f.IsUnique = true; f.Max = 20; }),
            Field("Status", "select", 2, f => { f.OptionsJson = """["open","it's done"]"""; f.DefaultValue = "it's done"; }),
            Field("Paid", "boolean", 4, f => f.DefaultValue = "true"),
            Field("Customer", "reference", 5, f => f.OptionsJson = """{"tableId":"customers"}"""),
            Field("Code", "systemid", 6)
        ]
    };

    private static readonly Dictionary<string, string> Names = new() { ["customers"] = "My \"Customers\"" };

    [Fact]
    public void ColumnsListTypesAndRules()
    {
        var columns = TableSql.Columns(Orders, Names);

        Assert.Equal(["Ref", "Status", "Total", "Paid", "Customer", "Code", "_created_at", "_updated_at", "_id"], columns.Select(c => c.Name));
        Assert.Equal(["TEXT", "TEXT", "REAL", "INTEGER", "TEXT", "TEXT", "TEXT", "TEXT", "TEXT"], columns.Select(c => c.Type));
        Assert.Equal(["Not null", "Unique", "Max: 20 characters"], columns[0].Rules);
        Assert.Equal(["Default: 7.5", "Min: 0", "Max: 99.5"], columns[2].Rules);
        Assert.Equal(["References My \"Customers\""], columns[4].Rules);
        Assert.Equal(["Computed"], columns[5].Rules);
    }

    [Fact]
    public void StatementRunsInSqlite()
    {
        using var connection = new SqliteConnection("Filename=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE \"My \"\"Customers\"\"\" (\"_id\" TEXT PRIMARY KEY); " + TableSql.Create(Orders.Name, TableSql.Columns(Orders, Names)) +
            """; INSERT INTO "Orders" ("_id", "Ref", "_created_at", "_updated_at") VALUES ('1', 'A', '', ''); SELECT "Status" || "Total" || "Paid" FROM "Orders";""";

        Assert.Equal("it's done7.51", command.ExecuteScalar());
    }
}
