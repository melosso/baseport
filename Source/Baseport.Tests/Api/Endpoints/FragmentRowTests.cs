using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

public sealed class FragmentRowTests : FormTestHost
{
    private const string RecordsFragment = "/api/_admin/fragments/records/{tableId}";
    private const string IndexesFragment = "/api/_admin/fragments/indexes/{tableId}";
    private const string SchemaFragment = "/api/_admin/fragments/schema/{tableId}";
    private const string ActionsFragment = "/api/_admin/fragments/actions";
    private const string LogsFragment = "/api/_admin/fragments/logs";
    private const string SqlFragment = "/api/_admin/fragments/sql";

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
    public async Task IndexRowsEscapeFieldNames()
    {
        var field = Field("<img src=x>", "text");
        await using var db = TestDb.Open(Connection);
        var table = new TableDefinition { Id = Ids.NewShortId(12), Name = "Orders", Fields = [field] };
        db.Tables.Add(table);
        await db.SaveChangesAsync(Ct);
        await RecordIndexes.SyncAsync(db, table);

        var response = await SendAsync("GET", IndexesFragment, table.Id);

        AssertStatus(200, response);
        var rows = response.Body!.GetValue<string>();
        Assert.Contains($"ix_g_{field.Id}", rows);
        Assert.DoesNotContain("<img", rows);
    }

    [Fact]
    public async Task IndexesOfUnknownTableAreNotFound() =>
        AssertStatus(404, await SendAsync("GET", IndexesFragment, "missing"));

    [Fact]
    public async Task SchemaShowsColumnsAndEscapesNames()
    {
        await using var db = TestDb.Open(Connection);
        var table = new TableDefinition { Id = Ids.NewShortId(12), Name = "Orders<b>", Fields = [Field("<img src=x>", "text")] };
        db.Tables.Add(table);
        await db.SaveChangesAsync(Ct);

        var response = await SendAsync("GET", SchemaFragment, table.Id);

        AssertStatus(200, response);
        var html = response.Body!.GetValue<string>();
        Assert.Contains("CREATE TABLE &quot;Orders&lt;b&gt;&quot;", html);
        Assert.DoesNotContain("<img", html);
        AssertStatus(404, await SendAsync("GET", SchemaFragment, "missing"));
    }

    [Fact]
    public async Task ActionRowsAreFilteredByTable()
    {
        await using var db = TestDb.Open(Connection);
        var orders = new TableDefinition { Id = Ids.NewShortId(12), Name = "Orders" };
        var customers = new TableDefinition { Id = Ids.NewShortId(12), Name = "Customers" };
        db.Tables.AddRange(orders, customers);
        db.Actions.AddRange(
            new ActionDef { Id = Ids.NewShortId(12), TableId = orders.Id, Name = "Send <b>invoice" },
            new ActionDef { Id = Ids.NewShortId(12), TableId = customers.Id, Name = "Welcome" });
        await db.SaveChangesAsync(Ct);

        var filtered = (await SendAsync("GET", ActionsFragment, query: $"?tableId={orders.Id}")).Body!.GetValue<string>();
        var all = (await SendAsync("GET", ActionsFragment)).Body!.GetValue<string>();

        Assert.Contains("Send &lt;b&gt;invoice", filtered);
        Assert.DoesNotContain("Welcome", filtered);
        Assert.DoesNotContain(">Orders<", filtered);
        Assert.Contains("Welcome", all);
        Assert.Contains(">Orders<", all);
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

    [Fact]
    public async Task HiddenFieldIsShownToAdmins()
    {
        var field = Field("Status", "text");
        field.IsHidden = true;

        Assert.Contains(">New<", await RecordRowsAsync("""{"Status":"New"}""", field));
    }

    [Fact]
    public async Task AttachmentCellLinksToTheAdminDownload()
    {
        const string path = "/api/forms/form12345678/attachments/file12345678";
        await RecordRowsAsync($$"""{"Photo":"{{path}}"}""", Field("Photo", "file"));
        await using var db = TestDb.Open(Connection);
        var record = await db.Records.SingleAsync(r => r.JsonData.Contains(path), Ct);
        db.FormAttachments.Add(new FormAttachment { Id = "file12345678", RecordId = record.Id, FormId = "form12345678", FieldId = "f", Name = "a<b.png" });
        await db.SaveChangesAsync(Ct);

        var response = await SendAsync("GET", RecordsFragment, record.TableId);

        Assert.Contains("href=\"/api/_admin/attachments/file12345678\" download>a&lt;b.png</a>", response.Body!.GetValue<string>());
    }

    [Theory]
    [InlineData("https://evil.example/uploads/a.png", "href=\"/uploads/a.png\"")]
    [InlineData("javascript:alert(1)//uploads/a.png", "href=\"/uploads/a.png\"")]
    [InlineData("https://evil.example/a.png", "<td>https://evil.example/a.png</td>")]
    public async Task FileCellLinksToThisOriginOnly(string value, string expected)
    {
        var rows = await RecordRowsAsync($$"""{"Photo":"{{value}}"}""", Field("Photo", "file"));

        Assert.Contains(expected, rows);
        Assert.DoesNotContain("href=\"http", rows);
        Assert.DoesNotContain("href=\"javascript", rows);
    }

    [Fact]
    public async Task SqlFragmentRunsTheEditedTextOfASavedQuery()
    {
        var query = new SavedQuery { Id = Ids.NewShortId(12), Name = "Report", Sql = "SELECT 1 AS SavedColumn" };
        await using (var db = TestDb.Open(Connection))
        {
            db.SavedQueries.Add(query);
            await db.SaveChangesAsync(Ct);
        }

        var response = await SendAsync("POST", SqlFragment, null, new JsonObject { ["sql"] = "SELECT 2 AS EditedColumn", ["queryId"] = query.Id });

        AssertStatus(200, response);
        var rows = response.Body!.GetValue<string>();
        Assert.Contains("EditedColumn", rows);
        Assert.DoesNotContain("SavedColumn", rows);
        await using var check = TestDb.Open(Connection);
        var stored = await check.SavedQueries.SingleAsync(Ct);
        Assert.Equal("SELECT 1 AS SavedColumn", stored.Sql);
        Assert.NotNull(stored.LastExecutedAt);
    }
}
