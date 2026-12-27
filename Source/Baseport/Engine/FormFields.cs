using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

// Keeps drafts and offline forms in step with a table. FormContract.ConflictAsync protects the live versions.
internal static class FormFields
{
    private static readonly string[] RootKeys = ["ownerField", "statusField", RelatedForm.ParentField, "sortField"];
    private static readonly string[] RootLists = ["matchFields", "resultFields", "columns", "searchFields"];

    internal static async Task RenameAsync(AppDbContext db, TableDefinition table, string from, string to, CancellationToken ct)
    {
        var references = (await db.Fields.AsNoTracking().Where(f => f.OptionsJson.Contains(table.Id)).ToListAsync(ct))
            .Where(f => FieldValidation.NormalizeType(f.DataType) == "reference" && FieldValidation.RefTableId(f.OptionsJson) == table.Id)
            .Select(f => (f.TableId, f.Name)).ToHashSet();
        var rename = new Rename(table.Id, from, to, references);
        foreach (var form in await EditableAsync(db, ct))
        {
            var changed = false;
            if (form.DraftJson != null && rename.Apply(form.TableId, Read(form, draft: true)) is { } draft)
            {
                form.DraftJson = JsonSerializer.Serialize(draft, JsonSerializerOptions.Web);
                changed = true;
            }
            if (!form.IsReleased && rename.Apply(form.TableId, Read(form, draft: false)) is { } offline)
            {
                form.LayoutJson = offline.Layout.GetRawText();
                form.ConfigJson = offline.Config.GetRawText();
                if (offline.Contract != null) form.ContractJson = offline.Contract.Json();
                changed = true;
            }
            // An editor that is still open holds the old name, so its next save has to be refused.
            if (changed) form.EditRevision = Ids.NewShortId(12);
        }
    }

    internal static async Task<IReadOnlyList<string>> UsedByAsync(AppDbContext db, TableDefinition table, FieldDefinition field, CancellationToken ct)
    {
        var titles = new List<string>();
        foreach (var form in await EditableAsync(db, ct))
        {
            if (Read(form, draft: form.DraftJson != null) is not { } document || !document.IsWellFormed(form.Kind)) continue;
            if (form.TableId != table.Id && !document.Layout.GetRawText().Contains(table.Id, StringComparison.Ordinal) &&
                !document.Config.TryGetProperty("pricing", out _)) continue;
            var root = await db.Tables.AsNoTracking().Include(t => t.Fields).SingleAsync(t => t.Id == form.TableId, ct);
            var review = await FormReview.ResolveAsync(db, form, root, document, ct);
            // Baseport picks a reference label itself, and the scope check names its own field.
            if (review.Proposed.Bindings.Any(b => b.FieldId == field.Id && !b.Path.EndsWith(".label", StringComparison.Ordinal) &&
                !b.Path.StartsWith("contract.", StringComparison.Ordinal))) titles.Add(form.Title);
        }
        return titles;
    }

    private static Task<List<FormConfig>> EditableAsync(AppDbContext db, CancellationToken ct) =>
        db.FormConfigs.Where(f => f.DraftJson != null || !f.IsPublished && !f.IsReleasedToApps).OrderBy(f => f.Title).ToListAsync(ct);

    private static FormDocument? Read(FormConfig form, bool draft)
    {
        try { return draft ? JsonSerializer.Deserialize<FormDocument>(form.DraftJson!, JsonSerializerOptions.Web) : FormDocument.Published(form); }
        catch (JsonException) { return null; }
    }

