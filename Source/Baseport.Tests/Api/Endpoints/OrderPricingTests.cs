using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

[Collection(nameof(UserAuthTests))]
public sealed class OrderPricingTests : FormTestHost
{
    private const string LinesComponent = "orderLines01";

    private sealed record Shop(string Token, string FormId, string Revision, string ProductsId, string LinesId, string Pen, string Book);

    private static FieldDefinition Field(string name, string type, Action<FieldDefinition>? configure = null)
    {
        var field = new FieldDefinition { Id = Ids.NewShortId(12), Name = name, DataType = type };
        configure?.Invoke(field);
        return field;
    }

    private static JsonObject Pricing() => new()
    {
        ["component"] = LinesComponent,
        ["product"] = "Product",
        ["quantity"] = "Qty",
        ["price"] = "Price",
        ["currency"] = "EUR",
        ["discountPercent"] = 10,
        ["taxPercent"] = 20,
        ["available"] = "Available",
        ["multiple"] = "Pack",
        ["linePrice"] = "UnitPrice",
        ["lineTotal"] = "LineTotal",
        ["subtotal"] = "Subtotal",
        ["discount"] = "Discount",
        ["tax"] = "Tax",
        ["total"] = "Total"
    };

    private async Task<(Response Draft, Response Saved, JsonNode Document)> DraftAsync(TableDefinition lines, JsonObject pricing)
    {
        var draft = await CreateDraftAsync();
        var document = draft.Document;
        document["actions"] = new JsonArray("submit", "view", "update");
        document["config"] = new JsonObject
        {
            ["audience"] = "authenticated",
            ["ownerField"] = "Owner",
            ["statusField"] = "Status",
            ["editableStatuses"] = new JsonArray("Pending"),
            ["pricing"] = pricing
        };
        var rows = document["layout"]!["rows"]!.AsArray();
        foreach (var row in rows.Where(r => !r!.ToJsonString().Contains("\"Subject\"") && !r!.ToJsonString().Contains("\"Attachment\"")).ToArray()) rows.Remove(row);
        rows.Add(new JsonObject
        {
            ["t"] = "child_table",
            ["id"] = LinesComponent,
            ["table"] = lines.Id,
            ["refField"] = "Parent",
            ["columns"] = new JsonArray("Product", "Qty", "UnitPrice", "LineTotal")
        });
        return (draft, await SaveDraftAsync(draft.Id, document, draft.Tag), document);
    }

