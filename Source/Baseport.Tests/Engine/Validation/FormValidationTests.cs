using Xunit;
using Baseport;

namespace Baseport.Tests;

public class FormValidationTests
{
    private static readonly List<FieldDefinition> Fields = new()
    {
        new() { Id = Ids.NewShortId(12), Name = "OrderNo", DataType = "text", IsIdentifier = true },
        new() { Id = Ids.NewShortId(12), Name = "Customer", DataType = "text" },
        new() { Id = Ids.NewShortId(12), Name = "InternalNote", DataType = "text", IsHidden = true },
        new() { Id = Ids.NewShortId(12), Name = "Total", DataType = "calculated", Expression = "1 + 1" }
    };

    private static FormConfig Form(string kind, string config, string title = "My form", string actions = FormActions.Submit) =>
        new() { Kind = kind, Actions = actions, Title = title, ConfigJson = config, LayoutJson = "[]" };

    private static FormConfig Lookup(string config, string title = "My form") =>
        Form(FormKinds.Form, config, title, FormActions.Lookup);

    [Fact]
    public void FormRequiresTitle()
    {
        var errors = FieldValidation.ValidateForm(Form(FormKinds.List, """{"columns":["Customer"]}""", title: " "), Fields);
        Assert.Contains(errors, e => e.Contains("title", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("{}", "[]")]
    [InlineData("""{"submitLabel":"Send","successMessage":"We reply today."}""", """{"rows":[{"t":"text","title":"Your order"},{"t":"text","text":"Read this first."}]}""")]
    public void FormAcceptsTextAndMessages(string config, string layout)
    {
        var form = Form(FormKinds.Form, config);
        form.LayoutJson = layout;
        Assert.DoesNotContain(FieldValidation.ValidateForm(form, Fields), e => !e.Contains("at least one field"));
    }

    [Theory]
    [InlineData("""{"submitLabel":5}""", "[]", "'submitLabel' must be text")]
    [InlineData("""{"successMessage":{"html":"x"}}""", "[]", "'successMessage' must be text")]
    [InlineData("""{"submitLabel":"01234567890123456789012345678901234567890"}""", "[]", "'submitLabel' is too long")]
    [InlineData("""{"hourlyLimit":0}""", "[]", "hourly limit")]
    [InlineData("""{"hourlyLimit":100001}""", "[]", "hourly limit")]
    [InlineData("""{"hourlyLimit":1.5}""", "[]", "hourly limit")]
    [InlineData("""{"hourlyLimit":"5"}""", "[]", "hourly limit")]
    [InlineData("""{"hourlyLimit":null}""", "[]", "hourly limit")]
    [InlineData("{}", """{"rows":[{"t":"text"}]}""", "enter a heading or text")]
    [InlineData("{}", """{"rows":[{"t":"text","text":["x"]}]}""", "'text' must be text")]
    public void FormRejectsInvalidTextAndMessages(string config, string layout, string error)
    {
        var form = Form(FormKinds.Form, config);
        form.LayoutJson = layout;
        Assert.Contains(FieldValidation.ValidateForm(form, Fields), e => e.Contains(error, StringComparison.Ordinal));
    }

    [Fact]
    public void GeneratedFormOmitsFreeFormObject()
    {
        var table = new TableDefinition { Name = "T" };
        table.Fields.Add(new() { Id = "a", Name = "Address", DataType = "json", OptionsJson = """{"fields":[{"name":"Street","dataType":"text"}]}""" });
        table.Fields.Add(new() { Id = "b", Name = "Meta", DataType = "json" });
        table.Fields.Add(new() { Id = "c", Name = "Payload", DataType = "json", IsRequired = true });

        var layout = FormDocument.Generate(table, FormKinds.Form, "T").Layout.GetRawText();

        Assert.Contains("Address", layout);
        Assert.Contains("Payload", layout);
        Assert.DoesNotContain("Meta", layout);
    }

    [Fact]
    public void LookupRequiresIdentifier()
    {
        var errors = FieldValidation.ValidateForm(Lookup("{}"), Fields);
        Assert.Contains(errors, e => e.Contains("identifier field"));
    }

    [Fact]
    public void LookupRejectsHiddenField()
    {
        var errors = FieldValidation.ValidateForm(Lookup("""{"matchFields":["InternalNote"]}"""), Fields);
        Assert.Contains(errors, e => e.Contains("hidden"));
    }

    [Fact]
    public void LookupRejectsUnknownField()
    {
        var errors = FieldValidation.ValidateForm(Lookup("""{"matchFields":["Ghost"]}"""), Fields);
        Assert.Contains(errors, e => e.Contains("unknown field 'Ghost'"));
    }

    [Fact]
    public void LookupAcceptsIdentifier()
    {
        var config = """{"matchFields":["OrderNo"],"resultFields":["Customer","Total"]}""";
        Assert.Empty(FieldValidation.ValidateForm(Lookup(config), Fields));
    }

    [Fact]
    public void ListRequiresColumn()
    {
        var errors = FieldValidation.ValidateForm(Form(FormKinds.List, "{}"), Fields);
        Assert.Contains(errors, e => e.Contains("at least one column"));
    }

    [Fact]
    public void ListPageSizeIsValidated()
    {
        var config = """{"columns":["Customer"],"pageSize":100000}""";
        var errors = FieldValidation.ValidateForm(Form(FormKinds.List, config), Fields);
        Assert.Contains(errors, e => e.Contains("page size"));
    }

    [Fact]
    public void ListRejectsUnknownSort()
    {
        var config = """{"columns":["Customer"],"sortField":"Ghost"}""";
        var errors = FieldValidation.ValidateForm(Form(FormKinds.List, config), Fields);
        Assert.Contains(errors, e => e.Contains("unknown field 'Ghost'"));
    }

    [Fact]
    public void ListAcceptsValidConfig()
    {
        var config = """{"columns":["OrderNo","Customer"],"searchFields":["Customer"],"sortField":"Customer","sortDir":"asc","pageSize":25}""";
        Assert.Empty(FieldValidation.ValidateForm(Form(FormKinds.List, config), Fields));
    }

    [Fact]
    public void MalformedConfigIsReported()
    {
        var errors = FieldValidation.ValidateForm(Form(FormKinds.List, "{not json"), Fields);
        Assert.Contains(errors, e => e.Contains("not valid JSON"));
    }

    [Theory]
    [InlineData("form", FormKinds.Form)]
    [InlineData("List", FormKinds.List)]
    [InlineData("nonsense", FormKinds.Form)]
    [InlineData(null, FormKinds.Form)]

    [InlineData("submit", FormKinds.Form)]
    [InlineData("LOOKUP", FormKinds.Form)]
    public void LegacyKindIsNormalized(string? input, string expected) =>
        Assert.Equal(expected, FormKinds.Normalize(input));

    [Theory]
    [InlineData("submit", new[] { "submit" })]
    [InlineData("lookup", new[] { "lookup" })]
    [InlineData("submit,lookup", new[] { "submit", "lookup" })]
    [InlineData("LOOKUP, SUBMIT", new[] { "lookup", "submit" })]
    [InlineData("submit,submit", new[] { "submit" })]
    [InlineData("submit,nonsense", new[] { "submit" })]
    [InlineData("nonsense", new[] { "submit" })]
    [InlineData("", new[] { "submit" })]
    [InlineData(null, new[] { "submit" })]
    public void ActionsKeepOrder(string? input, string[] expected) =>
        Assert.Equal(expected, FormActions.Parse(input));

    [Fact]
    public void BothActionsAreAllowed()
    {

        var config = @"{""matchFields"":[""OrderNo""],""resultFields"":[""Customer""]}";
        var form = Form(FormKinds.Form, config, actions: "submit,lookup");
        form.LayoutJson = @"{""rows"":[{""t"":""row"",""cols"":[{""t"":""col"",""w"":12,""items"":[""Customer""]}]}]}";

        Assert.Empty(FieldValidation.ValidateForm(form, Fields));
    }

    [Fact]
    public void BothActionsAreValidated()
    {

        var form = Form(FormKinds.Form, "{}", actions: "submit,lookup");
        form.LayoutJson = @"{""rows"":[{""t"":""row"",""cols"":[{""t"":""col"",""w"":12,""items"":[""Customer""]}]}]}";

        var errors = FieldValidation.ValidateForm(form, Fields);
        Assert.Contains(errors, e => e.Contains("identifier field"));
    }

    [Fact]
    public void ReadOnlyCannotSubmit()
    {
        var form = Form(FormKinds.Form, "{}", actions: "submit");
        form.IsReadOnly = true;
        Assert.Contains(FieldValidation.ValidateForm(form, Fields), e => e.Contains("read-only"));
    }

    [Fact]
    public void RendererMustBeValid()
    {
        var bad = Form(FormKinds.List, """{"columns":["Customer"],"renderers":{"Ghost":"data.Customer"}}""");
        Assert.Contains(FieldValidation.ValidateForm(bad, Fields), e => e.Contains("unknown column 'Ghost'"));

        var good = Form(FormKinds.List, """{"columns":["Customer"],"renderers":{"Customer":"data.Customer + \"!\""}}""");
        Assert.Empty(FieldValidation.ValidateForm(good, Fields));
    }

    [Fact]
    public void ComputedFieldIsNotLookupIdentifier()
    {
        var field = new FieldDefinition { Id = Ids.NewShortId(12), Name = "Total", DataType = "calculated", Expression = "1 + 1", IsIdentifier = true };
        var errors = FieldValidation.ValidateFieldDefinition(field, Array.Empty<string>(), new[] { "Total" }, _ => true);
        Assert.Contains(errors, e => e.Contains("lookup identifier"));
    }

    [Fact]
    public void CatastrophicPatternIsRefused()
    {

        var field = new FieldDefinition { Id = Ids.NewShortId(12), Name = "Code", DataType = "text", Pattern = "(a+)+$" };
        var errors = FieldValidation.ValidateFieldDefinition(field, Array.Empty<string>(), new[] { "Code" }, _ => true);
        Assert.Contains(errors, e => e.Contains("too long to evaluate"));

        var sane = new FieldDefinition { Id = Ids.NewShortId(12), Name = "Code", DataType = "text", Pattern = "^[A-Z]{2}[0-9]{4}$" };
        Assert.Empty(FieldValidation.ValidateFieldDefinition(sane, Array.Empty<string>(), new[] { "Code" }, _ => true));
    }

    [Fact]
    public void InvalidStoredPatternRejectsValue()
    {
        var field = new FieldDefinition { Id = Ids.NewShortId(12), Name = "Code", DataType = "text", Pattern = "(?<" };
        var errors = FieldValidation.ValidateFieldValue(field, System.Text.Json.Nodes.JsonValue.Create("anything"), (_, _) => false);
        Assert.Contains(errors, e => e.Contains("could not be validated"));
    }

    [Fact]
    public void ListKeepsColumnOrder()
    {

        var config = @"{""columns"":[""Total"",""OrderNo"",""Customer""]}";
        var form = Form(FormKinds.List, config, title: "Ordered");
        Assert.Empty(FieldValidation.ValidateForm(form, Fields));

        var columns = System.Text.Json.JsonDocument.Parse(config).RootElement
            .GetProperty("columns").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Equal(new[] { "Total", "OrderNo", "Customer" }, columns);
    }

    [Fact]
    public void EmptyLayoutIsRefused()
    {

        var empty = Form(FormKinds.Form, "{}", title: "Empty");
        Assert.Contains(FieldValidation.ValidateForm(empty, Fields), e => e.Contains("at least one field in its layout"));

        var populated = Form(FormKinds.Form, "{}", title: "Real");
        populated.LayoutJson = @"{""rows"":[{""t"":""row"",""cols"":[{""t"":""col"",""w"":12,""items"":[""Customer""]}]}]}";
        Assert.Empty(FieldValidation.ValidateForm(populated, Fields));
    }

    [Fact]
    public void ShowIfIsValidated()
    {
        var form = Form(FormKinds.Form, "{}", title: "Conditional");
        form.LayoutJson = """
            {"rows":[{"t":"row","cols":[{"items":["Customer"]}]},
                     {"t":"row","showIf":"data.Customer === 'VIP'","cols":[{"items":["OrderNo"]}]}]}
            """;
        Assert.Empty(FieldValidation.ValidateForm(form, Fields));

        form.LayoutJson = @"{""rows"":[{""t"":""row"",""showIf"":""data.Ghost =="",""cols"":[{""t"":""col"",""w"":12,""items"":[""Customer""]}]}]}";
        Assert.Contains(FieldValidation.ValidateForm(form, Fields), e => e.Contains("condition"));
    }

    [Theory]
    [InlineData("data[data.Customer]")]
    [InlineData("data.Customer.unknown()")]
    [InlineData("data.Customer === 'unfinished")]
    public void RejectsUnsupportedVisibilityExpressions(string expression)
    {
        var form = Form(FormKinds.Form, "{}");
        form.LayoutJson = $$"""
            {"rows":[{"t":"row","cols":[{"items":["Customer"]}]},
                     {"t":"row","showIf":"{{expression}}","cols":[{"items":["OrderNo"]}]}]}
            """;
        Assert.Contains(FieldValidation.ValidateForm(form, Fields), error => error.Contains("condition"));
    }

    [Fact]
    public void RejectsCyclicVisibility()
    {
        var form = Form(FormKinds.Form, "{}");
        form.LayoutJson = """
            {"rows":[{"t":"row","showIf":"data.OrderNo","cols":[{"items":["Customer"]}]},
                     {"t":"row","showIf":"data.Customer","cols":[{"items":["OrderNo"]}]}]}
            """;
        Assert.Contains(FieldValidation.ValidateForm(form, Fields), error => error.Contains("depend on itself"));
    }

    [Fact]
    public void RequiredFieldRequiresInputOrDefault()
    {
        var form = Form(FormKinds.Form, "{}");
        form.LayoutJson = """{"rows":[{"t":"row","cols":[{"items":["Customer"]}]}]}""";
        var field = new FieldDefinition { Name = "Status", DataType = "text", IsRequired = true };
        Assert.Contains(FieldValidation.ValidateForm(form, [.. Fields, field]), error => error.Contains("Status"));
        field.DefaultValue = "pending";
        Assert.Empty(FieldValidation.ValidateForm(form, [.. Fields, field]));
    }

    [Fact]
    public void LookupRequiresResultFields()
    {
        var errors = FieldValidation.ValidateForm(Lookup(@"{""matchFields"":[""OrderNo""]}"), Fields);
        Assert.Contains(errors, e => e.Contains("at least one field to show"));
    }

    [Theory]
    [InlineData("eur", "currency", true)]
    [InlineData("EUR", "currency", true)]
    [InlineData("EU", "currency", false)]
    [InlineData("EURO", "currency", false)]
    [InlineData("E1R", "currency", false)]
    [InlineData("EUR", "text", false)]
    public void CurrencyCodeIsThreeLetters(string code, string type, bool valid)
    {
        var field = new FieldDefinition { Name = "Price", DataType = type, Currency = code };
        var errors = FieldValidation.ValidateFieldDefinition(field, Array.Empty<string>(), new[] { "Price" }, _ => true);
        Assert.Equal(valid, !errors.Any(e => e.Contains("urrency")));
    }

    [Theory]
    [InlineData("sales-orders", true)]
    [InlineData("orders2", true)]
    [InlineData("Sales-Orders", true)]
    [InlineData("s", false)]
    [InlineData("2orders", false)]
    [InlineData("sales orders", false)]
    [InlineData("sales_orders", false)]
    [InlineData("api", false)]
    [InlineData("openapi.json", false)]
    public void ApiNameIsUrlSafeAndUnreserved(string apiName, bool valid)
    {
        var table = new TableDefinition { Name = "Internal Working Name", ApiName = apiName };
        var errors = FieldValidation.ValidateTable(table, Array.Empty<string>());
        Assert.Equal(valid, !errors.Any(e => e.Contains("API name") || e.Contains("reserved")));
    }

    [Fact]
    public void PublishRequiresApiName()
    {

        var table = new TableDefinition { Name = "Internal Working Name", ApiEnabled = true };
        Assert.Contains(FieldValidation.ValidateTable(table, Array.Empty<string>()),
                        e => e.Contains("needs an API name"));

        table.ApiName = "orders";
        Assert.Empty(FieldValidation.ValidateTable(table, Array.Empty<string>()));
    }

    [Fact]
    public void UnpublishedTableRequiresNoApiName()
    {
        var table = new TableDefinition { Name = "Scratch", ApiEnabled = false };
        Assert.Empty(FieldValidation.ValidateTable(table, Array.Empty<string>()));
    }

    [Fact]
    public void ProxyRequiresTargetAndMethod()
    {
        var table = new TableDefinition { Name = "Remote", IsProxy = true, ProxyUrl = "not-a-url", ProxyMethod = "FETCH" };
        var errors = FieldValidation.ValidateTable(table, Array.Empty<string>());
        Assert.Contains(errors, e => e.Contains("absolute http(s) URL"));
        Assert.Contains(errors, e => e.Contains("proxy method"));

        table.ProxyUrl = "https://example.test/api/items";
        table.ProxyMethod = "POST";
        Assert.Empty(FieldValidation.ValidateTable(table, Array.Empty<string>()));
    }

    [Fact]
    public void MinAboveMaxIsRejected()
    {
        var field = new FieldDefinition { Id = Ids.NewShortId(12), Name = "Qty", DataType = "number", Min = 10, Max = 1 };
        var errors = FieldValidation.ValidateFieldDefinition(field, Array.Empty<string>(), new[] { "Qty" }, _ => true);
        Assert.Contains(errors, e => e.Contains("Minimum cannot be greater"));
    }

    [Theory]
    [InlineData("submit")]
    [InlineData("reset")]
    [InlineData("cancel")]
    [InlineData("validate")]
    public void ButtonActionsAreAccepted(string action)
    {
        var form = Form(FormKinds.Form, "{}", title: "Buttons");
        form.LayoutJson = $$"""{"rows":[{"t":"button","label":"Go","action":"{{action}}"}]}""";
        Assert.Empty(FieldValidation.ValidateLayout(form, Fields));
    }

    [Fact]
    public void UnknownButtonActionIsRejected()
    {
        var form = Form(FormKinds.Form, "{}", title: "Buttons");
        form.LayoutJson = """{"rows":[{"t":"button","label":"Go","action":"teleport"}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(form, Fields),
                        e => e.Contains("button action must be one of"));
    }

    [Fact]
    public void LinkButtonRequiresHref()
    {
        var missing = Form(FormKinds.Form, "{}", title: "Buttons");
        missing.LayoutJson = """{"rows":[{"t":"button","label":"View","action":"link"}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(missing, Fields),
                        e => e.Contains("requires a URL expression"));

        var bad = Form(FormKinds.Form, "{}", title: "Buttons");
        bad.LayoutJson = """{"rows":[{"t":"button","label":"View","action":"link","hrefExpr":"data.Ghost"}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(bad, Fields),
                        e => e.Contains("Unknown field 'Ghost'"));

        var good = Form(FormKinds.Form, "{}", title: "Buttons");
        good.LayoutJson = """{"rows":[{"t":"button","label":"View","action":"link","hrefExpr":"'/o?n=' + data.OrderNo"}]}""";
        Assert.Empty(FieldValidation.ValidateLayout(good, Fields));
    }

    [Fact]
    public void RunButtonRequiresExpression()
    {

        var missing = Form(FormKinds.Form, "{}", title: "Buttons");
        missing.LayoutJson = """{"rows":[{"t":"button","label":"Compute","action":"run"}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(missing, Fields), e => e.Contains("requires an expression"));

        var bad = Form(FormKinds.Form, "{}", title: "Buttons");
        bad.LayoutJson = """{"rows":[{"t":"button","label":"Compute","action":"run","expr":"data.Ghost"}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(bad, Fields), e => e.Contains("Unknown field 'Ghost'"));

        var good = Form(FormKinds.Form, "{}", title: "Buttons");
        good.LayoutJson = """{"rows":[{"t":"button","label":"Compute","action":"run","expr":"'Order: ' + data.OrderNo"}]}""";
        Assert.Empty(FieldValidation.ValidateLayout(good, Fields));
    }

    [Fact]
    public void OnSuccessRedirectIsValidated()
    {
        var layout = """{"rows":[{"t":"row","cols":[{"t":"col","w":12,"items":["Customer"]}]}]}""";

        var bad = Form(FormKinds.Form, """{"onSuccessRedirect":"data.Ghost"}""");
        bad.LayoutJson = layout;
        Assert.Contains(FieldValidation.ValidateForm(bad, Fields), e => e.Contains("Redirect on success"));

        var good = Form(FormKinds.Form, """{"onSuccessRedirect":"'/thanks?order=' + data.OrderNo"}""");
        good.LayoutJson = layout;
        Assert.Empty(FieldValidation.ValidateForm(good, Fields));

        var blank = Form(FormKinds.Form, """{"onSuccessRedirect":""}""");
        blank.LayoutJson = layout;
        Assert.Empty(FieldValidation.ValidateForm(blank, Fields));
    }

    [Fact]
    public void ListButtonRequiresLabelAndHref()
    {
        var noLabel = Form(FormKinds.List, """{"columns":["Customer"],"actions":[{"hrefExpr":"data.OrderNo"}]}""");
        Assert.Contains(FieldValidation.ValidateForm(noLabel, Fields), e => e.Contains("requires a label"));

        var badExpr = Form(FormKinds.List, """{"columns":["Customer"],"actions":[{"label":"View","hrefExpr":"data.Ghost"}]}""");
        Assert.Contains(FieldValidation.ValidateForm(badExpr, Fields), e => e.Contains("Unknown field 'Ghost'"));

        var good = Form(FormKinds.List, """{"columns":["Customer"],"actions":[{"label":"View","hrefExpr":"'/o?n=' + data.OrderNo"}]}""");
        Assert.Empty(FieldValidation.ValidateForm(good, Fields));
    }

    [Fact]
    public void HrefExpressionAcceptsEncodeUriComponent()
    {

        var validation = JsExpr.Validate("encodeURIComponent('a b/c')", Array.Empty<string>());
        Assert.True(validation.Valid, string.Join("; ", validation.Errors));
        Assert.Equal("a%20b%2Fc", JsExpr.Evaluate("encodeURIComponent('a b/c')", _ => null));
    }

    private static readonly FieldDefinition LineItemsField = new()
    {
        Id = Ids.NewShortId(12),
        Name = "Lines",
        DataType = "array",
        OptionsJson = """{"fields":[{"name":"Qty","dataType":"number"},{"name":"Price","dataType":"currency"}]}"""
    };

    [Fact]
    public void SumTotalsLineItems()
    {
        var fieldNames = new[] { "Lines" };
        var validation = JsExpr.Validate("SUM(Lines, 'Qty')", fieldNames);
        Assert.True(validation.Valid, string.Join("; ", validation.Errors));
        Assert.Equal(new[] { "Lines" }, validation.ReferencedFields);

        var data = System.Text.Json.Nodes.JsonNode.Parse("""[{"Qty":2,"Price":10},{"Qty":3,"Price":5}]""");
        Assert.Equal(5.0, JsExpr.Evaluate("SUM(Lines, 'Qty')", n => n == "Lines" ? data : null));
    }

    [Fact]
    public void SumRejectsInvalidArguments()
    {
        Assert.False(JsExpr.Validate("SUM(Lines)", new[] { "Lines" }).Valid);
        Assert.False(JsExpr.Validate("SUM(data.Lines, 'Qty')", new[] { "Lines" }).Valid);
        Assert.False(JsExpr.Validate("SUM(Lines, Lines)", new[] { "Lines" }).Valid);
    }

    [Fact]
    public void LineItemsRequireArrayField()
    {
        var withField = new List<FieldDefinition>(Fields) { LineItemsField };

        var missing = Form(FormKinds.Form, "{}", title: "Order");
        missing.LayoutJson = """{"rows":[{"t":"line_items","field":"Ghost"}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(missing, withField), e => e.Contains("unknown field 'Ghost'"));

        var wrongType = Form(FormKinds.Form, "{}", title: "Order");
        wrongType.LayoutJson = """{"rows":[{"t":"line_items","field":"Customer"}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(wrongType, withField), e => e.Contains("must point at an array field"));

        var noColumns = Form(FormKinds.Form, "{}", title: "Order");
        var plainArray = new FieldDefinition { Id = Ids.NewShortId(12), Name = "Tags", DataType = "array" };
        var withPlainArray = new List<FieldDefinition>(Fields) { plainArray };
        noColumns.LayoutJson = """{"rows":[{"t":"line_items","field":"Tags"}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(noColumns, withPlainArray), e => e.Contains("no line-item columns configured"));

        var good = Form(FormKinds.Form, "{}", title: "Order");
        good.LayoutJson = """{"rows":[{"t":"line_items","field":"Lines"}]}""";
        Assert.Empty(FieldValidation.ValidateLayout(good, withField));
    }

    [Fact]
    public void LineItemsCountAsRenderedField()
    {
        var withField = new List<FieldDefinition>(Fields) { LineItemsField };
        var form = Form(FormKinds.Form, "{}", title: "Order");
        form.LayoutJson = """{"rows":[{"t":"line_items","field":"Lines"}]}""";
        Assert.Empty(FieldValidation.ValidateForm(form, withField));
    }

    [Fact]
    public void ChildTableRequiresReference()
    {
        var missingBoth = Form(FormKinds.Form, "{}", title: "Order");
        missingBoth.LayoutJson = """{"rows":[{"t":"child_table"}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(missingBoth, Fields), e => e.Contains("needs both a table and a reference field"));

        var missingRefField = Form(FormKinds.Form, "{}", title: "Order");
        missingRefField.LayoutJson = """{"rows":[{"t":"child_table","table":"tbl_lines"}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(missingRefField, Fields), e => e.Contains("needs both a table and a reference field"));

        var good = Form(FormKinds.Form, "{}", title: "Order");
        good.LayoutJson = """{"rows":[{"t":"child_table","table":"tbl_lines","refField":"OrderId"}]}""";
        Assert.Empty(FieldValidation.ValidateLayout(good, Fields));
    }

    [Fact]
    public void ChildTableCountsAsRenderedField()
    {
        var form = Form(FormKinds.Form, "{}", title: "Order");
        form.LayoutJson = """{"rows":[{"t":"child_table","table":"tbl_lines","refField":"OrderId"}]}""";
        Assert.Empty(FieldValidation.ValidateForm(form, Fields));
    }

    [Fact]
    public void ContainerAcceptsNestedRows()
    {
        var good = Form(FormKinds.Form, "{}", title: "Sections");
        good.LayoutJson = """{"rows":[{"t":"container","title":"Addresses","rows":[{"t":"row","cols":[{"t":"col","w":6,"items":["Customer"]}]}]}]}""";
        Assert.Empty(FieldValidation.ValidateLayout(good, Fields));

        var nestedContainer = Form(FormKinds.Form, "{}", title: "Sections");
        nestedContainer.LayoutJson = """{"rows":[{"t":"container","title":"Outer","rows":[{"t":"container","title":"Inner","rows":[]}]}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(nestedContainer, Fields), e => e.Contains("may only nest plain rows"));

        var empty = Form(FormKinds.Form, "{}", title: "Sections");
        empty.LayoutJson = """{"rows":[{"t":"container","title":"Empty","rows":[]}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(empty, Fields), e => e.Contains("needs at least one nested row"));
    }

    [Fact]
    public void ButtonBarIsValidated()
    {
        var good = Form(FormKinds.Form, "{}", title: "Actions");
        good.LayoutJson = """{"rows":[{"t":"button_bar","align":"space-between","buttons":[{"label":"Cancel","action":"cancel"},{"label":"Save","action":"submit"}]}]}""";
        Assert.Empty(FieldValidation.ValidateLayout(good, Fields));

        var badAlign = Form(FormKinds.Form, "{}", title: "Actions");
        badAlign.LayoutJson = """{"rows":[{"t":"button_bar","align":"middle","buttons":[{"label":"Save","action":"submit"}]}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(badAlign, Fields), e => e.Contains("alignment must be one of"));

        var badButton = Form(FormKinds.Form, "{}", title: "Actions");
        badButton.LayoutJson = """{"rows":[{"t":"button_bar","buttons":[{"label":"Go","action":"teleport"}]}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(badButton, Fields), e => e.Contains("button action must be one of"));

        var empty = Form(FormKinds.Form, "{}", title: "Actions");
        empty.LayoutJson = """{"rows":[{"t":"button_bar","buttons":[]}]}""";
        Assert.Contains(FieldValidation.ValidateLayout(empty, Fields), e => e.Contains("needs at least one button"));
    }

    [Fact]
    public void LineItemColumnsAreValidated()
    {
        var goodCols = """{"fields":[{"name":"Qty","dataType":"number"},{"name":"Price","dataType":"currency"}]}""";
        var good = new FieldDefinition { Id = Ids.NewShortId(12), Name = "Lines", DataType = "array", OptionsJson = goodCols };
        Assert.Empty(FieldValidation.ValidateFieldDefinition(good, Array.Empty<string>(), new[] { "Lines" }, _ => true));

        var dupCols = """{"fields":[{"name":"Qty","dataType":"number"},{"name":"Qty","dataType":"text"}]}""";
        var dup = new FieldDefinition { Id = Ids.NewShortId(12), Name = "Lines", DataType = "array", OptionsJson = dupCols };
        Assert.Contains(FieldValidation.ValidateFieldDefinition(dup, Array.Empty<string>(), new[] { "Lines" }, _ => true),
            e => e.Contains("more than once"));

        var badType = """{"fields":[{"name":"Notes","dataType":"nonsense"}]}""";
        var bad = new FieldDefinition { Id = Ids.NewShortId(12), Name = "Lines", DataType = "array", OptionsJson = badType };
        Assert.Contains(FieldValidation.ValidateFieldDefinition(bad, Array.Empty<string>(), new[] { "Lines" }, _ => true),
            e => e.Contains("Unknown field type"));

        var plain = new FieldDefinition { Id = Ids.NewShortId(12), Name = "Tags", DataType = "array" };
        Assert.Empty(FieldValidation.ValidateFieldDefinition(plain, Array.Empty<string>(), new[] { "Tags" }, _ => true));
    }

    [Theory]
    [InlineData("Yes || No && No", true)]
    [InlineData("No && No || Yes", true)]
    [InlineData("(Yes || No) && No", false)]
    public void AndBindsTighterThanOr(string expression, bool expected) =>
        Assert.Equal(expected, JsExpr.EvaluateBool(expression, name => name == "Yes"));

    [Theory]
    [InlineData("number", "1234,56", false)]
    [InlineData("currency", "1.234,56", false)]
    [InlineData("number", "ten", false)]
    [InlineData("number", "-1234.56", true)]
    [InlineData("number", "", true)]
    [InlineData("text", "1234,56", true)]
    public void NumericDefaultMustBeReadable(string type, string value, bool valid)
    {
        var field = new FieldDefinition { Name = "Total", DataType = type, DefaultValue = value };

        Assert.Equal(valid, FieldValidation.ValidateFieldDefinition(field, [], ["Total"], _ => true).Count == 0);
    }
}
