using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class FormLayoutTests : FormTestHost
{
    [Theory]
    [InlineData("Yes", true)]
    [InlineData("No", false)]
    public async Task ExpressionValidationEvaluatesSampleValues(string choice, bool visible)
    {
        var result = await SendAsync("POST", "/api/_admin/validate-expression", body: new JsonObject
        {
            ["expression"] = "data.Choice == 'Yes'",
            ["fieldNames"] = new JsonArray("Choice"),
            ["sample"] = new JsonObject { ["Choice"] = choice }
        });
        Assert.Equal(visible, (bool?)result.Body!["visible"]);
    }

    [Fact]
    public async Task PublishedFormExcludesUnselectedTableFields()
    {
        await using var db = TestDb.Open(Connection);
        db.Fields.AddRange(
            new FieldDefinition { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Status", Position = 1, DefaultValue = "Pending" },
            new FieldDefinition { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Details", Position = 2 });
        await db.SaveChangesAsync(Ct);

        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var document = draft.Document;
        var rows = document["layout"]!["rows"]!.AsArray();
        Assert.Equal(["Subject", "Status", "Details"], rows.Select(r => (string)r!["cols"]![0]!["items"]![0]!));

        rows.RemoveAt(1);
        rows[0]!["t"] = "group";
        rows[0]!["title"] = "Contact";
        rows[1]!["showIf"] = "data.Subject === \"Other\"";
        document["layout"]!["fieldSettings"] = JsonNode.Parse("""{"Subject":{"defaultValue":"General"}}""");
        var preview = await PreviewAsync(id, document);
        AssertStatus(200, preview);

        var saved = await SaveDraftAsync(id, document, draft.Tag);
        var published = await PublishAsync(id, saved.Tag);
        AssertStatus(200, published);

        db.Fields.Add(new() { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Later" });
        await db.SaveChangesAsync(Ct);

        document["title"] = "Next draft";
        AssertStatus(200, await SaveDraftAsync(id, document, published.Tag));

        var live = await GetSchemaAsync(id);
        Assert.True(JsonNode.DeepEquals(preview.Body!["table"], live.Body!["table"]));
        Assert.DoesNotContain("Next draft", live.Body!.ToString());
        Assert.DoesNotContain("Status", live.Body!.ToString());
        Assert.DoesNotContain("Later", live.Body!.ToString());

        var values = new JsonObject { ["Status"] = "Forged", ["Later"] = "Unexpected", ["Details"] = "Hidden" };
        AssertStatus(200, await SubmitAsync(id, values));

        var record = JsonNode.Parse((await db.Records.SingleAsync(Ct)).JsonData)!;
        Assert.Equal("General", (string?)record["Subject"]);
        Assert.Equal("Pending", (string?)record["Status"]);
        Assert.Null(record["Details"]);
        Assert.Null(record["Later"]);
    }

    [Fact]
    public async Task StepsKeepIdsAndSubmitValidatesEveryStep()
    {
        await using var db = TestDb.Open(Connection);
        db.Fields.Add(new() { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Reason", Position = 1 });
        await db.SaveChangesAsync(Ct);

        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var document = draft.Document;
        var rows = document["layout"]!["rows"]!;
        rows[0]!["step"] = new JsonObject { ["title"] = "Request" };
        rows[1]!["step"] = new JsonObject { ["title"] = "More information" };
        rows[1]!["showIf"] = "data.Subject === 'Other'";
        document["layout"]!["fieldSettings"] = JsonNode.Parse("""{"Reason":{"required":true}}""");
        var saved = await SaveDraftAsync(id, document, draft.Tag);
        document = saved.Document;
        var step = document["layout"]!["rows"]![1]!["step"]!;
        var stepId = (string?)step["id"];
        Assert.Equal(12, stepId?.Length);

        step["title"] = "Details";
        var renamed = await SaveDraftAsync(id, document, saved.Tag);
        AssertStatus(200, await PublishAsync(id, renamed.Tag));

        var live = await GetSchemaAsync(id);
        var layout = JsonNode.Parse((string)live.Body!["form"]!["layoutJson"]!)!;
        Assert.True(JsonNode.DeepEquals(step, layout["rows"]![1]!["step"]));
        AssertStatus(400, await SubmitAsync(id, new JsonObject { ["Subject"] = "Other" }));
        Assert.Empty(db.Records);
        AssertStatus(200, await SubmitAsync(id, new JsonObject { ["Subject"] = "Order", ["Reason"] = "Ignored" }));
        Assert.DoesNotContain("Ignored", (await db.Records.SingleAsync(Ct)).JsonData);
    }

    [Fact]
    public async Task SubmitValidatesVisibleLineItemsAndDiscardsHiddenOnes()
    {
        await using var db = TestDb.Open(Connection);
        db.Fields.Add(new()
        {
            Id = Ids.NewShortId(12),
            TableId = ContactsId,
            Name = "Items",
            Position = 1,
            DataType = "array",
            Max = 1,
            OptionsJson = """{"fields":[{"name":"Quantity","dataType":"number","isRequired":true}]}"""
        });
        await db.SaveChangesAsync(Ct);

        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var document = draft.Document;
        document["layout"]!["rows"]![1] = JsonNode.Parse("""
            {"t":"line_items","step":{"title":"Items"},"field":"Items","showIf":"data.Subject === 'Order'"}
            """);
        var saved = await SaveDraftAsync(id, document, draft.Tag);
        AssertStatus(200, await PublishAsync(id, saved.Tag));

        Task<Response> Send(string subject, string lines) => SubmitAsync(id,
            new JsonObject { ["Subject"] = subject, ["Items"] = JsonNode.Parse(lines) });

        const string extra = """[{"Quantity":1},{"Quantity":2}]""";
        AssertStatus(400, await Send("Order", extra));
        AssertStatus(400, await Send("Order", "[{}]"));
        Assert.Empty(db.Records);
        AssertStatus(200, await Send("Question", extra));
        Assert.Null(JsonNode.Parse((await db.Records.SingleAsync(Ct)).JsonData)!["Items"]);
    }

    [Fact]
    public async Task PublishRejectsBlankStepTitleAndDuplicateId()
    {
        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var document = draft.Document;
        var row = document["layout"]!["rows"]![0]!;
        row["step"] = new JsonObject { ["title"] = "  ", ["id"] = row["id"]!.DeepClone() };
        var saved = await SaveDraftAsync(id, document, draft.Tag);
        var issues = saved.Diagnostics.ToJsonString();
        Assert.Contains("step.title", issues);
        Assert.Contains("component.id", issues);
        AssertStatus(422, await PublishAsync(id, saved.Tag));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreviewRejectsNestedOrConditionalStep(bool nested)
    {
        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var document = draft.Document;
        var rows = document["layout"]!["rows"]!;
        rows[0]!["step"] = new JsonObject { ["title"] = "Request" };
        if (nested)
            rows[0] = new JsonObject { ["t"] = "container", ["rows"] = new JsonArray(rows[0]!.DeepClone()) };
        else
            rows[0]!["step"]!["showIf"] = "false";
        var preview = await PreviewAsync(id, document);
        AssertStatus(422, preview);
        Assert.Contains("step.invalid", preview.Body!.ToJsonString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SubmitRequiresVisibleFieldsAndDiscardsHiddenAnswers(bool useSubmissionsRoute)
    {
        await using var db = TestDb.Open(Connection);
        db.Fields.AddRange(
            new FieldDefinition { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Details", Position = 1 },
            new FieldDefinition { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Kind", Position = 2 });
        await db.SaveChangesAsync(Ct);

        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var document = draft.Document;
        var layout = document["layout"]!;
        layout["rows"]![1]!["showIf"] = "data.Kind !== 'Other'";
        layout["rows"]![2]!["showIf"] = "data.Subject === 'Request'";
        layout["fieldSettings"] = JsonNode.Parse("""{"Subject":{"defaultValue":"Request"},"Details":{"required":true}}""");
        var saved = await SaveDraftAsync(id, document, draft.Tag);
        Assert.Empty(saved.Diagnostics);

        var published = await PublishAsync(id, saved.Tag);
        AssertStatus(200, published);

        var revision = (await db.FormConfigs.SingleAsync(Ct)).PublishedRevision;
        Task<Response> Send(JsonObject answers) => useSubmissionsRoute
            ? SendAsync("POST", SubmissionsRoute, id, SubmissionBody(revision, answers))
            : SubmitAsync(id, answers);

        var missing = await Send(new JsonObject { ["Kind"] = "Quote" });
        AssertStatus(useSubmissionsRoute ? 422 : 400, missing);
        Assert.Contains("Details", missing.Body!.ToString());
        Assert.Empty(db.Records);
        Assert.Empty(db.SubmissionReceipts);
        AssertStatus(200, await Send(new JsonObject { ["Kind"] = "Quote", ["Details"] = "Active" }));
        AssertStatus(200, await Send(new JsonObject { ["Subject"] = "Note", ["Kind"] = "Quote", ["Details"] = "Forged" }));
        AssertStatus(200, await Send(new JsonObject { ["Details"] = "Forged" }));

        var records = await db.Records.Select(r => r.JsonData).ToListAsync(Ct);
        Assert.Equal(3, records.Count);
        Assert.Single(records, r => r.Contains("Active"));
        Assert.DoesNotContain(records, r => r.Contains("Forged"));
        Assert.False((await db.Fields.SingleAsync(f => f.Name == "Details", Ct)).IsRequired);
    }

    [Fact]
    public async Task DiagnosticIdentifiesRowOfInvalidField()
    {
        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var document = draft.Document;
        var row = document["layout"]!["rows"]![0]!;
        document["layout"]!["fieldSettings"] = JsonNode.Parse("""{"Subject":{"required":true,"readOnly":true}}""");
        var saved = await SaveDraftAsync(id, document, draft.Tag);
        var issue = saved.Diagnostics[0]!;
        Assert.Equal("layout.fieldSettings.Subject", (string?)issue["path"]);
        Assert.Equal((string?)row["id"], (string?)issue["componentId"]);
    }

    [Fact]
    public async Task FieldSettingsApplyToFormAndKeepTableDefinition()
    {
        await using var db = TestDb.Open(Connection);
        db.Fields.Add(new FieldDefinition { TableId = ContactsId, Id = Ids.NewShortId(12), Name = "Status", DefaultValue = "Pending" });
        await db.SaveChangesAsync(Ct);

        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var document = draft.Document;
        document["layout"]!["fieldSettings"] = JsonNode.Parse("""
            {"Subject":{"label":"Topic","helpText":"What happened?","required":true},
             "Status":{"readOnly":true,"defaultValue":"New"}}
            """);
        var preview = await PreviewAsync(id, document);
        AssertStatus(200, preview);

        var saved = await SaveDraftAsync(id, document, draft.Tag);
        AssertStatus(200, await PublishAsync(id, saved.Tag));

        var live = await GetSchemaAsync(id);
        Assert.True(JsonNode.DeepEquals(preview.Body!["table"], live.Body!["table"]));

        var fields = live.Body!["table"]!["fields"]!.AsArray();
        var subject = fields.Single(f => (string?)f!["name"] == "Subject")!;
        Assert.Equal("Topic", (string?)subject["label"]);
        Assert.Equal("What happened?", (string?)subject["helpText"]);
        Assert.True((bool)subject["isRequired"]!);
        Assert.True((bool)fields.Single(f => (string?)f!["name"] == "Status")!["isReadOnly"]!);
        AssertStatus(400, await SubmitAsync(id, new JsonObject()));

        var data = new JsonObject { ["Subject"] = "Example", ["Status"] = "Forged" };
        AssertStatus(200, await SubmitAsync(id, data));
        Assert.Equal("New", (string?)JsonNode.Parse((await db.Records.SingleAsync(Ct)).JsonData)!["Status"]);

        var original = await db.Fields.AsNoTracking().SingleAsync(f => f.Name == "Status", Ct);
        Assert.Equal("Pending", original.DefaultValue);
        Assert.False(original.IsReadOnly);
    }

    [Theory]
    [InlineData("""{"Internal":{"label":"Hidden"}}""")]
    [InlineData("""{"Subject":{"required":"yes"}}""")]
    [InlineData("""{"Subject":{"required":true,"readOnly":true}}""")]
    [InlineData("""{"Subject":{"isHidden":false}}""")]
    public async Task PublishRejectsInvalidFieldSettings(string json)
    {
        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var document = draft.Document;
        document["layout"]!["fieldSettings"] = JsonNode.Parse(json);
        var saved = await SaveDraftAsync(id, document, draft.Tag);
        AssertStatus(200, saved);
        AssertStatus(422, await PublishAsync(id, saved.Tag));
    }

    [Fact]
    public async Task ReferenceSearchReturnsLabelConfiguredPerField()
    {
        await using var db = TestDb.Open(Connection);
        var target = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Options",
            Fields = [new() { Id = Ids.NewShortId(12), Name = "Name" }, new() { Id = Ids.NewShortId(12), Name = "Code" },
                new() { Id = Ids.NewShortId(12), Name = "Protected", ReadRule = "0" }]
        };
        db.Tables.Add(target);
        db.Records.Add(new Record { TableId = target.Id, Id = Ids.NewShortId(12), JsonData = """{"Name":"Sample name","Code":"Sample code"}""" });
        foreach (var name in new[] { "First", "Second" })
            db.Fields.Add(ReferenceField(name, target.Id, ContactsId));
        await db.SaveChangesAsync(Ct);
        await RecordIndexes.SyncAsync(db, target);

        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var document = draft.Document;
        var settings = document["layout"]!["fieldSettings"] = JsonNode.Parse("""{"First":{"referenceLabel":"Name"},"Second":{"referenceLabel":"Code"}}""");
        var saved = await SaveDraftAsync(id, document, draft.Tag);
        var published = await PublishAsync(id, saved.Tag);
        AssertStatus(200, published);

        async Task<string?> Label(string name) => (string?)(await SendAsync("GET", ReferenceRoute, id,
            field: name, query: "?q=Sample")).Body!["rows"]![0]!["label"];
        Assert.Equal("Sample name", await Label("First"));
        Assert.Equal("Sample code", await Label("Second"));

        settings!["First"]!["referenceLabel"] = "Protected";
        var invalid = await SaveDraftAsync(id, document, published.Tag);
        AssertStatus(422, await PublishAsync(id, invalid.Tag));
        Assert.Equal("Sample name", await Label("First"));
    }

    [Theory]
    [InlineData("list", "", "Sample name")]
    [InlineData("list", "0", null)]
    [InlineData("form", "", "Sample name")]
    [InlineData("form", "0", null)]
    public async Task ReferenceShowsLabelOfReadableRecordOnly(string kind, string readRule, string? expected)
    {
        await using var db = TestDb.Open(Connection);
        var target = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Options",
            ReadRule = readRule,
            Fields = [new() { Id = Ids.NewShortId(12), Name = "Name" }]
        };
        var option = Ids.NewShortId(12);
        db.Tables.Add(target);
        db.Records.Add(new Record { TableId = target.Id, Id = option, JsonData = """{"Name":"Sample name"}""" });
        db.Records.Add(new Record { TableId = ContactsId, Id = Ids.NewShortId(12), JsonData = $$"""{"Subject":"Example","Choice":"{{option}}"}""" });
        db.Fields.Add(ReferenceField("Choice", target.Id, ContactsId));
        await db.SaveChangesAsync(Ct);
        await RecordIndexes.SyncAsync(db, await db.Tables.Include(t => t.Fields).SingleAsync(t => t.Id == ContactsId, Ct));

        var created = await SendAsync("POST", DraftsRoute, body: new JsonObject { ["tableId"] = ContactsId, ["kind"] = kind });
        var document = created.Document;
        if (kind == "form") document["actions"] = new JsonArray("lookup");
        document["config"] = kind == "form"
            ? new JsonObject { ["matchFields"] = new JsonArray("Subject"), ["resultFields"] = new JsonArray("Subject", "Choice") }
            : new JsonObject { ["columns"] = new JsonArray("Subject", "Choice"), ["searchFields"] = new JsonArray("Subject") };
        document["config"]!["audience"] = "public";
        var saved = await SaveDraftAsync(created.Id, document, created.Tag);
        AssertStatus(200, await PublishAsync(created.Id, saved.Tag));

        var result = await SendAsync("GET", kind == "form" ? SubmitRoute : ListRoute, created.Id);

        AssertStatus(200, result);
        Assert.Equal(expected, (string?)result.Body!["labels"]![option]);
    }
}
