using System.Text.Json;
using System.Text.Json.Nodes;

namespace Baseport;

// Table, kind, publication state and revisions belong to the server.
internal sealed record FormDocument(
    int Version,
    string Title,
    string Description,
    IReadOnlyList<string> Actions,
    bool IsReadOnly,
    JsonElement Layout,
    JsonElement Config,
    FormContract? Contract = null,
    bool NeedsReview = false,
    string? Distribution = null)
{
    internal static FormDocument Generate(TableDefinition table, string kind, string title, string? owner = null)
    {
        var fields = table.Fields.Where(f => FormPlan.Readable(f) && f.Name != owner)
            .OrderBy(f => f.Position).ThenBy(f => f.Id);
        if (kind == FormKinds.List)
            return new(1, title, "", [], true, JsonSerializer.SerializeToElement(new { rows = Array.Empty<object>() }),
                JsonSerializer.SerializeToElement(new { columns = fields.Take(6).Select(f => f.Name) }));

        var rows = fields.Where(f => FormPlan.Editable(f) && (!FreeForm(f) || FormContract.NeedsInput(f))).Select(f => new
        {
            id = Ids.NewShortId(12),
            t = "row",
            cols = new[] { new { t = "col", w = 12, items = new[] { f.Name } } }
        });
        return new(1, title, "", [FormActions.Submit], false,
            JsonSerializer.SerializeToElement(new { rows }), JsonSerializer.SerializeToElement(new { }));
    }

    // Visitors would have to type JSON.
    private static bool FreeForm(FieldDefinition field) =>
        FieldTypes.Of(field).Name == "json" && FieldValidation.NestedFields(field.OptionsJson).Count == 0;

    internal static FormDocument Current(FormConfig form) => (form.DraftJson is { } draft
        ? JsonSerializer.Deserialize<FormDocument>(draft, JsonSerializerOptions.Web) ?? throw new JsonException("Invalid draft.")
        : Published(form)).WithChildIds();

    internal static FormDocument Published(FormConfig form) =>
        new FormDocument(1, form.Title, form.Description, form.Kind == FormKinds.List ? [] : FormActions.Parse(form.Actions),
            form.IsReadOnly, JsonSerializer.Deserialize<JsonElement>(form.LayoutJson), JsonSerializer.Deserialize<JsonElement>(form.ConfigJson),
            FormContract.Read(form.ContractJson), NeedsReview: form.ContractJson == "null", Distribution: form.Distribution);

    internal FormDocument WithChildIds() => Layout.ValueKind is JsonValueKind.Array or JsonValueKind.Object
        ? this with { Layout = WithChildIds(Layout) } : this;

    internal static JsonElement WithChildIds(JsonElement layout)
    {
        JsonNode? copy;
        try { copy = JsonNode.Parse(layout.GetRawText(), documentOptions: new() { AllowDuplicateProperties = false }); }
        catch (JsonException) { return layout; }
        var rows = copy as JsonArray ?? (copy as JsonObject)?["rows"] as JsonArray;
        if (rows is null) return layout;

        var changed = false;
        foreach (var row in rows.OfType<JsonObject>())
        {
            if (row["t"]?.ToString() != "child_table" || row.ContainsKey("id")) continue;
            row["id"] = row["table"] is JsonValue value && value.TryGetValue<string>(out var table)
                ? FormPlan.Child.LegacyId(table) : Ids.NewShortId(12);
            changed = true;
        }
        return changed ? JsonSerializer.SerializeToElement(copy) : layout;
    }

    internal bool IsWellFormed(string kind) =>
        Version == 1 && (Distribution == null || FormDistribution.IsKnown(Distribution)) && Title is not null && Description is not null && Actions is not null &&
        (kind == FormKinds.List ? Actions.Count == 0 : Actions.Count is >= 1 and <= 4 && Actions.All(FormActions.All.Contains) && Actions.Distinct().Count() == Actions.Count) &&
        Config.ValueKind == JsonValueKind.Object && Layout.ValueKind is JsonValueKind.Object or JsonValueKind.Array &&
        Title.Length <= 1024 && Description.Length <= 4096 && Bounded(Layout, Config) &&
        (Layout.ValueKind == JsonValueKind.Array || Layout.ValueKind == JsonValueKind.Object &&
            Layout.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array);

    private static bool Bounded(JsonElement layout, JsonElement config)
    {
        var count = 0;
        bool Visit(JsonElement element, int depth)
        {
            if (++count > 8192 || depth > 12) return false;
            if (element.ValueKind == JsonValueKind.Array)
                return element.GetArrayLength() <= 256 && element.EnumerateArray().All(item => Visit(item, depth + 1));
            if (element.ValueKind != JsonValueKind.Object) return true;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            return element.EnumerateObject().All(p => keys.Add(p.Name) && Visit(p.Value, depth + 1));
        }
        return System.Text.Encoding.UTF8.GetByteCount(layout.GetRawText()) + System.Text.Encoding.UTF8.GetByteCount(config.GetRawText()) <= 262144
            && Visit(layout, 0) && Visit(config, 0);
    }

    internal FormConfig Candidate(FormConfig form)
    {
        var candidate = new FormConfig { Id = form.Id, TableId = form.TableId, Kind = form.Kind, IsPublished = false, Distribution = form.Distribution };
        ApplyTo(candidate);
        return candidate;
    }

    internal void ApplyTo(FormConfig form)
    {
        form.ContractJson = Contract?.Json();
        form.Title = Title.Trim();
        form.Description = Description;
        form.Actions = FormActions.Serialize(Actions);
        form.IsReadOnly = IsReadOnly;
        form.LayoutJson = Layout.GetRawText();
        form.ConfigJson = Config.GetRawText();
        form.Distribution = Distribution ?? form.Distribution;
    }
}
