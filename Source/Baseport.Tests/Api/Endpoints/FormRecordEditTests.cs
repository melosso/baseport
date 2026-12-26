using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class FormRecordEditTests : FormTestHost
{
    private const string LinesComponent = "orderLines01";

    private sealed record OrderForm(
        UserAccount User,
        string Owner,
        string Colleague,
        string Outsider,
        TableDefinition Lines,
        string Id,
        Response Publication,
        string RecordId);

    private static JsonObject OrderBody(OrderForm order, string parent, string lines = "[]") =>
        SubmissionBody(order.Publication.Revision, JsonNode.Parse(parent), new JsonObject { [LinesComponent] = JsonNode.Parse(lines) });

    private Task<Response> ViewAsync(OrderForm order, string? token) =>
        SendAsync("GET", RecordRoute, order.Id, token: token, record: order.RecordId);

    private Task<Response> EditAsync(OrderForm order, string? token, string? tag, JsonObject body, string? key = null, Func<Task>? beforeRead = null) =>
        SendAsync("PATCH", RecordRoute, order.Id, body, tag, token, record: order.RecordId, retry: key ?? Guid.NewGuid().ToString(), beforeRead: beforeRead);

    private static string FirstLineId(Response view) => (string)view.Body!["children"]![LinesComponent]![0]!["id"]!;

    private static JsonObject ChangeAndAddLines(OrderForm order, string line) => OrderBody(order, """{"Subject":"Edited"}""",
        $$$"""[{"op":"change","id":"{{{line}}}","values":{"Sku":"Y","Qty":2}},{"op":"add","values":{"Sku":"Z"}}]""");

    private async Task<OrderForm> CreateOrderAsync(AppDbContext db)
    {
        var owner = await SignInAsync(db);
        var user = await db.UserAccounts.SingleAsync(Ct);
        async Task<string> SignInWithScope(string scope)
        {
            var account = new UserAccount { Id = Ids.NewShortId(12), Username = Ids.NewShortId(), Scope = scope, Role = user.Role };
            db.UserAccounts.Add(account);
            return (await UserTokens.IssueAsync(db, account, DateTime.UtcNow)).AuthToken;
        }
        var colleague = await SignInWithScope("north");
        var outsider = await SignInWithScope("south");

        var orders = await db.Tables.Include(t => t.Fields).SingleAsync(Ct);
        orders.ScopeField = "Internal";
        orders.UpdateRule = "_USER_.role = 'user'";
        orders.Fields.AddRange([
            new() { Id = Ids.NewShortId(12), Name = "Owner", IsHidden = true },
            new() { Id = Ids.NewShortId(12), Name = "Status", IsHidden = true, DefaultValue = "Pending" },
            new() { Id = Ids.NewShortId(12), Name = "Restricted", ReadRule = "0", WriteRule = "0" }
        ]);
        var lines = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Lines",
            Fields =
            [
                ReferenceField("Parent", ContactsId),
                new() { Id = Ids.NewShortId(12), Name = "Sku", IsRequired = true },
                new() { Id = Ids.NewShortId(12), Name = "Qty", DataType = "number", DefaultValue = "1" },
                new() { Id = Ids.NewShortId(12), Name = "Total", DataType = "calculated", Expression = "data.Qty * 3" }
            ]
        };
        db.Tables.Add(lines);
        db.Actions.Add(new ActionDef { Id = Ids.NewShortId(12), TableId = orders.Id, Name = "Updated", TriggerKind = ActionTriggers.OnUpdate });
        await db.SaveChangesAsync(Ct);
        await RecordIndexes.SyncAsync(db, orders);
        await RecordIndexes.SyncAsync(db, lines);

        var created = await CreateDraftAsync();
        var document = created.Document;
        document["actions"] = new JsonArray("submit", "lookup", "view", "update");
        var config = LookupConfig();
        config["audience"] = "authenticated";
        config["ownerField"] = "Owner";
        config["statusField"] = "Status";
        config["editableStatuses"] = new JsonArray("Pending");
        document["config"] = config;
        document["layout"]!["rows"]!.AsArray().Add(new JsonObject
        {
            ["t"] = "child_table",
            ["id"] = LinesComponent,
            ["table"] = lines.Id,
            ["refField"] = "Parent",
            ["columns"] = new JsonArray("Sku", "Qty", "Total")
        });
        var saved = await SaveDraftAsync(created.Id, document, created.Tag, rebind: true);
        AssertStatus(200, saved);
        var publication = await PublishAsync(created.Id, saved.Tag);
        AssertStatus(200, publication);

        var order = new OrderForm(user, owner, colleague, outsider, lines, created.Id, publication, "");
        var posted = await SendAsync("POST", SubmissionsRoute, order.Id, OrderBody(order,
            """{"Subject":"Example","Owner":"forged","Status":"Accepted","Internal":"south"}""", """[{"Sku":"X"}]"""), token: owner);
        AssertStatus(200, posted);
        return order with { RecordId = posted.RecordId };
    }

    [Fact]
    public async Task EditKeepsHiddenAnswerAndRequiresNewValueForVisibleField()
    {
        await using var db = TestDb.Open(Connection);
        var owner = await SignInAsync(db);
        db.Fields.Add(new() { Id = Ids.NewShortId(12), TableId = ContactsId, Name = "Details", Position = 1 });
        await db.SaveChangesAsync(Ct);

        var draft = await CreateDraftAsync();
        var id = draft.Id;
        var document = draft.Document;
        document["actions"] = new JsonArray("submit", "view", "update");
        document["config"] = new JsonObject { ["ownerField"] = "Internal", ["audience"] = "authenticated" };
        document["layout"]!["rows"]![1]!["showIf"] = "data.Subject === 'Other'";
        document["layout"]!["fieldSettings"] = JsonNode.Parse("""{"Details":{"required":true}}""");
        var saved = await SaveDraftAsync(id, document, draft.Tag);
        AssertStatus(200, await PublishAsync(id, saved.Tag));

        var posted = await SubmitAsync(id, new JsonObject { ["Subject"] = "Other", ["Details"] = "Old" }, token: owner);
        var record = posted.RecordId;
        Task<Response> View() => SendAsync("GET", RecordRoute, id, token: owner, record: record);
        Task<Response> Edit(Response view, JsonObject patch) => SendAsync("PATCH", RecordRoute, id,
            SubmissionBody(view.Revision, patch), view.Tag, owner, record: record, retry: Guid.NewGuid().ToString());

        AssertStatus(200, await Edit(await View(), new JsonObject { ["Subject"] = "General" }));

        var inactive = await View();
        Assert.Null(inactive.Body!["parent"]!["Details"]);
        Assert.Contains("Old", (await db.Records.SingleAsync(Ct)).JsonData);
        AssertStatus(403, await Edit(inactive, new JsonObject { ["Details"] = "Forged" }));
        AssertStatus(422, await Edit(inactive, new JsonObject { ["Subject"] = "Other" }));
        AssertStatus(200, await Edit(inactive, new JsonObject { ["Subject"] = "Other", ["Details"] = "New" }));
        Assert.Equal("New", (string?)(await View()).Body!["parent"]!["Details"]);
    }

    [Fact]
    public async Task ViewActionRequiresOwnerFieldAndRejectsUpdates()
    {
        await using var db = TestDb.Open(Connection);
        var token = await SignInAsync(db);
        var account = await db.UserAccounts.SingleAsync(Ct);
        var config = new JsonObject { ["ownerField"] = "Internal", ["audience"] = "public" };
        Task<Response> Create(bool readOnly, params string[] actions) => SendAsync("POST", FormsRoute, body: new JsonObject
        {
            ["title"] = "Read record",
            ["tableId"] = ContactsId,
            ["actions"] = new JsonArray(actions.Select(a => (JsonNode)a).ToArray()),
            ["isReadOnly"] = readOnly,
            ["layoutJson"] = """[["Subject"]]""",
            ["configJson"] = config.ToJsonString()
        });
        AssertStatus(400, await Create(false, "view"));

        config["audience"] = "authenticated";
        AssertStatus(400, await Create(false, "update"));
        AssertStatus(400, await Create(true, "view", "update"));

        config["ownerField"] = "Subject";
        AssertStatus(400, await Create(false, "view"));

        config["ownerField"] = "Internal";
        var created = await Create(true, "view");
        AssertStatus(200, created);

        var id = created.Id;
        var record = Ids.NewShortId(12);
        db.Records.Add(new Record
        {
            Id = record,
            TableId = ContactsId,
            JsonData = $$"""{"Subject":"Example","Internal":"{{account.Id}}"}"""
        });
        await db.SaveChangesAsync(Ct);

        var viewed = await SendAsync("GET", RecordRoute, id, cookie: token, record: record);
        AssertStatus(200, viewed);
        Assert.False((bool)viewed.Body!["canUpdate"]!);
        AssertStatus(404, await SendAsync("PATCH", RecordRoute, id, tag: viewed.Tag, token: token, record: record));
        Assert.DoesNotContain("ownerField", (await GetSchemaAsync(id, token: token)).Body!.ToString());
    }

    [Fact]
    public async Task EditRejectsHiddenReferenceAndOutdatedRevision()
    {
        await using var db = TestDb.Open(Connection);
        var token = await SignInAsync(db);
        var table = await db.Tables.Include(t => t.Fields).SingleAsync(Ct);
        var products = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Products",
            ReadRule = "_ROW_.Name = 'Visible'",
            Fields = [new() { Id = Ids.NewShortId(12), Name = "Name" }]
        };
        var hidden = new Record { Id = Ids.NewShortId(12), TableId = products.Id, JsonData = """{"Name":"Private"}""" };
        db.AddRange(products, hidden);
        table.Fields.Add(ReferenceField("Product", products.Id));
        await db.SaveChangesAsync(Ct);

        var created = await SendAsync("POST", FormsRoute, body: new JsonObject
        {
            ["title"] = "Order",
            ["tableId"] = table.Id,
            ["actions"] = new JsonArray("submit", "view", "update"),
            ["configJson"] = """{"audience":"authenticated","ownerField":"Internal"}""",
            ["layoutJson"] = """[["Subject","Product"]]"""
        });
        AssertStatus(200, created);

        var id = created.Id;
        var posted = await SubmitAsync(id, new JsonObject { ["Subject"] = "Old" }, token: token);
        var record = posted.RecordId;
        var view = await SendAsync("GET", RecordRoute, id, token: token, record: record);
        var edit = SubmissionBody(view.Revision, new JsonObject { ["Product"] = hidden.Id });
        AssertStatus(422, await SendAsync("PATCH", RecordRoute, id, edit, view.Tag, token, record: record, retry: Guid.NewGuid().ToString()));

        edit["parent"] = new JsonObject { ["Subject"] = "Changed" };
        var current = await SendAsync("GET", FormRoute, id);
        var conflict = await SendAsync("PATCH", RecordRoute, id, edit, view.Tag, token, record: record, retry: Guid.NewGuid().ToString(),
            beforeRead: async () => AssertStatus(200, await SendAsync("PATCH", FormRoute, id, new JsonObject { ["title"] = "New" }, current.Tag)));
        AssertStatus(409, conflict);
        Assert.Equal(view.Body!["parent"]?.ToString(), (await SendAsync("GET", RecordRoute, id, token: token, record: record)).Body!["parent"]?.ToString());
        Assert.Single(db.SubmissionReceipts);
    }

    [Fact]
    public async Task RepublishedFormRejectsEarlierEditAndKeepsRecord()
    {
        await using var db = TestDb.Open(Connection);
        var owner = await SignInAsync(db);
        var created = await CreateDraftAsync();
        var id = created.Id;
        var draft = created.Document;
        draft["actions"] = new JsonArray("submit", "view", "update");
        draft["config"] = new JsonObject { ["ownerField"] = "Internal", ["audience"] = "authenticated" };
        var saved = await SaveDraftAsync(id, draft, created.Tag);
        var live = await PublishAsync(id, saved.Tag);
        var release = Assert.Single(db.FormReleases);

        var posted = await SubmitAsync(id, new JsonObject { ["Subject"] = "Original" }, token: owner);
        var record = posted.RecordId;
        Task<Response> View() => SendAsync("GET", RecordRoute, id, token: owner, record: record);
        var initial = await View();
        Task<Response> Edit(Response view) => SendAsync("PATCH", RecordRoute, id,
            SubmissionBody(view.Revision, new JsonObject { ["Subject"] = "Updated" }), view.Tag, owner, record: record, retry: Guid.NewGuid().ToString());

        var withdrawn = await UnpublishAsync(id, live.Tag);
        AssertStatus(200, withdrawn);
        AssertStatus(404, await View());
        AssertStatus(404, await Edit(initial));

        var restored = await SendAsync("POST", RestoreRoute, id, tag: withdrawn.Tag, release: release.Id);
        AssertStatus(200, restored);
        AssertStatus(404, await View());
        AssertStatus(200, await PublishAsync(id, restored.Tag));
        AssertStatus(409, await Edit(initial));

        var reopened = await View();
        Assert.NotEqual(initial.Tag, reopened.Tag);
        Assert.Equal("Original", (string?)reopened.Body!["parent"]!["Subject"]);
        AssertStatus(200, await Edit(reopened));
        Assert.Single(db.Records);

        var history = await SendAsync("GET", ReleasesRoute, id);
        var versions = history.Body!["rows"]!.AsArray();
        Assert.Equal(2, versions.Count);
        Assert.Equal(0, (int?)versions[0]!["submissionCount"]);
        Assert.Equal(1, (int?)versions[1]!["submissionCount"]);
        Assert.Equal(release.Id, (string?)versions[1]!["id"]);
    }

    [Fact]
    public async Task SubmitIgnoresClientOwnerScopeAndStatus()
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);

        var data = JsonNode.Parse((await db.Records.SingleAsync(r => r.Id == order.RecordId, Ct)).JsonData)!;
        Assert.Equal(order.User.Id, (string?)data["Owner"]);
        Assert.Equal("north", (string?)data["Internal"]);
        Assert.Equal("Pending", (string?)data["Status"]);
    }

    [Fact]
    public async Task RecordViewExcludesHiddenAndRestrictedFields()
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);

        var view = await ViewAsync(order, order.Owner);

        AssertStatus(200, view);
        Assert.True((bool)view.Body!["canUpdate"]!);
        var parent = view.Body["parent"]!.ToString();
        Assert.DoesNotContain("Restricted", parent);
        Assert.DoesNotContain("Owner", parent);
    }

    [Fact]
    public async Task RecordRoutesReturn404ForOtherAccounts()
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);
        var view = await ViewAsync(order, order.Owner);
        var edit = ChangeAndAddLines(order, FirstLineId(view));

        foreach (var token in new string?[] { null, order.Colleague, order.Outsider })
        {
            AssertStatus(404, await ViewAsync(order, token));
            var page = await SendAsync("GET", HostedRoute, order.Id, token: token, query: "?record=" + order.RecordId);
            AssertStatus(404, page);
            Assert.Contains("not shared with you", page.Body!.ToString());
            AssertStatus(404, await EditAsync(order, token, view.Tag, edit));
            AssertStatus(404, await SendAsync("GET", SubmitRoute, order.Id, token: token));
        }
    }

    [Fact]
    public async Task ChildRowsReturn404ForOtherAccounts()
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);
        var lookup = await SendAsync("GET", SubmitRoute, order.Id, token: order.Owner);
        var proof = (string)lookup.Body!["childToken"]!;
        Task<Response> GetLines(string token) => SendAsync("GET", ChildRoute, order.Id,
            token: token, query: "?refId=" + order.RecordId, child: order.Lines.Id, proof: proof);

        AssertStatus(200, await GetLines(order.Owner));
        AssertStatus(404, await GetLines(order.Colleague));
        AssertStatus(404, await GetLines(order.Outsider));
    }

    [Fact]
    public async Task EditRequiresOneCurrentStrongTag()
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);
        var view = await ViewAsync(order, order.Owner);
        var edit = ChangeAndAddLines(order, FirstLineId(view));

        foreach (var tag in new string?[] { null, "*", "W/" + view.Tag, view.Tag + ", " + view.Tag })
            AssertStatus(400, await EditAsync(order, order.Owner, tag, edit));
        AssertStatus(412, await EditAsync(order, order.Owner, order.Publication.Tag, edit));
    }

    [Theory]
    [InlineData(403, """{"Restricted":"no"}""", "[]")]
    [InlineData(403, """{"Owner":"other"}""", "[]")]
    [InlineData(403, """{"Status":"Pending"}""", "[]")]
    [InlineData(403, """{"Internal":"south"}""", "[]")]
    [InlineData(403, "{}", """[{"op":"add","values":{"Parent":"other","Sku":"X"}}]""")]
    [InlineData(403, "{}", """[{"op":"add","values":{"Total":0,"Sku":"X"}}]""")]
    [InlineData(404, "{}", """[{"op":"remove","id":"unknown"}]""")]
    [InlineData(422, """{"Subject":"lost"}""", """[{"op":"add","values":{}}]""")]
    public async Task RejectedEditDoesNotChangeOrder(int status, string parent, string lines)
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);
        var view = await ViewAsync(order, order.Owner);

        AssertStatus(status, await EditAsync(order, order.Owner, view.Tag, OrderBody(order, parent, lines)));

        Assert.Equal(view.Tag, (await ViewAsync(order, order.Owner)).Tag);
        Assert.Empty(db.PendingActionRuns);
    }

    [Fact]
    public async Task EditReturns404ForLineOfAnotherOrder()
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);
        var view = await ViewAsync(order, order.Owner);
        var unrelated = new Record { TableId = order.Lines.Id, Id = Ids.NewShortId(12), JsonData = """{"Parent":"other","Sku":"Y"}""" };
        db.Records.Add(unrelated);
        await db.SaveChangesAsync(Ct);

        var remove = OrderBody(order, "{}", $$"""[{"op":"remove","id":"{{unrelated.Id}}"}]""");
        AssertStatus(404, await EditAsync(order, order.Owner, view.Tag, remove));
        Assert.True(await db.Records.AnyAsync(r => r.Id == unrelated.Id, Ct));
    }

    [Fact]
    public async Task EditAppliesUpdateRuleAfterBodyRead()
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);
        var view = await ViewAsync(order, order.Owner);

        var edited = await EditAsync(order, order.Owner, view.Tag, ChangeAndAddLines(order, FirstLineId(view)), beforeRead: async () =>
        {
            order.User.Role = AccountRoles.Consumer;
            await db.SaveChangesAsync(Ct);
        });

        AssertStatus(404, edited);
        Assert.False((bool)(await ViewAsync(order, order.Owner)).Body!["canUpdate"]!);
    }

    [Fact]
    public async Task EditUpdatesLinesAndReplaysResponseForSameKey()
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);
        var view = await ViewAsync(order, order.Owner);
        var line = FirstLineId(view);
        var edit = ChangeAndAddLines(order, line);
        var key = Guid.NewGuid().ToString();

        var edited = await EditAsync(order, order.Owner, view.Tag, edit, key);
        AssertStatus(200, edited);
        Assert.NotEqual(view.Tag, edited.Tag);
        Assert.Equal(edited.Tag, (await ViewAsync(order, order.Owner)).Tag);

        var replayed = await EditAsync(order, order.Owner, view.Tag, edit, key);
        Assert.True(JsonNode.DeepEquals(edited.Body, replayed.Body));
        AssertStatus(409, await EditAsync(order, order.Owner, view.Tag, OrderBody(order, "{}"), key));

        var data = JsonNode.Parse((await db.Records.SingleAsync(r => r.Id == order.RecordId, Ct)).JsonData)!;
        Assert.Equal("Edited", (string?)data["Subject"]);
        var lines = await db.Records.Where(r => r.TableId == order.Lines.Id).ToListAsync(Ct);
        Assert.Equal(2, lines.Count);
        var values = JsonNode.Parse(lines.Single(r => r.Id == line).JsonData)!;
        Assert.Equal("Y", (string?)values["Sku"]);
        Assert.Equal(6d, (double?)values["Total"]);
        Assert.Equal(order.User.Id, Assert.Single(db.PendingActionRuns).ActorId);
        Assert.Equal(order.User.Id, (await db.SubmissionReceipts.SingleAsync(r => r.ResultTag != null, Ct)).ActorId);
    }

    [Fact]
    public async Task EditReturns412AfterLineChangesElsewhere()
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);
        var view = await ViewAsync(order, order.Owner);
        var line = FirstLineId(view);
        var row = await db.Records.SingleAsync(r => r.Id == line, Ct);
        var values = JsonNode.Parse(row.JsonData)!;
        values["Sku"] = "Intervening";
        row.JsonData = values.ToJsonString();
        await db.SaveChangesAsync(Ct);

        AssertStatus(412, await EditAsync(order, order.Owner, view.Tag, ChangeAndAddLines(order, line)));
    }

    [Fact]
    public async Task EditRemovesLineWithoutRunningUpdateAction()
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);
        var view = await ViewAsync(order, order.Owner);

        var remove = OrderBody(order, "{}", $$"""[{"op":"remove","id":"{{FirstLineId(view)}}"}]""");
        AssertStatus(200, await EditAsync(order, order.Owner, view.Tag, remove));

        Assert.False(await db.Records.AnyAsync(r => r.TableId == order.Lines.Id, Ct));
        Assert.Empty(db.PendingActionRuns);
    }

    [Fact]
    public async Task RecordTagExcludesStoredValues()
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);
        var view = await ViewAsync(order, order.Owner);

        // Raw SQL keeps UpdatedAt unchanged.
        await db.Database.ExecuteSqlAsync(
            $"UPDATE _records SET JsonData = json_set(JsonData, '$.Unlisted', 'secret') WHERE Id = {order.RecordId}", Ct);

        Assert.Equal(view.Tag, (await ViewAsync(order, order.Owner)).Tag);
    }

    [Fact]
    public async Task EditReturns403ForNonEditableStatus()
    {
        await using var db = TestDb.Open(Connection);
        var order = await CreateOrderAsync(db);
        var view = await ViewAsync(order, order.Owner);
        var stored = await db.Records.SingleAsync(r => r.Id == order.RecordId, Ct);
        var data = JsonNode.Parse(stored.JsonData)!;
        data["Status"] = "Accepted";
        stored.JsonData = data.ToJsonString();
        await db.SaveChangesAsync(Ct);
        AssertStatus(412, await EditAsync(order, order.Owner, view.Tag, ChangeAndAddLines(order, FirstLineId(view))));

        var locked = await ViewAsync(order, order.Owner);
        Assert.False((bool)locked.Body!["canUpdate"]!);
        AssertStatus(403, await EditAsync(order, order.Owner, locked.Tag, OrderBody(order, """{"Status":"Pending"}""")));
        AssertStatus(403, await EditAsync(order, order.Owner, locked.Tag, OrderBody(order, """{"Subject":"no"}""")));

        await db.Entry(stored).ReloadAsync(Ct);
        Assert.True(JsonNode.DeepEquals(data, JsonNode.Parse(stored.JsonData)));
    }
}
