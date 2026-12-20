using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Baseport;

// Visitor methods are independent of /api/v1 record access and of the upstream write verb.
internal readonly record struct FormMethods(bool Submit, bool Lookup, bool List, bool View = false, bool Update = false)
{
    internal static FormMethods For(FormConfig form)
    {
        if (form.Kind == FormKinds.List) return new(false, false, true);
        if (form.Kind != FormKinds.Form) return default;
        var actions = form.Actions.Split(',', StringSplitOptions.TrimEntries);
        if (!actions.All(FormActions.All.Contains)) return default;
        return new(!form.IsReadOnly && actions.Contains(FormActions.Submit), actions.Contains(FormActions.Lookup), false,
            actions.Contains(FormActions.View), !form.IsReadOnly && actions.Contains(FormActions.Update));
    }

    internal string? ProxyProblem(TableDefinition table)
    {
        if (!table.IsProxy) return null;
        if ((Lookup || List) && !ProxyQuery.CanRead(table))
            return "Lookup and list forms require a GET read endpoint on the proxy table.";
        if (Submit && (string.IsNullOrWhiteSpace(table.ProxyUrl) || table.ProxyMethod is not ("POST" or "PUT" or "PATCH")))
            return "Submission requires a POST, PUT or PATCH write endpoint on the proxy table.";
        return null;
    }
}