    private sealed record Rename(string TableId, string From, string To, IReadOnlySet<(string TableId, string Name)> References)
    {
        internal FormDocument? Apply(string rootId, FormDocument? document)
        {
            if (document == null || JsonNode.Parse(document.Layout.GetRawText()) is not { } layout ||
                JsonNode.Parse(document.Config.GetRawText()) is not JsonObject config) return null;
            var before = (layout.ToJsonString(), config.ToJsonString());
            var rows = layout as JsonArray ?? (layout as JsonObject)?["rows"] as JsonArray ?? [];
            var settings = (layout as JsonObject)?["fieldSettings"] as JsonObject;
            var isRoot = rootId == TableId;

            // References are looked up by their stored name, so this runs before the names change.
            foreach (var (name, value) in settings ?? [])
                if (References.Contains((rootId, name))) Value(value as JsonObject, "referenceLabel");
            if (config["pricing"] is JsonObject pricing)
            {
                var lines = rows.OfType<JsonObject>().FirstOrDefault(r => Text(r["id"]) == Text(pricing["component"])) is { } block ? Text(block["table"]) : null;
                if (lines != null && References.Contains((lines, Text(pricing["product"]) ?? ""))) Values(pricing, "price", "available", "multiple");
                if (lines == TableId) Values(pricing, "product", "quantity", "linePrice", "lineTotal");
                if (isRoot) Values(pricing, "subtotal", "discount", "tax", "total");
            }

            foreach (var row in rows.OfType<JsonObject>().Where(r => Text(r["t"]) == "child_table" && Text(r["table"]) == TableId))
            {
                Value(row, "refField");
                Items(row["columns"]);
            }
            if (isRoot)
            {
                foreach (var row in rows)
                    if (row is JsonObject item) Row(item);
                    else Items(row);
                Key(settings);
                Values(config, RootKeys);
                foreach (var key in RootLists) Items(config[key]);
                Expression(config, "onSuccessRedirect");
                foreach (var filter in Objects(config["filters"])) Value(filter, "field");
                foreach (var action in Objects(config["actions"])) Expression(action, "hrefExpr");
                if (config["renderers"] is JsonObject renderers)
                {
                    foreach (var name in renderers.Select(r => r.Key).ToArray()) Expression(renderers, name);
                    Key(renderers);
                }
            }

            var contract = Apply(document.Contract);
            if (contract == document.Contract && before == (layout.ToJsonString(), config.ToJsonString())) return null;
            return document with
            {
                Layout = JsonSerializer.SerializeToElement(layout),
                Config = JsonSerializer.SerializeToElement(config),
                Contract = contract
            };
        }

        private FormContract? Apply(FormContract? contract) =>
            contract == null || !contract.Bindings.Any(b => b.TableId == TableId && b.PublicName == From) ? contract : contract with
            {
                Bindings = [.. contract.Bindings.Select(b => b.TableId == TableId && b.PublicName == From ? b with { PublicName = To } : b)],
                Destinations = [.. contract.Destinations.Select(d => d.TableId == TableId && d.Scope == From ? d with { Scope = To } : d)]
            };

        private void Row(JsonObject row)
        {
            foreach (var key in new[] { "expr", "hrefExpr", "showIf" }) Expression(row, key);
            if (Text(row["t"]) == "line_items") Value(row, "field");
            foreach (var column in Objects(row["cols"])) Items(column["items"]);
            foreach (var nested in Objects(row["rows"]).Concat(Objects(row["buttons"]))) Row(nested);
        }

        private void Values(JsonObject target, params string[] keys)
        {
            foreach (var key in keys) Value(target, key);
        }

        private void Value(JsonObject? target, string key)
        {
            if (target != null && Text(target[key]) == From) target[key] = To;
        }

        private void Items(JsonNode? node)
        {
            if (node is not JsonArray items) return;
            for (var i = 0; i < items.Count; i++)
                if (Text(items[i]) == From) items[i] = To;
        }

        private void Expression(JsonObject target, string key)
        {
            if (Text(target[key]) is { Length: > 0 } text) target[key] = JsExpr.RenameField(text, From, To);
        }

        private void Key(JsonObject? target)
        {
            if (target == null || !target.TryGetPropertyValue(From, out var value)) return;
            target.Remove(From);
            target[To] = value;
        }

        private static IEnumerable<JsonObject> Objects(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>();

        private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }
}