    private async Task<(string Token, TableDefinition Products, TableDefinition Lines, string Pen, string Book)> CatalogAsync(AppDbContext db)
    {
        var token = await SignInAsync(db);
        var orders = await db.Tables.Include(t => t.Fields).SingleAsync(Ct);
        orders.Fields.AddRange([
            Field("Owner", "text", f => f.IsHidden = true),
            Field("Status", "text", f => { f.IsHidden = true; f.DefaultValue = "Pending"; }),
            Field("Attachment", "file"), Field("Subtotal", "currency"), Field("Discount", "currency"), Field("Tax", "currency"), Field("Total", "currency")
        ]);
        var products = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Products",
            Fields = [Field("Name", "text", f => { f.IsIdentifier = true; f.IsRequired = true; }), Field("Price", "currency"), Field("Available", "boolean"), Field("Pack", "number")]
        };
        var lines = new TableDefinition
        {
            Id = Ids.NewShortId(12),
            Name = "Lines",
            Fields = [ReferenceField("Parent", ContactsId), ReferenceField("Product", products.Id), Field("Qty", "number"),
                Field("UnitPrice", "currency", f => f.IsReadOnly = true), Field("LineTotal", "currency", f => f.IsReadOnly = true)]
        };
        db.Tables.AddRange(products, lines);
        string Product(string name, double price)
        {
            var record = new Record { Id = Ids.NewShortId(12), TableId = products.Id, JsonData = new JsonObject { ["Name"] = name, ["Price"] = price, ["Available"] = true }.ToJsonString() };
            db.Records.Add(record);
            return record.Id;
        }
        var (pen, book) = (Product("Pen", 12.5), Product("Book", 15));
        await db.SaveChangesAsync(Ct);
        foreach (var table in new[] { products, lines }) await RecordIndexes.SyncAsync(db, table);
        return (token, products, lines, pen, book);
    }

    private async Task<Shop> OpenShopAsync(AppDbContext db, Action<JsonObject>? configure = null)
    {
        var (token, products, lines, pen, book) = await CatalogAsync(db);
        var pricing = Pricing();
        configure?.Invoke(pricing);
        var (draft, saved, _) = await DraftAsync(lines, pricing);
        AssertStatus(200, saved);
        var published = await PublishAsync(draft.Id, saved.Tag);
        AssertStatus(200, published);
        return new(token, draft.Id, published.Revision, products.Id, lines.Id, pen, book);
    }

    private static JsonObject Order(Shop shop, params (string Product, JsonNode? Qty)[] lines) =>
        SubmissionBody(shop.Revision, new JsonObject { ["Subject"] = "Order" }, new JsonObject
        {
            [LinesComponent] = new JsonArray(lines.Select(l => (JsonNode)new JsonObject { ["Product"] = l.Product, ["Qty"] = l.Qty?.DeepClone() }).ToArray())
        });

    private static JsonObject Standard(Shop shop) => Order(shop, (shop.Pen, 2), (shop.Book, 1));

    private Task<Response> QuoteAsync(Shop shop, JsonNode body, string? token = null) =>
        SendAsync("POST", QuoteRoute, shop.FormId, body, token: token ?? shop.Token);

    private Task<Response> PlaceAsync(Shop shop, JsonNode body, string? quote, string? retry = null) =>
        SendAsync("POST", SubmissionsRoute, shop.FormId, body, token: shop.Token, quote: quote, retry: retry);

    private static string Quote(Response response)
    {
        AssertStatus(200, response);
        return (string)response.Body!["quote"]!;
    }

    private async Task<Response> PlaceAsync(Shop shop)
    {
        var body = Standard(shop);
        var placed = await PlaceAsync(shop, body, Quote(await QuoteAsync(shop, body)));
        AssertStatus(200, placed);
        return placed;
    }

    private Task<Response> ViewAsync(Shop shop, string record) => SendAsync("GET", RecordRoute, shop.FormId, token: shop.Token, record: record);

    private async Task ChangeProductAsync(string id, string name, JsonNode value)
    {
        await using var db = TestDb.Open(Connection);
        var record = await db.Records.SingleAsync(r => r.Id == id, Ct);
        var data = JsonNode.Parse(record.JsonData)!;
        data[name] = value;
        record.JsonData = data.ToJsonString();
        await db.SaveChangesAsync(Ct);
    }

    private static void AssertAmounts(JsonNode amounts, decimal subtotal, decimal discount, decimal tax, decimal total)
    {
        Assert.Equal(subtotal, (decimal)amounts["subtotal"]!);
        Assert.Equal(discount, (decimal)amounts["discount"]!);
        Assert.Equal(tax, (decimal)amounts["tax"]!);
        Assert.Equal(total, (decimal)amounts["total"]!);
    }

    private static OrderPricing Policy(decimal discount, decimal tax, string currency = "EUR") =>
        new(LinesComponent, "Product", "Qty", "Price", currency, discount, tax);

    [Theory]
    [InlineData("EUR", "0.005", 1, "0.01")]
    [InlineData("EUR", "0.0049", 1, "0.00")]
    [InlineData("JPY", "10.5", 1, "11")]
    [InlineData("KWD", "0.0005", 1, "0.001")]
    public void AmountsAreRoundedAwayFromZero(string currency, string price, int quantity, string expected)
    {
        var amounts = Policy(0, 0, currency).Calculate([new("p", "P", quantity, decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), 0)]);

        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), amounts.Total);
    }

    [Fact]
    public void EachStageIsRoundedBeforeTheNext()
    {
        var amounts = Policy(10, 20).Calculate([new("p", "P", 1, 0.15m, 0)]);

        Assert.Equal((0.15m, 0.02m, 0.03m, 0.16m), (amounts.Subtotal, amounts.Discount, amounts.Tax, amounts.Total));
    }

    [Fact]
    public async Task QuoteConfirmationStoredOrderAndViewAgree()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);
        var body = Standard(shop);

        var quote = await QuoteAsync(shop, body);
        AssertAmounts(quote.Body!["order"]!, 40, 4, 7.20m, 43.20m);
        var placed = await PlaceAsync(shop, body, Quote(quote));
        AssertStatus(200, placed);
        var view = await ViewAsync(shop, placed.RecordId);

        AssertAmounts(placed.Body!["order"]!["amounts"]!, 40, 4, 7.20m, 43.20m);
        AssertAmounts(view.Body!["order"]!["amounts"]!, 40, 4, 7.20m, 43.20m);
        Assert.Equal(placed.RecordId, (string?)view.Body["order"]!["reference"]);
        Assert.Equal("Pen", (string?)view.Body["labels"]![shop.Pen]);
        var stored = JsonNode.Parse((await db.Records.AsNoTracking().SingleAsync(r => r.Id == placed.RecordId, Ct)).JsonData)!;
        Assert.Equal(43.20m, (decimal)stored["Total"]!);
        Assert.Equal([12.5m, 15m], view.Body["children"]![LinesComponent]!.AsArray().Select(l => (decimal)l!["data"]!["UnitPrice"]!).Order());
    }

    [Fact]
    public async Task SubmissionIgnoresForgedAmounts()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);
        var body = Standard(shop);
        var quote = Quote(await QuoteAsync(shop, body));
        body["parent"]!["Total"] = 1;
        body["children"]![LinesComponent]![0]!["UnitPrice"] = 0.01;

        var placed = await PlaceAsync(shop, body, quote);

        AssertStatus(200, placed);
        AssertAmounts(placed.Body!["order"]!["amounts"]!, 40, 4, 7.20m, 43.20m);
        Assert.DoesNotContain(await db.Records.Where(r => r.TableId == shop.LinesId).Select(r => r.JsonData).ToListAsync(Ct), json => json.Contains("0.01"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("1001")]
    [InlineData("\"2\"")]
    [InlineData("null")]
    public async Task QuoteRejectsInvalidQuantity(string quantity)
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);

        var quote = await QuoteAsync(shop, Order(shop, (shop.Book, 1), (shop.Pen, JsonNode.Parse(quantity))));

        AssertStatus(422, quote);
        Assert.Equal(1, (int)quote.Body!["rowIndex"]!);
        Assert.Equal("Qty", (string?)quote.Body["invalid"]![0]);
    }

    [Fact]
    public async Task QuoteRequiresPackMultiples()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);
        await ChangeProductAsync(shop.Pen, "Pack", 6);

        AssertStatus(422, await QuoteAsync(shop, Order(shop, (shop.Pen, 4))));
        AssertStatus(200, await QuoteAsync(shop, Order(shop, (shop.Pen, 12))));
    }

    [Fact]
    public async Task QuoteRejectsEmptyOrder()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);

        AssertStatus(422, await QuoteAsync(shop, Order(shop)));
    }

    [Fact]
    public async Task OrderWithAttachmentUsesQuoteForSameLines()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);
        var body = Standard(shop);
        var quote = Quote(await QuoteAsync(shop, body));
        using var content = new MultipartFormDataContent { { new StringContent(body.ToJsonString()), "document" }, { new ByteArrayContent("terms"u8.ToArray()), "Attachment", "terms.txt" } };

        var placed = await SendAsync("POST", SubmissionsRoute, shop.FormId, token: shop.Token, quote: quote, content: content);

        AssertStatus(200, placed);
        AssertAmounts(placed.Body!["order"]!["amounts"]!, 40, 4, 7.20m, 43.20m);
        Assert.Equal(placed.RecordId, (await db.FormAttachments.SingleAsync(Ct)).RecordId);
    }

    [Fact]
    public async Task RetiredProductStopsQuoteAndSubmission()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);
        var body = Standard(shop);
        var quote = Quote(await QuoteAsync(shop, body));
        await ChangeProductAsync(shop.Pen, "Available", false);

        AssertStatus(422, await QuoteAsync(shop, body));
        AssertStatus(422, await PlaceAsync(shop, body, quote));
        Assert.Empty(db.OrderRevisions);
    }

    [Fact]
    public async Task ProductOutsideReadRuleIsUnavailable()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);
        (await db.Tables.SingleAsync(t => t.Id == shop.ProductsId, Ct)).ReadRule = "_ROW_.Name = 'Book'";
        await db.SaveChangesAsync(Ct);

        var refused = await QuoteAsync(shop, Standard(shop));
        var missing = await QuoteAsync(shop, Order(shop, (Ids.NewShortId(12), 1)));

        AssertStatus(422, refused);
        Assert.Equal((string?)missing.Body!["detail"], (string?)refused.Body!["detail"]);
    }

    [Fact]
    public async Task PriceChangeRequiresFreshReview()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);
        var body = Standard(shop);
        var quote = Quote(await QuoteAsync(shop, body));
        await ChangeProductAsync(shop.Pen, "Price", 12.51);

        var refused = await PlaceAsync(shop, body, quote);

        AssertStatus(409, refused);
        Assert.True((bool)refused.Body!["quoteRequired"]!);
        Assert.Empty(db.OrderRevisions);
        Assert.False(await db.Records.AnyAsync(r => r.TableId == ContactsId, Ct));
        AssertStatus(200, await PlaceAsync(shop, body, Quote(await QuoteAsync(shop, body))));
    }

    [Fact]
    public async Task QuoteIsBoundToCallerAndLines()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);
        var other = new UserAccount { Id = Ids.NewShortId(12), Username = "other", Role = AccountRoles.User, Scope = "north" };
        db.UserAccounts.Add(other);
        var token = (await UserTokens.IssueAsync(db, other, DateTime.UtcNow)).AuthToken;
        await db.SaveChangesAsync(Ct);
        var body = Standard(shop);
        var foreign = Quote(await QuoteAsync(shop, body, token));
        var own = Quote(await QuoteAsync(shop, body));

        AssertStatus(409, await PlaceAsync(shop, body, null));
        AssertStatus(409, await PlaceAsync(shop, body, "forged"));
        AssertStatus(409, await PlaceAsync(shop, body, foreign));
        AssertStatus(409, await PlaceAsync(shop, Order(shop, (shop.Pen, 3), (shop.Book, 1)), own));
    }

    [Fact]
    public async Task RetryKeepsAcceptedPrice()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);
        var body = Standard(shop);
        var quote = Quote(await QuoteAsync(shop, body));
        var key = Guid.NewGuid().ToString();
        var first = await PlaceAsync(shop, body, quote, key);
        await ChangeProductAsync(shop.Pen, "Price", 99);

        var retried = await PlaceAsync(shop, body, quote, key);
        var altered = await PlaceAsync(shop, body, quote + "x", key);

        AssertStatus(200, retried);
        Assert.Equal(first.Body!["order"]!.ToJsonString(), retried.Body!["order"]!.ToJsonString());
        AssertStatus(409, altered);
        Assert.Equal(1, await db.OrderRevisions.CountAsync(Ct));
    }

    [Fact]
    public async Task EditCreatesNewRevisionWithCurrentPrices()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);
        var placed = await PlaceAsync(shop);
        var view = await ViewAsync(shop, placed.RecordId);
        var pen = view.Body!["children"]![LinesComponent]!.AsArray().Single(l => (string?)l!["data"]!["Product"] == shop.Pen)!;
        var edit = SubmissionBody(shop.Revision, new JsonObject(), new JsonObject
        {
            [LinesComponent] = new JsonArray(new JsonObject { ["op"] = "change", ["id"] = (string)pen["id"]!, ["values"] = new JsonObject { ["Qty"] = 3 } })
        });
        Task<Response> SaveAsync(string? quote) =>
            SendAsync("PATCH", RecordRoute, shop.FormId, edit, view.Tag, shop.Token, record: placed.RecordId, retry: Guid.NewGuid().ToString(), quote: quote);

        AssertStatus(409, await SaveAsync(null));
        var quote = await SendAsync("POST", RecordQuoteRoute, shop.FormId, edit, view.Tag, shop.Token, record: placed.RecordId);
        AssertAmounts(quote.Body!["order"]!, 52.50m, 5.25m, 9.45m, 56.70m);
        var saved = await SaveAsync(Quote(quote));

        AssertStatus(200, saved);
        Assert.Equal(2, (int)saved.Body!["order"]!["revision"]!);
        var after = await ViewAsync(shop, placed.RecordId);
        AssertAmounts(after.Body!["order"]!["amounts"]!, 52.50m, 5.25m, 9.45m, 56.70m);
        Assert.Contains(37.5m, after.Body["children"]![LinesComponent]!.AsArray().Select(l => (decimal)l!["data"]!["LineTotal"]!));
        var first = await db.OrderRevisions.AsNoTracking().SingleAsync(r => r.Revision == 1, Ct);
        Assert.Equal(43.20m, OrderPricing.Amounts.Read(first.AmountsJson).Total);
    }

    [Fact]
    public async Task EditRepricesUntouchedLinesAfterReview()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);
        var placed = await PlaceAsync(shop);
        await ChangeProductAsync(shop.Book, "Price", 20);
        var view = await ViewAsync(shop, placed.RecordId);
        var edit = SubmissionBody(shop.Revision, new JsonObject { ["Subject"] = "Changed" });
        AssertAmounts(view.Body!["order"]!["amounts"]!, 40, 4, 7.20m, 43.20m);

        var quote = Quote(await SendAsync("POST", RecordQuoteRoute, shop.FormId, edit, view.Tag, shop.Token, record: placed.RecordId));
        AssertStatus(200, await SendAsync("PATCH", RecordRoute, shop.FormId, edit, view.Tag, shop.Token, record: placed.RecordId, retry: Guid.NewGuid().ToString(), quote: quote));

        var after = await ViewAsync(shop, placed.RecordId);
        AssertAmounts(after.Body!["order"]!["amounts"]!, 45, 4.5m, 8.10m, 48.60m);
        Assert.Contains(20m, after.Body["children"]![LinesComponent]!.AsArray().Select(l => (decimal)l!["data"]!["UnitPrice"]!));
    }

    [Fact]
    public async Task ProductSearchReturnsReviewedLabel()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);

        var found = await SendAsync("GET", ReferenceRoute, shop.FormId, token: shop.Token, field: "Product", query: "?q=Pe&component=" + LinesComponent);
        var parent = await SendAsync("GET", ReferenceRoute, shop.FormId, token: shop.Token, field: "Parent", query: "?q=Or&component=" + LinesComponent);

        Assert.Equal("Pen", (string?)found.Body!["rows"]![0]!["label"]);
        AssertStatus(404, parent);
    }

    [Fact]
    public async Task SchemaExcludesPricingPolicy()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);

        var schema = await GetSchemaAsync(shop.FormId, shop.Token);

        Assert.True((bool)schema.Body!["form"]!["requiresQuote"]!);
        Assert.DoesNotContain("discountPercent", schema.Body.ToJsonString());
    }

    [Theory]
    [InlineData("product", "Qty")]
    [InlineData("quantity", "Product")]
    [InlineData("price", "Name")]
    [InlineData("currency", "USD")]
    [InlineData("available", "Price")]
    [InlineData("total", "Subject")]
    [InlineData("tax", "Subtotal")]
    [InlineData("unknown", "x")]
    [InlineData("taxPercent", "101")]
    public async Task DraftRejectsInvalidPricing(string key, string value)
    {
        await using var db = TestDb.Open(Connection);
        var (_, _, lines, _, _) = await CatalogAsync(db);
        var pricing = Pricing();
        pricing[key] = key == "taxPercent" ? 101 : value;

        var (draft, saved, _) = await DraftAsync(lines, pricing);

        AssertStatus(200, saved);
        Assert.Contains(saved.Diagnostics, d => ((string)d!["path"]!).StartsWith("config.pricing", StringComparison.Ordinal));
        Assert.NotEqual(200, (await PublishAsync(draft.Id, saved.Tag)).Status);
    }

    [Fact]
    public async Task PublishedOrderProtectsPriceField()
    {
        await using var db = TestDb.Open(Connection);
        var shop = await OpenShopAsync(db);
        var price = await db.Tables.Where(t => t.Id == shop.ProductsId).SelectMany(t => t.Fields).SingleAsync(f => f.Name == "Price", Ct);

        var renamed = await SendAsync("PATCH", FieldRoute, shop.ProductsId, new JsonObject { ["name"] = "Cost" }, field: price.Id);

        Assert.InRange(renamed.Status, 400, 409);
    }
}
