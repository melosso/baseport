using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

// The author's pricing policy. It names fields and rates, and is pinned with the release.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record OrderPricing(string Component, string Product, string Quantity, string Price, string Currency,
    decimal DiscountPercent = 0, decimal TaxPercent = 0, int MaxQuantity = 1000, int QuoteMinutes = 15, string? Available = null, string? Multiple = null,
    string? LinePrice = null, string? LineTotal = null, string? Subtotal = null, string? Discount = null, string? Tax = null, string? Total = null)
{
    internal const string Header = "X-Order-Quote";
    internal const decimal MaxAmount = 1_000_000_000_000m;

    // Currencies without two decimal places, per ISO 4217.
    private static readonly FrozenDictionary<string, int> MinorUnits = new Dictionary<string, int>
    {
        ["BIF"] = 0,
        ["CLP"] = 0,
        ["DJF"] = 0,
        ["GNF"] = 0,
        ["ISK"] = 0,
        ["JPY"] = 0,
        ["KMF"] = 0,
        ["KRW"] = 0,
        ["PYG"] = 0,
        ["RWF"] = 0,
        ["UGX"] = 0,
        ["UYI"] = 0,
        ["VND"] = 0,
        ["VUV"] = 0,
        ["XAF"] = 0,
        ["XOF"] = 0,
        ["XPF"] = 0,
        ["BHD"] = 3,
        ["IQD"] = 3,
        ["JOD"] = 3,
        ["KWD"] = 3,
        ["LYD"] = 3,
        ["OMR"] = 3,
        ["TND"] = 3
    }.ToFrozenDictionary();

    internal sealed record Line(string ProductId, string Product, int Quantity, decimal UnitPrice, decimal Total);

    internal sealed record Amounts(string PolicyVersion, string Currency, IReadOnlyList<Line> Lines,
        decimal Subtotal, decimal Discount, decimal Tax, decimal Total)
    {
        internal string Json() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
        internal static Amounts Read(string json) => JsonSerializer.Deserialize<Amounts>(json, JsonSerializerOptions.Web)!;
    }

    // Null values describe a line the visitor must correct.
    internal sealed record Request(JsonNode? Product, JsonNode? Quantity);

    internal sealed record Problem(string Message, string? Field = null, int? Row = null);

    internal string Version => ActionRunner.Hash(JsonSerializer.Serialize(this, JsonSerializerOptions.Web))[..16];

    internal static OrderPricing? For(FormConfig form) =>
        QueryEngine.ParseConfig(form.ConfigJson)["pricing"] is JsonObject config ? config.Deserialize<OrderPricing>(JsonSerializerOptions.Web) : null;

    internal Request[] Requests(JsonObject children) =>
        (children[Component] as JsonArray ?? []).OfType<JsonObject>().Select(row => new Request(row[Product], row[Quantity])).ToArray();

    private decimal Round(decimal amount) =>
        decimal.Round(amount, MinorUnits.GetValueOrDefault(Currency, 2), MidpointRounding.AwayFromZero);

    internal Amounts Calculate(IReadOnlyList<Line> lines)
    {
        var priced = lines.Select(l => l with { Total = Round(l.UnitPrice * l.Quantity) }).ToArray();
        var subtotal = priced.Sum(l => l.Total);
        var discount = Round(subtotal * DiscountPercent / 100);
        var tax = Round((subtotal - discount) * TaxPercent / 100);
        return new(Version, Currency, priced, subtotal, discount, tax, subtotal - discount + tax);
    }

    internal async Task<(Amounts? Amounts, Problem? Problem)> PriceAsync(AppDbContext db, FormPlan plan, AccessCaller caller,
        IReadOnlyList<Request> requests, CancellationToken ct)
    {
        const string unavailable = "This product is not available.";
        if (requests.Count == 0) return (null, new("Add at least one line."));
        var linesId = plan.Children.First(c => c.ComponentId == Component).TableId;
        var linesTable = await db.Tables.AsNoTracking().Include(t => t.Fields)
            .SingleAsync(t => t.Id == linesId, ct);
        var target = FieldValidation.RefTableId(linesTable.Fields.Single(f => f.Name == Product).OptionsJson);
        var products = await db.Tables.AsNoTracking().Include(t => t.Fields).SingleAsync(t => t.Id == target, ct);
        var label = Label(products);
        var known = new Dictionary<string, JsonObject?>();
        var lines = new List<Line>();
        for (var i = 0; i < requests.Count; i++)
        {
            if (requests[i].Product is not JsonValue reference || !reference.TryGetValue<string>(out var id) || id.Length == 0)
                return (null, new("Choose a product.", Product, i));
            if (Number(requests[i].Quantity) is not { } quantity || quantity < 1 || quantity > MaxQuantity || quantity != decimal.Truncate(quantity))
                return (null, new($"Enter a whole quantity from 1 to {MaxQuantity}.", Quantity, i));
            if (!known.TryGetValue(id, out var data))
            {
                if (await RecordAccess.AllowsAsync(db, products, products.Fields, Permission.Read, caller, id) &&
                    await db.Records.AsNoTracking().Where(r => r.TableId == products.Id && r.Id == id).Select(r => r.JsonData).SingleOrDefaultAsync(ct) is { } json)
                    data = JsonNode.Parse(json) as JsonObject;
                known[id] = data;
            }
            if (data is null || Available != null && data[Available]?.GetValueKind() != JsonValueKind.True)
                return (null, new(unavailable, Product, i));
            if (Number(data[Price]) is not { } price || price < 0 || price > MaxAmount) return (null, new(unavailable, Product, i));
            if (Multiple != null && Number(data[Multiple]) is { } step && step > 0 && quantity % step != 0)
                return (null, new($"Order this product in multiples of {step.ToString(CultureInfo.InvariantCulture)}.", Quantity, i));
            lines.Add(new(id, label == null ? "Record" : data[label]?.ToString() ?? "Record", (int)quantity, price, 0));
        }
        var amounts = Calculate(lines);
        return amounts.Total > MaxAmount ? (null, new("This order is too large.")) : (amounts, null);
    }

    private static string? Label(TableDefinition products) => products.Fields
        .Where(f => FormPlan.Readable(f) && string.IsNullOrWhiteSpace(f.ReadRule))
        .OrderByDescending(f => f.IsIdentifier).ThenBy(f => f.Position).ThenBy(f => f.Id).FirstOrDefault()?.Name;

    internal static decimal? Number(JsonNode? value) =>
        value is JsonValue v && v.GetValueKind() == JsonValueKind.Number &&
        decimal.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    internal JsonObject Stamp(Amounts amounts) =>
        Values((Subtotal, amounts.Subtotal), (Discount, amounts.Discount), (Tax, amounts.Tax), (Total, amounts.Total));

    internal JsonObject Stamp(Line line) => Values((LinePrice, line.UnitPrice), (LineTotal, line.Total));

    private static JsonObject Values(params ReadOnlySpan<(string? Field, decimal Amount)> values)
    {
        var result = new JsonObject();
        foreach (var (field, amount) in values)
            if (field != null) result[field] = amount;
        return result;
    }

    // The quote names nothing a visitor can read or change. It proves that these amounts were shown to this caller for this version.
    private static ITimeLimitedDataProtector Protector(HttpContext ctx, FormConfig form, AccessCaller caller, string? recordId, string tag) =>
        ctx.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Baseport.OrderQuote.v1", form.Id, form.PublishedRevision, caller.Id!, "scope:" + caller.Scope, "record:" + recordId, "tag:" + tag)
            .ToTimeLimitedDataProtector();

    internal object Quote(HttpContext ctx, FormConfig form, AccessCaller caller, Amounts amounts, string? recordId = null, string tag = "")
    {
        var expires = DateTimeOffset.UtcNow.AddMinutes(QuoteMinutes);
        return new
        {
            quote = Protector(ctx, form, caller, recordId, tag).Protect(ActionRunner.Hash(amounts.Json()), expires),
            expiresAt = expires.UtcDateTime,
            order = Public(amounts)
        };
    }

    internal static IResult? Refusal(HttpContext ctx, FormConfig form, AccessCaller caller, Amounts amounts, string? recordId = null, string tag = "")
    {
        var quote = ctx.Request.Headers[Header].ToString();
        if (quote.Length is > 0 and <= 4096)
            try
            {
                if (Protector(ctx, form, caller, recordId, tag).Unprotect(quote) == ActionRunner.Hash(amounts.Json())) return null;
            }
            catch (CryptographicException) { }
        return ApiProblems.Write(ctx, ApiProblem.Conflict, "Review the current order total before you submit.",
            extensions: new Dictionary<string, object?> { ["quoteRequired"] = true });
    }

    internal static IResult Write(HttpContext ctx, Problem problem, string? componentId) =>
        ApiProblems.Write(ctx, ApiProblem.Unprocessable, problem.Message, [problem.Message], problem.Field is { } field ? [field] : [],
            problem.Row is { } row ? new Dictionary<string, object?> { ["componentId"] = componentId, ["rowIndex"] = row } : null);

    internal static object Public(Amounts a) => new { a.Currency, a.Lines, a.Subtotal, a.Discount, a.Tax, a.Total };

    internal static async Task<object?> LatestAsync(AppDbContext db, string formId, string recordId, CancellationToken ct) =>
        await db.OrderRevisions.AsNoTracking().Where(r => r.FormId == formId && r.RecordId == recordId)
            .OrderByDescending(r => r.Revision).FirstOrDefaultAsync(ct) is { } latest ? Public(latest) : null;

    internal static async Task<object?> ForReceiptAsync(AppDbContext db, string receiptId, CancellationToken ct) =>
        await db.OrderRevisions.AsNoTracking().SingleOrDefaultAsync(r => r.ReceiptId == receiptId, ct) is { } revision ? Public(revision) : null;

    private static object Public(OrderRevision revision) =>
        new { reference = revision.RecordId, revision.Revision, acceptedAt = revision.CreatedAt, amounts = Public(Amounts.Read(revision.AmountsJson)) };

    internal static async Task AcceptAsync(AppDbContext db, SubmissionReceipt receipt, Amounts amounts, CancellationToken ct)
    {
        var last = await db.OrderRevisions.Where(r => r.RecordId == receipt.RecordId).MaxAsync(r => (int?)r.Revision, ct) ?? 0;
        db.OrderRevisions.Add(new OrderRevision
        {
            FormId = receipt.FormId,
            RecordId = receipt.RecordId,
            Revision = last + 1,
            ReceiptId = receipt.Id,
            ActorId = receipt.ActorId,
            AmountsJson = amounts.Json()
        });
    }

    internal static async Task<FormDiagnostic?> CheckAsync(AppDbContext db, FormConfig form, TableDefinition table, FormPlan plan, CancellationToken ct)
    {
        if (QueryEngine.ParseConfig(form.ConfigJson)["pricing"] is not { } config) return null;
        FormDiagnostic Invalid(string key, string message) => new("pricing.invalid", form.Id, "config.pricing" + (key.Length == 0 ? "" : "." + key), message);
        OrderPricing? pricing;
        try { pricing = config.Deserialize<OrderPricing>(JsonSerializerOptions.Web); }
        catch (JsonException) { return Invalid("", "Check the order pricing settings."); }
        if (pricing is null || new[] { pricing.Component, pricing.Product, pricing.Quantity, pricing.Price, pricing.Currency }.Any(string.IsNullOrWhiteSpace))
            return Invalid("", "Choose the order lines, product, quantity, price and currency.");
        if (RecordPolicy.For(form) is null || table.IsProxy)
            return Invalid("", "Order pricing requires sign-in, an owner field and a local table.");
        if (FormMethods.For(form) is { Submit: false, Update: false }) return Invalid("", "Order pricing requires the submit or edit action.");
        if (pricing.DiscountPercent is < 0 or > 100) return Invalid("discountPercent", "Enter a discount from 0 to 100 percent.");
        if (pricing.TaxPercent is < 0 or > 100) return Invalid("taxPercent", "Enter a tax rate from 0 to 100 percent.");
        if (pricing.MaxQuantity is < 1 or > 1_000_000) return Invalid("maxQuantity", "Enter a maximum quantity from 1 to 1000000.");
        if (pricing.QuoteMinutes is < 1 or > 1440) return Invalid("quoteMinutes", "Enter a quote lifetime from 1 to 1440 minutes.");
        if (pricing.Currency.Length != 3 || !pricing.Currency.All(char.IsAsciiLetterUpper)) return Invalid("currency", "Choose a currency.");
        if (plan.Children.FirstOrDefault(c => c.ComponentId == pricing.Component) is not { } child ||
            await db.Tables.AsNoTracking().Include(t => t.Fields).SingleOrDefaultAsync(t => t.Id == child.TableId, ct) is not { } lines)
            return Invalid("component", "Choose an order lines table from this form.");

        FieldDefinition? Find(TableDefinition owner, string? name) => owner.Fields.Find(f => f.Name == name);
        string Type(FieldDefinition field) => FieldValidation.NormalizeType(field.DataType) ?? "";
        var fallback = (await db.SettingsAsync())?.Currency is { Length: > 0 } code ? code : "EUR";
        bool Money(FieldDefinition? field) => field != null && (Type(field) == "number" ||
            Type(field) == "currency" && (field.Currency.Length > 0 ? field.Currency : fallback) == pricing.Currency);

        if (Find(lines, pricing.Product) is not { } product || Type(product) != "reference" || !child.Columns.Contains(product.Name) || !FormPlan.Editable(product) ||
            FieldValidation.RefTableId(product.OptionsJson) is not { } target || target == table.Id ||
            await db.Tables.AsNoTracking().Include(t => t.Fields).SingleOrDefaultAsync(t => t.Id == target, ct) is not { IsProxy: false } products)
            return Invalid("product", "Choose an editable product reference from the order lines.");
        if (Find(lines, pricing.Quantity) is not { } quantity || Type(quantity) != "number" || !child.Columns.Contains(quantity.Name) || !FormPlan.Editable(quantity))
            return Invalid("quantity", "Choose an editable number from the order lines.");
        if (!string.IsNullOrWhiteSpace(product.ReadRule) || !string.IsNullOrWhiteSpace(quantity.ReadRule))
            return Invalid("component", "Remove the read rules from the product and quantity fields.");
        if (Find(products, pricing.Price) is not { } price || !Money(price) || !string.IsNullOrWhiteSpace(price.ReadRule))
            return Invalid("price", $"Choose a product price in {pricing.Currency} without a read rule.");
        if (pricing.Available != null && (Find(products, pricing.Available) is not { } available || Type(available) != "boolean"))
            return Invalid("available", "Choose a yes/no product field.");
        if (pricing.Multiple != null && (Find(products, pricing.Multiple) is not { } multiple || Type(multiple) != "number"))
            return Invalid("multiple", "Choose a product number field.");

        FormDiagnostic? Stored(TableDefinition owner, Func<FieldDefinition, bool> offered, params ReadOnlySpan<(string Key, string? Name)> targets)
        {
            var seen = new HashSet<string>();
            foreach (var (key, name) in targets)
            {
                if (name == null) continue;
                if (Find(owner, name) is not { } field || !Money(field) || !seen.Add(name) || offered(field))
                    return Invalid(key, $"Choose a separate {pricing.Currency} or number field that visitors cannot edit.");
            }
            return null;
        }
        return Stored(table, f => plan.Renders(f) && FormPlan.Editable(f), ("subtotal", pricing.Subtotal), ("discount", pricing.Discount), ("tax", pricing.Tax), ("total", pricing.Total))
            ?? Stored(lines, f => child.Columns.Contains(f.Name) && FormPlan.Editable(f), ("linePrice", pricing.LinePrice), ("lineTotal", pricing.LineTotal));
    }
}
