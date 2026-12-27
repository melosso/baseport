using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class RelatedFormTests : FormTestHost
{
    private const string Rows = "assetRowsA01";

    private string _jane = "", _requests = "", _assets = "", _child = "", _release = "", _parent = "";

    private static FieldDefinition Field(string name, string type = "text", bool required = false, string options = "") =>
        new() { Id = Ids.NewShortId(12), Name = name, DataType = type, IsRequired = required, OptionsJson = options };

    private static JsonObject Row(params string[] names) => new()
    {
        ["id"] = Ids.NewShortId(12),
        ["t"] = "row",
        ["cols"] = new JsonArray(new JsonObject { ["t"] = "col", ["w"] = 12, ["items"] = new JsonArray([.. names.Select(n => (JsonNode)n)]) })
    };

    private static JsonObject AssetLayout()
    {
        var note = Row("Note");
        note["showIf"] = "data.Kind == 'Other'";
        return new()
        {
            ["rows"] = new JsonArray(Row("Tag"), Row("Kind"), note),
            ["fieldSettings"] = new JsonObject
            {
                ["Tag"] = new JsonObject { ["label"] = "Asset tag" },
                ["Note"] = new JsonObject { ["required"] = true }
            }
        };
    }

    private async Task<(string Id, Response Draft)> DraftAsync(string table, string title, JsonObject layout, JsonObject config, string distribution = "standalone", string actions = "submit")
    {
        var created = await SendAsync("POST", DraftsRoute, body: new JsonObject
        {
            ["tableId"] = table,
            ["title"] = title,
            ["document"] = new JsonObject
            {
                ["version"] = 1,
                ["title"] = title,
                ["description"] = "",
                ["actions"] = new JsonArray([.. actions.Split(',').Select(a => (JsonNode)a)]),
                ["isReadOnly"] = false,
                ["layout"] = layout,
                ["config"] = config,
                ["distribution"] = distribution
            }
        });
        AssertStatus(201, created);
        return (created.Id, created);
    }

    private Task<(string Id, Response Draft)> ChildDraftAsync(JsonObject? layout = null, string distribution = "apps") =>
        DraftAsync(_assets, "Affected asset", layout ?? AssetLayout(), new JsonObject { ["audience"] = "authenticated", ["parentField"] = "Request" }, distribution);

    private JsonObject ParentLayout(int? min = null, int? max = null, string? release = null)
    {
        var block = new JsonObject { ["id"] = Rows, ["t"] = "child_table", ["form"] = _child, ["release"] = release ?? _release };
        if (min != null) block["min"] = min;
        if (max != null) block["max"] = max;
        return new() { ["rows"] = new JsonArray(Row("Subject"), block) };
    }

    private Task<(string Id, Response Draft)> ParentDraftAsync(JsonObject layout, string title = "Ticket", string audience = "authenticated") => DraftAsync(_requests, title, layout,
        new JsonObject { ["audience"] = audience, ["ownerField"] = "Owner" }, actions: "submit,view,update");

    private async Task SeedAsync(int? min = null, int? max = null)
    {
        await using (var db = TestDb.Open(Connection))
        {
            _jane = await SignInAsync(db);
            var requests = new TableDefinition { Id = Ids.NewShortId(12), Name = "Requests", Fields = [Field("Subject", required: true), Field("Owner")] };
            var assets = new TableDefinition
            {
                Id = Ids.NewShortId(12),
                Name = "RequestAssets",
                Fields = [Field("Request", "reference", true, $$"""{"tableId":"{{requests.Id}}"}"""), Field("Tag", required: true), Field("Kind", "select", options: """["Laptop","Other"]"""), Field("Note")]
            };
            db.Tables.AddRange(requests, assets);
            await db.SaveChangesAsync(Ct);
            await RecordIndexes.SyncAsync(db, assets);
            (_requests, _assets) = (requests.Id, assets.Id);
        }
        (_child, var child) = await ChildDraftAsync();
        Assert.Empty(child.Diagnostics);
        AssertStatus(200, await PublishAsync(_child, child.Tag));
        _release = await LatestAsync(_child);
        (_parent, var parent) = await ParentDraftAsync(ParentLayout(min, max));
        Assert.Empty(parent.Diagnostics);
        AssertStatus(200, await PublishAsync(_parent, parent.Tag));
    }

    private async Task<string> LatestAsync(string form)
    {
        await using var db = TestDb.Open(Connection);
        return await db.FormReleases.Where(r => r.FormId == form).OrderByDescending(r => r.Version).Select(r => r.Id).FirstAsync(Ct);
    }

    private static JsonObject Asset(string tag, string kind = "Laptop", string? note = null)
    {
        var row = new JsonObject { ["Tag"] = tag, ["Kind"] = kind };
        if (note != null) row["Note"] = note;
        return row;
    }

    private async Task<Response> TicketAsync(string? retry = null, params JsonNode[] rows)
    {
        var schema = await GetSchemaAsync(_parent, _jane);
        return await SendAsync("POST", SubmissionsRoute, _parent, token: _jane, retry: retry ?? Guid.NewGuid().ToString(),
            body: SubmissionBody((string?)schema.Body?["form"]?["publishedRevision"] ?? "", new JsonObject { ["Subject"] = "Broken" }, new JsonObject { [Rows] = new JsonArray(rows) }));
    }

    private async Task<int> CountAsync(string table)
    {
        await using var db = TestDb.Open(Connection);
        return await db.Records.CountAsync(r => r.TableId == table, Ct);
    }

    [Fact]
    public async Task SubmissionSavesParentAndRowsOnce()
    {
        await SeedAsync();
        var retry = Guid.NewGuid().ToString();

        var first = await TicketAsync(retry, Asset("LT-1"), Asset("X-2", "Other", "Dock"));
        var second = await TicketAsync(retry, Asset("LT-1"), Asset("X-2", "Other", "Dock"));

        AssertStatus(200, first);
        AssertStatus(200, second);
        Assert.Equal(first.RecordId, second.RecordId);
        Assert.Equal(1, await CountAsync(_requests));
        Assert.Equal(2, await CountAsync(_assets));
    }

    [Fact]
    public async Task InvalidRowLeavesNothing()
    {
        await SeedAsync();

        var refused = await TicketAsync(null, Asset("LT-1"), Asset("X-2", "Other"));

        AssertStatus(422, refused);
        Assert.Equal(Rows, (string?)refused.Body!["componentId"]);
        Assert.Equal(1, (int)refused.Body["rowIndex"]!);
        Assert.Equal("Note", (string?)refused.Body["invalid"]![0]);
        Assert.Equal(0, await CountAsync(_requests));
        Assert.Equal(0, await CountAsync(_assets));
    }

    [Fact]
    public async Task ConditionsApplyPerRow()
    {
        await SeedAsync();

        AssertStatus(422, await TicketAsync(null, Asset("LT-1"), Asset("X-2", "Other")));
        AssertStatus(200, await TicketAsync(null, Asset("LT-1", note: "hidden"), Asset("X-2", "Other", "Dock")));

        await using var db = TestDb.Open(Connection);
        var stored = await db.Records.Where(r => r.TableId == _assets).Select(r => r.JsonData).ToListAsync(Ct);
        Assert.DoesNotContain(stored, json => json.Contains("hidden"));
    }

    [Theory]
    [InlineData(1, 1, 0, 422)]
    [InlineData(1, 1, 1, 200)]
    [InlineData(1, 1, 2, 422)]
    [InlineData(0, 2, 0, 200)]
    [InlineData(0, 2, 3, 422)]
    public async Task RowCountIsLimited(int min, int max, int rows, int status)
    {
        await SeedAsync(min, max);

        AssertStatus(status, await TicketAsync(null, [.. Enumerable.Range(0, rows).Select(i => (JsonNode)Asset("LT-" + i))]));
    }

    [Fact]
    public async Task EditKeepsRowLimit()
    {
        await SeedAsync(1, 2);
        var created = await TicketAsync(null, Asset("LT-1"));
        var viewed = await SendAsync("GET", RecordRoute, _parent, record: created.RecordId, token: _jane);
        var row = (string)viewed.Body!["children"]![Rows]![0]!["id"]!;
        Task<Response> EditAsync(params JsonNode[] operations) => SendAsync("PATCH", RecordRoute, _parent, record: created.RecordId, token: _jane, tag: viewed.Tag,
            retry: Guid.NewGuid().ToString(), body: SubmissionBody(viewed.Revision, new JsonObject(), new JsonObject { [Rows] = new JsonArray(operations) }));

        AssertStatus(422, await EditAsync(new JsonObject { ["op"] = "remove", ["id"] = row }));
        AssertStatus(422, await EditAsync(new JsonObject { ["op"] = "change", ["id"] = row, ["values"] = new JsonObject { ["Kind"] = "Other" } }));
        AssertStatus(200, await EditAsync(new JsonObject { ["op"] = "change", ["id"] = row, ["values"] = new JsonObject { ["Kind"] = "Other", ["Note"] = "Dock" } }));
    }

    [Fact]
    public async Task EditRefusesHiddenRowField()
    {
        await SeedAsync();
        var created = await TicketAsync(null, Asset("LT-1"));
        var viewed = await SendAsync("GET", RecordRoute, _parent, record: created.RecordId, token: _jane);
        var row = (string)viewed.Body!["children"]![Rows]![0]!["id"]!;

        AssertStatus(403, await SendAsync("PATCH", RecordRoute, _parent, record: created.RecordId, token: _jane, tag: viewed.Tag, retry: Guid.NewGuid().ToString(),
            body: SubmissionBody(viewed.Revision, new JsonObject(), new JsonObject
            {
                [Rows] = new JsonArray(new JsonObject { ["op"] = "change", ["id"] = row, ["values"] = new JsonObject { ["Note"] = "forged" } })
            })));
    }

    [Fact]
    public async Task ParentKeepsPinnedVersion()
    {
        await SeedAsync();
        var draft = await GetDraftAsync(_child);
        var document = draft.Document;
        document["layout"]!["fieldSettings"]!["Tag"]!["label"] = "Serial number";
        var saved = await SaveDraftAsync(_child, document, draft.Tag);
        AssertStatus(200, await PublishAsync(_child, saved.Tag));

        Assert.Contains("Asset tag", (await GetSchemaAsync(_parent, _jane)).Body!.ToString());
        var parent = await GetDraftAsync(_parent);
        var next = parent.Document;
        next["layout"]!["rows"]![1]!["release"] = await LatestAsync(_child);
        var upgraded = await SaveDraftAsync(_parent, next, parent.Tag);
        Assert.Contains("related forms", upgraded.Changes);
        AssertStatus(200, await PublishAsync(_parent, upgraded.Tag));

        Assert.Contains("Serial number", (await GetSchemaAsync(_parent, _jane)).Body!.ToString());
    }

    [Fact]
    public async Task WithdrawalClosesEveryParent()
    {
        await SeedAsync();
        var (other, draft) = await ParentDraftAsync(ParentLayout(), "Equipment");
        AssertStatus(200, await PublishAsync(other, draft.Tag));
        var child = await GetDraftAsync(_child);
        Assert.Equal(["Equipment", "Ticket"], child.Body!["forms"]!.AsArray().Select(f => (string)f!));

        AssertStatus(200, await UnpublishAsync(_child, child.Tag));
        AssertStatus(404, await GetSchemaAsync(_parent, _jane));
        AssertStatus(404, await GetSchemaAsync(other, _jane));
        AssertStatus(200, await PublishAsync(_child, (await GetDraftAsync(_child)).Tag));

        AssertStatus(404, await GetSchemaAsync(_parent, _jane));
    }

    [Fact]
    public async Task VisitorSchemaHidesPins()
    {
        await SeedAsync();

        var schema = (await GetSchemaAsync(_parent, _jane)).Body!.ToString();

        Assert.DoesNotContain(_child, schema);
        Assert.DoesNotContain(_release, schema);
    }

    [Fact]
    public async Task RelatedFormHasNoLink()
    {
        await SeedAsync();

        AssertStatus(404, await GetSchemaAsync(_child, _jane));
        var (_, draft) = await ChildDraftAsync(distribution: "standalone");

        Assert.Contains(draft.Diagnostics, d => (string?)d!["code"] == "related.invalid");
    }

    [Theory]
    [InlineData("button")]
    [InlineData("parent")]
    [InlineData("step")]
    public async Task RelatedFormRefusesOwnNavigation(string change)
    {
        await SeedAsync();
        var layout = AssetLayout();
        var rows = layout["rows"]!.AsArray();
        if (change == "button") rows.Add(new JsonObject { ["id"] = Ids.NewShortId(12), ["t"] = "button", ["label"] = "Save", ["action"] = "submit" });
        else if (change == "parent") rows.Add(Row("Request"));
        else rows[0]!["step"] = new JsonObject { ["id"] = Ids.NewShortId(12), ["title"] = "One" };

        var (_, draft) = await ChildDraftAsync(layout);

        Assert.Contains(draft.Diagnostics, d => (string?)d!["code"] == "related.invalid");
    }

    [Fact]
    public async Task PublicParentRefusesRelatedForm()
    {
        await SeedAsync();

        var (_, draft) = await DraftAsync(_requests, "Public", ParentLayout(), new JsonObject { ["audience"] = "public" });

        Assert.Contains(draft.Diagnostics, d => (string?)d!["code"] == "subform.audience");
    }

    [Fact]
    public async Task ParentOfAnotherTableRefusesRelatedForm()
    {
        await SeedAsync();

        var (_, draft) = await DraftAsync(_assets, "Nested", new JsonObject { ["rows"] = new JsonArray(Row("Tag"), ParentLayout()["rows"]![1]!.DeepClone()) },
            new JsonObject { ["audience"] = "authenticated" });

        Assert.Contains(draft.Diagnostics, d => (string?)d!["code"] == "subform.unavailable");
    }

    [Fact]
    public async Task SchemaChangeIsRefusedWhileParentIsLive()
    {
        await SeedAsync();
        string field;
        await using (var db = TestDb.Open(Connection))
            field = await db.Tables.Where(t => t.Id == _assets).SelectMany(t => t.Fields).Where(f => f.Name == "Tag").Select(f => f.Id).SingleAsync(Ct);

        AssertStatus(409, await SendAsync("DELETE", FieldRoute, _assets, field: field));
    }
}
