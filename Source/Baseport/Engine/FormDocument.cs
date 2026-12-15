using System.Text.Json;

namespace Baseport;

// Table, kind, publication state and revisions belong to the server.
internal sealed record FormDocument(
    int Version,
    string Title,
    string Description,
    IReadOnlyList<string> Actions,
    bool IsReadOnly,
    JsonElement Layout,
    JsonElement Config)
{
    internal static FormDocument Generate(TableDefinition table, string kind, string title)
    {
        var fields = table.Fields.Where(FormPlan.Readable)
            .OrderBy(f => f.Position).ThenBy(f => f.Id);
        if (kind == FormKinds.List)
            return new(1, title, "", [], true, JsonSerializer.SerializeToElement(new { rows = Array.Empty<object>() }),
                JsonSerializer.SerializeToElement(new { columns = fields.Take(6).Select(f => f.Name) }));

        var rows = fields.Where(FormPlan.Editable).Select(f => new
        {
            id = Ids.NewShortId(12), t = "row",
            cols = new[] { new { t = "col", w = 12, items = new[] { f.Name } } }
        });
        return new(1, title, "", [FormActions.Submit], false,
            JsonSerializer.SerializeToElement(new { rows }), JsonSerializer.SerializeToElement(new { }));
    }

    internal static FormDocument Current(FormConfig form) => form.DraftJson is { } draft
        ? JsonSerializer.Deserialize<FormDocument>(draft, JsonSerializerOptions.Web)!
        : new(1, form.Title, form.Description, form.Kind == FormKinds.List ? [] : FormActions.Parse(form.Actions),
            form.IsReadOnly, JsonSerializer.Deserialize<JsonElement>(form.LayoutJson), JsonSerializer.Deserialize<JsonElement>(form.ConfigJson));

    internal bool IsWellFormed(string kind) =>
        Version == 1 && Title is not null && Description is not null && Actions is not null &&
        (kind == FormKinds.List ? Actions.Count == 0 : Actions.Count is 1 or 2 && Actions.All(FormActions.All.Contains) && Actions.Distinct().Count() == Actions.Count) &&
        Config.ValueKind == JsonValueKind.Object &&
        (Layout.ValueKind == JsonValueKind.Array || Layout.ValueKind == JsonValueKind.Object &&
            Layout.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array);

    internal FormConfig Candidate(FormConfig form)
    {
        var candidate = new FormConfig { Id = form.Id, TableId = form.TableId, Kind = form.Kind, IsPublished = false };
        ApplyTo(candidate);
        return candidate;
    }

    internal void ApplyTo(FormConfig form)
    {
        form.Title = Title.Trim();
        form.Description = Description;
        form.Actions = FormActions.Serialize(Actions);
        form.IsReadOnly = IsReadOnly;
        form.LayoutJson = Layout.GetRawText();
        form.ConfigJson = Config.GetRawText();
    }
}
