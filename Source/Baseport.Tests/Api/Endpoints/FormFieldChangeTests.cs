using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

public sealed class FormFieldChangeTests : FormTestHost
{
    private async Task<string> FieldIdAsync(string tableId, string name)
    {
        await using var db = TestDb.Open(Connection);
        return await db.Fields.Where(f => f.TableId == tableId && f.Name == name).Select(f => f.Id).SingleAsync(Ct);
    }

    private async Task<Response> RenameAsync(string tableId, string from, string to) =>
        await SendAsync("PATCH", FieldRoute, tableId, new JsonObject { ["name"] = to }, field: await FieldIdAsync(tableId, from));

    private async Task<Response> DeleteAsync(string tableId, string name) =>
        await SendAsync("DELETE", FieldRoute, tableId, field: await FieldIdAsync(tableId, name));

    private async Task AddFieldsAsync(params FieldDefinition[] fields)
    {
        await using var db = TestDb.Open(Connection);
        db.Fields.AddRange(fields);
        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task RenameKeepsDraftPublishable()
    {
        var draft = await CreateDraftAsync();

        AssertStatus(200, await RenameAsync(ContactsId, "Subject", "Topic"));

        var renamed = await GetDraftAsync(draft.Id);
        Assert.Empty(renamed.Diagnostics);
        Assert.DoesNotContain("Subject", renamed.Document.ToJsonString());
        AssertStatus(412, await SaveDraftAsync(draft.Id, draft.Document, draft.Tag));
        AssertStatus(200, await PublishAsync(draft.Id, renamed.Tag));
        AssertStatus(200, await SubmitAsync(draft.Id, new JsonObject { ["Topic"] = "Hello" }));
    }

    [Fact]
    public async Task RenameKeepsUnpublishedFormPublishable()
    {
        var id = await CreatePublishedFormAsync(audience: "public");
        var live = await GetDraftAsync(id);
        AssertStatus(409, await RenameAsync(ContactsId, "Subject", "Topic"));
        AssertStatus(200, await UnpublishAsync(id, live.Tag));

        AssertStatus(200, await RenameAsync(ContactsId, "Subject", "Topic"));

        var renamed = await GetDraftAsync(id);
        Assert.Empty(renamed.Diagnostics);
        AssertStatus(200, await PublishAsync(id, renamed.Tag));
    }

    [Fact]
    public async Task RenameUpdatesEveryPlaceInAForm()
    {
        await using var db = TestDb.Open(Connection);
        var form = new FormConfig
        {
            Id = Ids.NewShortId(12),
            TableId = ContactsId,
            Title = "Places",
            IsPublished = false,
            LayoutJson = """
                {"rows":[
                  {"t":"row","showIf":"data.Subject == 'Subject'","cols":[{"t":"col","items":["Subject","Other"]}]},
                  {"t":"line_items","field":"Subject"},
                  {"t":"button_bar","buttons":[{"t":"button","hrefExpr":"'/x/' + data.Subject"}]}],
                 "fieldSettings":{"Subject":{"label":"Subject"}}}
                """,
            ConfigJson = """
                {"ownerField":"Subject","statusField":"Subject","parentField":"Subject","sortField":"Subject","matchFields":["Subject"],"resultFields":["Subject"],
                 "columns":["Subject"],"searchFields":["Subject"],"filters":[{"field":"Subject","value":"Subject"}],"renderers":{"Subject":"data.Subject"},
                 "actions":[{"label":"Subject","hrefExpr":"data.Subject"}],"onSuccessRedirect":"'/y/' + data.Subject","submitLabel":"Subject"}
                """
        };
        db.FormConfigs.Add(form);
        await db.SaveChangesAsync(Ct);

        AssertStatus(200, await RenameAsync(ContactsId, "Subject", "Topic"));

        await db.Entry(form).ReloadAsync(Ct);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            {"rows":[
              {"t":"row","showIf":"data.Topic == 'Subject'","cols":[{"t":"col","items":["Topic","Other"]}]},
              {"t":"line_items","field":"Topic"},
              {"t":"button_bar","buttons":[{"t":"button","hrefExpr":"'/x/' + data.Topic"}]}],
             "fieldSettings":{"Topic":{"label":"Subject"}}}
            """), JsonNode.Parse(form.LayoutJson)), form.LayoutJson);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            {"ownerField":"Topic","statusField":"Topic","parentField":"Topic","sortField":"Topic","matchFields":["Topic"],"resultFields":["Topic"],
             "columns":["Topic"],"searchFields":["Topic"],"filters":[{"field":"Topic","value":"Subject"}],"renderers":{"Topic":"data.Topic"},
             "actions":[{"label":"Subject","hrefExpr":"data.Topic"}],"onSuccessRedirect":"'/y/' + data.Topic","submitLabel":"Subject"}
            """), JsonNode.Parse(form.ConfigJson)), form.ConfigJson);
    }

    [Fact]
    public async Task RenameUpdatesRelatedTables()
    {
        await using var db = TestDb.Open(Connection);
        var products = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Products",
            Fields = [new() { Id = Ids.NewShortId(12), Name = "Price", DataType = "currency" }, new() { Id = Ids.NewShortId(12), Name = "Name" }]
        };
        var lines = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Lines",
            Fields = [ReferenceField("Parent", ContactsId), ReferenceField("Product", products.Id), new() { Id = Ids.NewShortId(12), Name = "Qty", DataType = "number" }]
        };
        db.Tables.AddRange(products, lines);
        db.Fields.Add(ReferenceField("Favorite", products.Id, ContactsId));
        var form = new FormConfig
        {
            Id = Ids.NewShortId(12),
            TableId = ContactsId,
            Title = "Order",
            IsPublished = false,
            LayoutJson = $$"""
                {"rows":[{"t":"child_table","id":"orderLines01","table":"{{lines.Id}}","refField":"Parent","columns":["Product","Qty"]}],
                 "fieldSettings":{"Favorite":{"referenceLabel":"Name"} } }
                """,
            ConfigJson = """{"pricing":{"component":"orderLines01","product":"Product","quantity":"Qty","price":"Price","currency":"EUR","total":"Subject"}}"""
        };
        db.FormConfigs.Add(form);
        await db.SaveChangesAsync(Ct);

        foreach (var (table, from, to) in new[] { (products.Id, "Price", "Cost"), (products.Id, "Name", "Title"), (lines.Id, "Product", "Item"), (lines.Id, "Parent", "Order"), (lines.Id, "Qty", "Count") })
            AssertStatus(200, await RenameAsync(table, from, to));

        await db.Entry(form).ReloadAsync(Ct);
        var layout = JsonNode.Parse(form.LayoutJson)!;
        Assert.Equal("Order", (string?)layout["rows"]![0]!["refField"]);
        Assert.Equal("""["Item","Count"]""", layout["rows"]![0]!["columns"]!.ToJsonString());
        Assert.Equal("Title", (string?)layout["fieldSettings"]!["Favorite"]!["referenceLabel"]);
        var pricing = JsonNode.Parse(form.ConfigJson)!["pricing"]!;
        Assert.Equal(("Item", "Count", "Cost", "Subject"), ((string?)pricing["product"], (string?)pricing["quantity"], (string?)pricing["price"], (string?)pricing["total"]));
    }

    [Fact]
    public async Task RenameLeavesOtherTablesAlone()
    {
        await using var db = TestDb.Open(Connection);
        var other = new TableDefinition { Id = Ids.NewShortId(12), Name = "Other", Fields = [new() { Id = Ids.NewShortId(12), Name = "Subject" }] };
        db.Tables.Add(other);
        await db.SaveChangesAsync(Ct);
        var draft = await CreateDraftAsync();

        AssertStatus(200, await RenameAsync(other.Id, "Subject", "Topic"));

        var after = await GetDraftAsync(draft.Id);
        Assert.Equal(draft.Tag, after.Tag);
        Assert.Contains("\"Subject\"", after.Document.ToJsonString());
    }

    [Fact]
    public async Task DeleteIsRefusedWhileDraftUsesField()
    {
        await AddFieldsAsync(new FieldDefinition { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Unused" });
        var draft = await CreateDraftAsync();
        var document = draft.Document;
        var rows = document["layout"]!["rows"]!.AsArray();
        foreach (var row in rows.Where(r => r!.ToJsonString().Contains("\"Unused\"", StringComparison.Ordinal)).ToArray()) rows.Remove(row);
        var saved = await SaveDraftAsync(draft.Id, document, draft.Tag);
        AssertStatus(200, saved);

        var refused = await DeleteAsync(ContactsId, "Subject");
        AssertStatus(409, refused);
        Assert.Contains("Contact us", refused.Body!.ToJsonString());
        AssertStatus(200, await DeleteAsync(ContactsId, "Unused"));

        AssertStatus(200, await SendAsync("DELETE", FormRoute, draft.Id, tag: saved.Tag, query: "?confirm=true"));
        AssertStatus(200, await DeleteAsync(ContactsId, "Subject"));
    }
}
