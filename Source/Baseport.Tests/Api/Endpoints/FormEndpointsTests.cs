using Xunit;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Baseport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Baseport.Tests;

public class FormEndpointsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly IDataProtectionProvider _protection = new EphemeralDataProtectionProvider();

    public FormEndpointsTests()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        _db = TestDb.Open(_connection);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private TableDefinition Seed(string name, params FieldDefinition[] fields)
    {
        var table = new TableDefinition { Id = Ids.NewShortId(12), Name = name, Fields = fields.ToList() };
        _db.Tables.Add(table);
        _db.SaveChanges();
        RecordIndexes.SyncAsync(_db, table).GetAwaiter().GetResult();
        return table;
    }

    private (TableDefinition Header, TableDefinition Lines) SeedHeaderAndLines()
    {
        var header = Seed("Orders", new FieldDefinition { Id = Ids.NewShortId(12), Name = "Reference", DataType = "text" });
        var lines = Seed("OrderLines",
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "OrderId", DataType = "reference", OptionsJson = $$"""{"tableId":"{{header.Id}}"}""" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Sku", DataType = "text" });
        return (header, lines);
    }

    private static FormConfig Form(string tableId, string layoutJson) => new()
    {
        Id = Ids.NewShortId(12),
        TableId = tableId,
        Kind = FormKinds.Form,
        Actions = FormActions.Submit,
        Title = "Order form",
        LayoutJson = layoutJson,
        ConfigJson = "{}",
        IsPublished = true
    };

    [Fact]
    public async Task ResolvesBlockWithBackReference()
    {
        var (header, lines) = SeedHeaderAndLines();
        var form = Form(header.Id, $$"""{"rows":[{"t":"child_table","table":"{{lines.Id}}","refField":"OrderId","columns":["Sku"]}]}""");

        var (child, childFields, block) = await FormEndpoints.ChildTableBlockAsync(_db, header, FormPlan.Read(form.LayoutJson)!.ChildFor(lines.Id), TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.NotNull(block);
        Assert.Equal("OrderId", block!.RefField.Name);
        Assert.Equal(new[] { "Sku" }, block.Columns);
        Assert.Equal(2, childFields.Count);
    }

    [Fact]
    public async Task RefusesUnnamedChildTable()
    {
        var (header, lines) = SeedHeaderAndLines();
        var form = Form(header.Id, "{\"rows\":[]}");

        var (_, _, block) = await FormEndpoints.ChildTableBlockAsync(_db, header, FormPlan.Read(form.LayoutJson)!.ChildFor(lines.Id), TestContext.Current.CancellationToken);

        Assert.Null(block);
    }

    [Fact]
    public async Task RefusesFieldWithoutBackReference()
    {
        var (header, lines) = SeedHeaderAndLines();

        var form = Form(header.Id, $$"""{"rows":[{"t":"child_table","table":"{{lines.Id}}","refField":"Sku"}]}""");

        var (_, _, block) = await FormEndpoints.ChildTableBlockAsync(_db, header, FormPlan.Read(form.LayoutJson)!.ChildFor(lines.Id), TestContext.Current.CancellationToken);

        Assert.Null(block);
    }

    [Fact]
    public async Task DefaultColumnsSkipReference()
    {
        var (header, lines) = SeedHeaderAndLines();

        var form = Form(header.Id, $$"""{"rows":[{"t":"child_table","table":"{{lines.Id}}","refField":"OrderId"}]}""");

        var (_, childFields, block) = await FormEndpoints.ChildTableBlockAsync(_db, header, FormPlan.Read(form.LayoutJson)!.ChildFor(lines.Id), TestContext.Current.CancellationToken);
        var visible = FormEndpoints.VisibleChildColumns(childFields, block!);

        Assert.DoesNotContain(visible, f => f.Name == "OrderId");
        Assert.Contains(visible, f => f.Name == "Sku");
    }

    [Fact]
    public void ChildTableIdsFindsEveryTable()
    {
        var layout = """{"rows":[{"t":"child_table","table":"tbl_a"},{"t":"row"},{"t":"child_table","table":"tbl_b"}]}""";
        Assert.Equal(new[] { "tbl_a", "tbl_b" }, FormPlan.Read(layout)!.Children.Select(c => c.TableId));
    }

    [Fact]
    public void ChildTableIdsEmptyForBadLayout()
    {
        Assert.Empty(FormPlan.Read("[]")!.Children);
        Assert.Null(FormPlan.Read("not json"));
    }

    private static readonly IReadOnlyList<RouteEndpoint> Routes = ApiContractTests.Endpoints();

    private async Task<(int Status, JsonNode? Body)> RequestAsync(FormConfig form, string route,
        HttpContent? content = null, string? fieldName = null, string? childId = null, string? parentId = null, string? proof = null, string? q = null)
    {
        var method = content is null ? "GET" : "POST";
        var endpoint = Routes.Single(e => e.RoutePattern.RawText == "/api/forms/{fpid}/" + route
            && e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));
        await using var services = new ServiceCollection().AddLogging().AddSingleton(_db).AddSingleton(_protection).AddHttpClient().BuildServiceProvider();
        var ctx = new DefaultHttpContext { RequestServices = services };
        ctx.Request.Method = method;
        ctx.Request.RouteValues["fpid"] = form.Id;
        if (fieldName != null) ctx.Request.RouteValues["fieldName"] = fieldName;
        if (childId != null) ctx.Request.RouteValues["childTable"] = childId;
        if (proof != null) ctx.Request.Headers["X-Form-Parent"] = proof;
        if (q != null) ctx.Request.QueryString = new QueryString("?q=" + q);
        if (parentId != null) ctx.Request.QueryString = new QueryString("?refId=" + parentId);
        if (content != null)
        {
            ctx.Request.ContentType = content.Headers.ContentType!.ToString();
            ctx.Request.Body = await content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
            ctx.Request.ContentLength = ctx.Request.Body.Length;
        }
        using var output = new MemoryStream();
        ctx.Response.Body = output;
        await endpoint.RequestDelegate!(ctx);
        return (ctx.Response.StatusCode, output.Length == 0 ? null : JsonNode.Parse(output.ToArray()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubmitAcceptsOnlyLayoutInputsEvenWhenLookupReturnsOtherFields(bool multipart)
    {
        var table = Seed("Cases",
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Subject", DataType = "text" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Status", DataType = "text", DefaultValue = "pending" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Internal", DataType = "text" });
        var form = Form(table.Id, """{"rows":[{"t":"container","rows":[{"t":"row","cols":[{"items":["Subject"]}]}]}]}""");
        form.Actions = "submit,lookup";
        form.ConfigJson = """{"matchFields":["Subject"],"resultFields":["Status"]}""";
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        using HttpContent body = multipart
            ? new MultipartFormDataContent
            {
                { new StringContent("Broken"), "Subject" },
                { new StringContent("approved"), "Status" },
                { new StringContent("private"), "Internal" }
            }
            : new StringContent("""{"Subject":"Broken","Status":"approved","Internal":"private"}""", System.Text.Encoding.UTF8, "application/json");
        var response = await RequestAsync(form, "form", body);
        Assert.Equal(200, response.Status);
        var saved = JsonNode.Parse((await _db.Records.SingleAsync(TestContext.Current.CancellationToken)).JsonData)!;
        Assert.Equal("Broken", (string?)saved["Subject"]);
        Assert.Equal("pending", (string?)saved["Status"]);
        Assert.Null(saved["Internal"]);

        var schema = await RequestAsync(form, "schema");
        var fields = schema.Body!["table"]!["fields"]!.AsArray().Select(f => (string?)f!["name"]).Order();
        Assert.Equal(["Status", "Subject"], fields);
    }

    [Theory]
    [InlineData("US", "external", false)]
    [InlineData("NL", "internal", false)]
    [InlineData("NL", "external", true)]
    public async Task SubmitRespectsBothContainerAndRowConditions(string country, string kind, bool active)
    {
        var table = Seed("Addresses",
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Country", DataType = "text" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Kind", DataType = "text" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Address", DataType = "text" });
        var form = Form(table.Id, """
            {"rows":[
                {"t":"container","showIf":"data.Country === 'NL'","rows":[
                    {"t":"row","showIf":"data.Kind === 'external'","cols":[{"items":["Address"]}]}]},
                {"t":"group","cols":[{"items":["Kind","Country"]}]}
            ]}
            """);
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        using var body = new StringContent($$"""{"Country":"{{country}}","Kind":"{{kind}}","Address":"Canal"}""",
            System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(200, (await RequestAsync(form, "form", body)).Status);
        var saved = JsonNode.Parse((await _db.Records.SingleAsync(TestContext.Current.CancellationToken)).JsonData)!;
        Assert.Equal(active ? "Canal" : null, (string?)saved["Address"]);
    }

    [Theory]
    [InlineData("lookup", """{"matchFields":["Subject"],"resultFields":["Deleted"]}""")]
    [InlineData("list", """{"columns":["Deleted"]}""")]
    [InlineData("list", """{"columns":["Subject"],"filters":[{"field":"Deleted","value":"Public"}]}""")]
    public async Task UnresolvedSelectionDoesNotExpandToEveryColumn(string action, string config)
    {
        var table = Seed("Cases", new FieldDefinition { Id = Ids.NewShortId(12), Name = "Subject", DataType = "text" });
        var form = Form(table.Id, "[]");
        if (action == "list") form.Kind = FormKinds.List;
        else form.Actions = action;
        form.ConfigJson = config;
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(404, (await RequestAsync(form, "schema")).Status);
    }

    [Theory]
    [InlineData("""[["Subject","spacer"]]""")]
    [InlineData("""[{"t":"row","cols":[{"items":["Subject"]}]}]""")]
    [InlineData("""{"rows":[{"t":"line_items","field":"Subject"}]}""")]
    public void ReadsLegacyAndStructuredBindings(string layout) =>
        Assert.Equal(["Subject"], FormPlan.Read(layout)!.Bindings.Keys);

    [Fact]
    public async Task ReferenceSearchRequiresAnEditableBinding()
    {
        var table = Seed("Orders",
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Subject", DataType = "text" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Customer", DataType = "reference" });
        var form = Form(table.Id, """{"rows":[{"t":"group","cols":[{"items":["Subject"]}]}]}""");
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(404, (await RequestAsync(form, "reference/{fieldName}", fieldName: "Customer")).Status);
    }

    [Fact]
    public async Task ChildWriteUsesOnlyBlockColumnsAndServerParent()
    {
        var (header, lines) = SeedHeaderAndLines();
        lines.Fields.Add(new FieldDefinition { Id = Ids.NewShortId(12), Name = "Price", DataType = "number", DefaultValue = "12" });
        var form = Form(header.Id, $$"""{"rows":[{"t":"child_table","table":"{{lines.Id}}","refField":"OrderId","columns":["Sku"]}]}""");
        form.Actions = "submit,lookup";
        form.ConfigJson = """{"matchFields":["Reference"],"resultFields":["Reference"]}""";
        var other = new Record { Id = Ids.NewShortId(12), TableId = header.Id, JsonData = """{"Reference":"Test"}""" };
        _db.Records.Add(other);
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        using var parentBody = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        var created = await RequestAsync(form, "form", parentBody);
        Assert.Equal(200, created.Status);
        var parent = created.Body!["recordId"]!.GetValue<string>();
        var proof = created.Body["childToken"]!.GetValue<string>();
        const string path = "child/{childTable}";
        using var body = new StringContent("""{"Sku":"BLUE","Price":1,"OrderId":"other"}""", System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(404, (await RequestAsync(form, path, body, childId: lines.Id, parentId: parent)).Status);
        Assert.Equal(404, (await RequestAsync(form, path, body, childId: lines.Id, parentId: parent, proof: "bad")).Status);
        Assert.Equal(404, (await RequestAsync(form, path, body, childId: lines.Id, parentId: other.Id, proof: proof)).Status);
        Assert.Equal(404, (await RequestAsync(form, path, childId: lines.Id, parentId: parent, proof: proof)).Status);
        var lookup = await RequestAsync(form, "form", q: "Test");
        var read = lookup.Body!["childToken"]!.GetValue<string>();
        Assert.Equal(200, (await RequestAsync(form, path, childId: lines.Id, parentId: other.Id, proof: read)).Status);
        Assert.Equal(404, (await RequestAsync(form, path, body, childId: lines.Id, parentId: other.Id, proof: read)).Status);
        var response = await RequestAsync(form, path, body, childId: lines.Id, parentId: parent, proof: proof);
        Assert.Equal(200, response.Status);
        var saved = JsonNode.Parse((await _db.Records.SingleAsync(r => r.TableId == lines.Id, TestContext.Current.CancellationToken)).JsonData)!;
        Assert.Equal(parent, (string?)saved["OrderId"]);
        Assert.Equal("BLUE", (string?)saved["Sku"]);
        Assert.Equal(12, (int?)saved["Price"]);

        form.PublishedRevision = Ids.NewShortId(12);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(404, (await RequestAsync(form, path, childId: lines.Id, parentId: other.Id, proof: read)).Status);
    }

    [Fact]
    public async Task SubmitCannotSetProtectedFields()
    {
        var table = Seed("Cases",
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Subject", DataType = "text" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Status", DataType = "text", IsHidden = true, DefaultValue = "pending" },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Owner", DataType = "text", IsReadOnly = true },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Ref", DataType = "systemid" });
        var obj = new System.Text.Json.Nodes.JsonObject
        {
            ["Subject"] = "Broken",
            ["Status"] = "approved",
            ["Owner"] = "mallory",
            ["Ref"] = "chosen"
        };

        FormPlan.KeepInputs(obj, table.Fields.Where(FormPlan.Editable).ToList());
        var outcome = await RecordEngine.PrepareAsync(_db, table, table.Fields.ToList(), obj);

        Assert.False(outcome.HasErrors);
        Assert.Equal("Broken", (string?)obj["Subject"]);
        Assert.Equal("pending", (string?)obj["Status"]);
        Assert.False(obj.ContainsKey("Owner"));
        Assert.NotEqual("chosen", (string?)obj["Ref"]);
    }

    [Fact]
    public void ChildRowsNeedSubmitAction()
    {
        var (header, _) = SeedHeaderAndLines();
        var lookup = Form(header.Id, "[]");
        lookup.Actions = FormActions.Lookup;
        var list = Form(header.Id, "[]");
        list.Kind = FormKinds.List;

        Assert.False(FormMethods.For(lookup).Submit);
        Assert.False(FormMethods.For(list).Submit);
        Assert.True(FormMethods.For(Form(header.Id, "[]")).Submit);
    }

    [Fact]
    public async Task RefusesProxyChildTable()
    {
        var header = Seed("Orders", new FieldDefinition { Id = Ids.NewShortId(12), Name = "Reference", DataType = "text" });
        var proxyLines = new TableDefinition { Id = Ids.NewShortId(12), Name = "RemoteLines", IsProxy = true, ProxyUrl = "https://example.com/lines" };
        _db.Tables.Add(proxyLines);
        _db.SaveChanges();
        var form = Form(header.Id, $$"""{"rows":[{"t":"child_table","table":"{{proxyLines.Id}}","refField":"OrderId"}]}""");

        var (child, _, block) = await FormEndpoints.ChildTableBlockAsync(_db, header, FormPlan.Read(form.LayoutJson)!.ChildFor(proxyLines.Id), TestContext.Current.CancellationToken);

        Assert.Null(child);
        Assert.Null(block);
    }

    private TableDefinition SeedCustomer()
    {
        var customers = Seed("Customers",
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Name", DataType = "text", Position = 0 },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Code", DataType = "text", IsIdentifier = true, Position = 1 },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Note", DataType = "text", IsHidden = true, Position = 2 },
            new FieldDefinition { Id = Ids.NewShortId(12), Name = "Pin", DataType = "password", Position = 3 });
        _db.Records.Add(new Record
        {
            Id = Ids.NewShortId(12),
            TableId = customers.Id,
            CreatedAt = DateTime.UtcNow,
            JsonData = """{"Note":"internal-only","Pin":"hunter2","Name":"Acme","Code":"AC-1"}"""
        });
        _db.SaveChanges();
        return customers;
    }

    [Theory]
    [InlineData("internal-only")]
    [InlineData("hunter2")]
    [InlineData("\"")]
    public async Task ReferenceSearchSkipsHiddenFields(string q)
    {
        var customers = SeedCustomer();

        Assert.Empty(await FormEndpoints.ReferenceRowsAsync(_db, customers.Id, q, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReferenceSearchAndSubmittedIdsRespectTargetReadRules()
    {
        var customers = SeedCustomer();
        customers.ReadRule = "_USER_.id IS NOT NULL";
        var orders = Seed("Orders", new FieldDefinition
        {
            Id = Ids.NewShortId(12), Name = "Customer", DataType = "reference",
            OptionsJson = $$"""{"tableId":"{{customers.Id}}"}"""
        });
        var form = Form(orders.Id, """{"rows":[{"t":"row","cols":[{"items":["Customer"]}]}]}""");
        _db.FormConfigs.Add(form);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var existing = await _db.Records.SingleAsync(TestContext.Current.CancellationToken);

        var results = await RequestAsync(form, "reference/{fieldName}", fieldName: "Customer", q: "AC-1");
        Assert.Empty(results.Body!["rows"]!.AsArray());
        using var body = new StringContent($$"""{"Customer":"{{existing.Id}}"}""", System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(400, (await RequestAsync(form, "form", body)).Status);
        Assert.False(await _db.Records.AnyAsync(r => r.TableId == orders.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReferenceRowUsesIdentifier()
    {
        var customers = SeedCustomer();

        var row = Assert.Single(await FormEndpoints.ReferenceRowsAsync(_db, customers.Id, "AC-1", TestContext.Current.CancellationToken));

        Assert.Equal("AC-1", row.Label);
    }
}