// Layout membership is independent of the table's editable fields and the lookup's result columns.
internal sealed record FormPlan(IReadOnlyDictionary<string, string?> Bindings, IReadOnlyList<FormPlan.Child> Children)
{
    internal sealed record Child(string TableId, string Reference, IReadOnlyList<string> Columns, string? Id, string? Condition,
        string? Form = null, string? Release = null, int? Min = null, int? Max = null)
    {
        internal const int MaxRows = RecordTransactions.MaxOperations - 1;

        internal string? CountProblem(int rows) =>
            rows < Min ? Min == 1 ? "Add at least one row." : $"Add at least {Min} rows."
            : rows > Max ? Max == 1 ? "Add only one row." : $"Add at most {Max} rows." : null;

        // Old snapshots have no component IDs. Give the current embed a stable address without changing those snapshots.
        internal string ComponentId { get; } = Id ?? LegacyId(TableId);

        internal static string LegacyId(string tableId) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(tableId)))[..12];
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Settings(string? Label, string? HelpText, string? DefaultValue, bool Required, bool ReadOnly, string? ReferenceLabel, string? Bucket);

    private JsonElement FieldSettings { get; init; }
    private readonly HashSet<string> _requiredWhenVisible = [];
    private HashSet<string> Conditions { get; init; } = [];

    internal Dictionary<string, List<string>> ConditionInputs()
    {
        var names = Bindings.Keys.ToArray();
        return Conditions.ToDictionary(expr => expr, expr => JsExpr.Validate(expr, names, condition: true).ReferencedFields);
    }

    internal FormDiagnostic? ConfigureFields(TableDefinition table, bool apply = false, FormContract? contract = null)
    {
        if (FieldSettings.ValueKind == JsonValueKind.Undefined) return null;
        if (FieldSettings.ValueKind != JsonValueKind.Object)
            return new("settings.invalid", table.Id, "layout.fieldSettings", "Use named field settings.");

        foreach (var item in FieldSettings.EnumerateObject())
        {
            FormDiagnostic Invalid(string message)
            {
                var row = contract?.Bindings.FirstOrDefault(b => b.TableId == table.Id && b.PublicName == item.Name &&
                    b.Path.Contains(".items[", StringComparison.Ordinal));
                return new("settings.invalid", row?.ComponentId ?? table.Id, "layout.fieldSettings." + item.Name,
                    $"{item.Name}: {message}");
            }
            var field = table.Fields.Find(f => f.Name == item.Name);
            if (field == null || !Renders(field)) return Invalid("Select a field in the layout.");
            Settings? settings;
            try { settings = item.Value.Deserialize<Settings>(JsonSerializerOptions.Web); }
            catch (JsonException) { return Invalid("Check the field settings."); }
            if (settings == null || settings.Label?.Length > 128 || settings.HelpText?.Length > 512 || settings.DefaultValue?.Length > 1024)
                return Invalid("Check the label, help text and default length.");
            var type = FieldTypes.Of(field);
            if (settings.ReferenceLabel != null && type.Name != "reference")
                return Invalid("Select a label only for a reference.");
            if (settings.Bucket != null && (type.Name != "file" || table.IsProxy || !Editable(field)))
                return Invalid("Select a bucket only for an editable file field on a local table.");
            if (settings.DefaultValue is { } value)
            {
                if (type.Name == "boolean" && value is not ("true" or "false"))
                    return Invalid("Select true or false as the default.");
                if (!Editable(field) || type.Secret || type.Shape != FieldShape.Scalar || type.Name is "file" or "reference" or "slug" ||
                    field.Name == table.ScopeField || !string.IsNullOrEmpty(field.WriteRule) || Bindings[field.Name] != null)
                    return Invalid("Use the table default for this field.");
                var errors = FieldValidation.ValidateFieldValue(field, RecordEngine.CoerceText(field.DataType, value), (_, _) => false);
                if (errors.Count != 0) return Invalid(errors[0]);
            }
            if (settings.Required && !Editable(field))
                return Invalid("Only editable fields can require an answer.");
            if ((field.IsRequired || settings.Required) && settings.ReadOnly && string.IsNullOrWhiteSpace(settings.DefaultValue ?? field.DefaultValue))
                return Invalid("A required read-only field needs a default.");
            if (!apply) continue;
            // Only detached request fields are changed. The table and its other forms retain their own rules.
            field.Label = settings.Label ?? field.Label;
            field.HelpText = settings.HelpText ?? field.HelpText;
            field.DefaultValue = settings.DefaultValue ?? field.DefaultValue;
            if (settings.Required && !field.IsRequired && Bindings[field.Name] != null)
                _requiredWhenVisible.Add(field.Name);
            field.IsRequired |= settings.Required;
            field.IsReadOnly |= settings.ReadOnly;
        }
        return null;
    }

    internal bool RequiresSubmission => Children.Any(c => c.Id is not null);

    internal static FormPlan? Read(string json)
    {
        JsonElement layout;
        try { layout = JsonElement.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false }); }
        catch (JsonException) { return null; }

        var rows = layout.ValueKind == JsonValueKind.Object && layout.TryGetProperty("rows", out var items) ? items : layout;
        if (rows.ValueKind != JsonValueKind.Array) return null;
        var bindings = new Dictionary<string, string?>(StringComparer.Ordinal);
        var children = new List<Child>();
        var conditions = new HashSet<string>();
        string? Condition(JsonElement row)
        {
            var expression = Text(row, "showIf");
            if (expression != null) conditions.Add(expression);
            return expression;
        }

        foreach (var row in rows.EnumerateArray())
        {
            // Older embeds stored a two-dimensional array of field names.
            if (layout.ValueKind == JsonValueKind.Array && row.ValueKind == JsonValueKind.Array)
            {
                foreach (var name in Names(row).Where(n => n != "spacer"))
                    bindings.TryAdd(name, null);
                continue;
            }

            var condition = Condition(row);
            switch (Text(row, "t"))
            {
                case "group" or "row":
                    AddColumns(row, condition);
                    break;
                case "container":
                    foreach (var nested in ArrayOf(row, "rows"))
                        if (Text(nested, "t") == "row")
                            AddColumns(nested, Both(condition, Condition(nested)));
                    break;
                case "line_items" when Text(row, "field") is { } field:
                    bindings.TryAdd(field, condition);
                    break;
                case "child_table" when Text(row, "table") is { } table:
                    if (children.Any(c => c.TableId == table)) return null;
                    var columns = Property(row, "columns");
                    var names = Names(columns).ToArray();
                    if (columns.ValueKind != JsonValueKind.Undefined &&
                        (columns.ValueKind != JsonValueKind.Array || columns.GetArrayLength() != names.Length)) return null;
                    var id = Text(row, "id");
                    if (Property(row, "id").ValueKind != JsonValueKind.Undefined &&
                        (id is not { Length: 12 } || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))) return null;
                    if (!Limit(row, "min", 0, out var min) || !Limit(row, "max", 1, out var max) || min > max) return null;
                    var child = new Child(table, Text(row, "refField") ?? "", names, id, condition, Text(row, "form"), Text(row, "release"), min, max);
                    if (child.Form == null != (child.Release == null)) return null;
                    if (children.Any(c => c.ComponentId == child.ComponentId)) return null;
                    children.Add(child);
                    break;
            }
        }
        return new FormPlan(bindings.AsReadOnly(), children.AsReadOnly()) { FieldSettings = Property(layout, "fieldSettings"), Conditions = conditions };

        void AddColumns(JsonElement row, string? condition)
        {
            foreach (var col in ArrayOf(row, "cols"))
                foreach (var name in Names(Property(col, "items")))
                    bindings.TryAdd(name, condition);
        }
    }

    private static bool Limit(JsonElement row, string name, int lowest, out int? value)
    {
        value = null;
        var property = Property(row, name);
        if (property.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return true;
        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out var number) || number < lowest || number > Child.MaxRows) return false;
        value = number;
        return true;
    }

    private static JsonElement Property(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement obj, string name) =>
        Property(obj, name) is { ValueKind: JsonValueKind.String } value && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString() : null;

    private static IEnumerable<JsonElement> ArrayOf(JsonElement obj, string name) =>
        Property(obj, name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    private static IEnumerable<string> Names(JsonElement array) =>
        array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).Where(s => s.Length > 0)
            : [];

    private static string? Both(string? parent, string? child) =>
        parent is null ? child : child is null ? parent : $"({parent}) && ({child})";

    internal Child? ChildFor(string tableId) => Children.FirstOrDefault(c => c.TableId == tableId);

    internal bool Empty => Bindings.Count == 0 && Children.Count == 0;

    // Evaluate dependencies first, regardless of visual order. A value from an inactive
    // input must never make a second input writable.
    internal IReadOnlyList<(string Name, List<string> Dependencies)>? ConditionOrder()
    {
        var names = Bindings.Keys.ToArray();
        var pending = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (name, expression) in Bindings)
        {
            if (expression is null) continue;
            var result = JsExpr.Validate(expression, names, condition: true);
            if (!result.Valid) return null;
            pending.Add(name, result.ReferencedFields);
        }

        var order = new List<(string, List<string>)>();
        while (pending.Count > 0)
        {
            var ready = pending.Where(p => !p.Value.Any(pending.ContainsKey)).Select(p => p.Key).ToArray();
            if (ready.Length == 0) return null;
            foreach (var name in ready)
            {
                order.Add((name, pending[name]));
                pending.Remove(name);
            }
        }
        return order;
    }

    internal static bool HasAnswer(JsonNode? value) => value != null &&
        !(value is JsonValue scalar && scalar.TryGetValue<string>(out var text) && string.IsNullOrWhiteSpace(text)) &&
        value is not JsonArray { Count: 0 };

    internal bool ChildActive(Child child, JsonObject values)
    {
        if (child.Condition == null) return true;
        var check = JsExpr.Validate(child.Condition, Bindings.Keys.ToArray(), condition: true);
        if (!check.Valid || check.ReferencedFields.Any(key => !HasAnswer(values[key]))) return false;
        try { return JsExpr.EvaluateBool(child.Condition, key => values[key]); }
        catch (Exception ex) when (ex is FormatException or ArgumentException or ArithmeticException) { return false; }
    }

    internal bool ApplyConditions(JsonObject values, List<FieldDefinition> inputs, bool editing = false)
    {
        var order = ConditionOrder();
        if (order is null) return false;
        if (order.Count == 0) return true;
        if (!editing) RecordEngine.ApplyDefaults(inputs, values);
        try
        {
            foreach (var (name, dependencies) in order)
            {
                var active = dependencies.All(key => HasAnswer(values[key])) && JsExpr.EvaluateBool(Bindings[name]!, key => values[key]);
                if (!active) values.Remove(name);
                // Only relax a form-added requirement on this request's detached fields. Rows share those fields, so set it both ways.
                if (_requiredWhenVisible.Contains(name) && inputs.Find(f => f.Name == name) is { } field)
                    field.IsRequired = active;
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or ArithmeticException) { return false; }
        return true;
    }

    internal bool Renders(FieldDefinition field) =>
        Bindings.ContainsKey(field.Name) && !field.IsHidden && FieldValidation.NormalizeType(field.DataType) != "derived";

    internal static bool Editable(FieldDefinition field) =>
        !field.IsHidden && !field.IsReadOnly && !FieldTypes.Of(field).Computed;

    internal static bool Readable(FieldDefinition field) => !field.IsHidden && !FieldTypes.Of(field).Secret;

    internal static void KeepInputs(JsonObject values, IReadOnlyList<FieldDefinition> inputs)
    {
        var allowed = inputs.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var name in values.Select(p => p.Key).Where(n => !allowed.Contains(n)).ToArray())
            values.Remove(name);
    }
}
