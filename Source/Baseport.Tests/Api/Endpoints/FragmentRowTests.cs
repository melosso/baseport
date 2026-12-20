using Xunit;

namespace Baseport.Tests;

public sealed class FragmentRowTests : FormTestHost
{
    private const string RecordsFragment = "/api/_admin/fragments/records/{tableId}";
    private const string LogsFragment = "/api/_admin/fragments/logs";

    private async Task<string> RecordRowsAsync(string json, params FieldDefinition[] fields)
    {
        await using var db = TestDb.Open(Connection);
        var table = new TableDefinition { Id = Ids.NewShortId(12), Name = "Orders", Fields = [.. fields] };
        db.Tables.Add(table);
        db.Records.Add(new Record { Id = Ids.NewShortId(12), TableId = table.Id, JsonData = json });
        await db.SaveChangesAsync(Ct);
        var response = await SendAsync("GET", RecordsFragment, table.Id);
        AssertStatus(200, response);
        return response.Body!.GetValue<string>();
    }

    private static FieldDefinition Field(string name, string type, string options = "") =>
        new() { Id = Ids.NewShortId(12), Name = name, DataType = type, OptionsJson = options };

    [Fact]
    public async Task SelectChipKeepsTheColorOfItsOption()
    {
        var rows = await RecordRowsAsync("""{"Status":"shipped"}""", Field("Status", "select", """["open","shipped"]"""));

        Assert.Contains("badge-orange\">shipped<", rows);
    }

    [Fact]
    public async Task UnknownOptionHasNoColor()
    {
        var rows = await RecordRowsAsync("""{"Status":"lost"}""", Field("Status", "select", """["open"]"""));

        Assert.Contains("class=\"badge\">lost<", rows);
    }

    [Theory]
    [InlineData("select", """["open"]""")]
    [InlineData("reference", "")]
    [InlineData("text", "")]
    [InlineData("number", "")]
    public async Task RecordValuesAreEscaped(string type, string options)
    {
        var rows = await RecordRowsAsync("""{"Value":"\"><img src=x>"}""", Field("Value", type, options));

        Assert.DoesNotContain("<img", rows);
    }

    [Fact]
    public async Task LongTextKeepsItsFullValueInTheTitle()
    {
        var text = new string('x', 120) + "\"><b>";
        var json = System.Text.Json.JsonSerializer.Serialize(new { Notes = text });

        var rows = await RecordRowsAsync(json, Field("Notes", "longtext"));

        Assert.Contains($"title=\"{Html.Text(text)}\"", rows);
        Assert.DoesNotContain("<b>", rows);
    }

    [Fact]
    public async Task PasswordHashIsNotShown()
    {
        var rows = await RecordRowsAsync("""{"Secret":"hash-value"}""", Field("Secret", "password"));

        Assert.DoesNotContain("hash-value", rows);
    }

    [Fact]
    public async Task TimestampsUseTheApplicationTimeZone()
    {
        await using (var db = TestDb.Open(Connection))
        {
            db.AppSettings.Add(new AppSettings { TimeZone = "Asia/Tokyo" });
            db.AuditLogs.Add(new AuditLog { Method = "POST", Path = "/api/x", Status = 500, CreatedAt = new DateTime(2026, 1, 1, 20, 0, 0, DateTimeKind.Utc) });
            await db.SaveChangesAsync(Ct);
        }

        var rows = (await SendAsync("GET", LogsFragment)).Body!.GetValue<string>();

        Assert.Contains("2026-01-02 05:00:00", rows);
        Assert.Contains("status-bad", rows);
    }
}
