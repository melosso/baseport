using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

// A related form has no submission of its own. Its answers become rows of the form that contains it.
internal sealed record RelatedForm(FormConfig Form, TableDefinition Table, FormPlan Plan, FieldDefinition Parent)
{
    internal const string ParentField = "parentField";

    internal static string? ParentOf(FormConfig form) => QueryEngine.ParseConfig(form.ConfigJson)[ParentField]?.ToString();

    internal static string? Problem(FormConfig form, TableDefinition table)
    {
        var config = QueryEngine.ParseConfig(form.ConfigJson);
        if (!config.ContainsKey(ParentField)) return null;
        if (Reference(table, config[ParentField]) is not { } parent || table.IsProxy)
            return "Choose the reference field that links these rows to the containing form.";
        if (form.Distribution != FormDistribution.Apps) return "A form that is saved with another form cannot have its own link. Choose 'Only in apps'.";
        if (form.Kind != FormKinds.Form || form.Actions != FormActions.Submit || form.IsReadOnly)
            return "A form that is saved with another form supports only the submit action.";
        if (config["ownerField"] != null || config["pricing"] != null || !string.IsNullOrWhiteSpace(config["onSuccessRedirect"]?.ToString()))
            return "Set the owner, pricing and redirect on the containing form.";
        if (FormPlan.Read(form.LayoutJson) is not { } plan) return null;
        if (plan.Bindings.ContainsKey(parent.Name)) return $"Remove '{parent.Name}' from the layout. The containing form sets it.";
        if (plan.Children.Count > 0) return "A form that is saved with another form cannot contain related rows.";
        if (table.Fields.Any(f => plan.Bindings.ContainsKey(f.Name) && FieldValidation.NormalizeType(f.DataType) == "file"))
            return "Attach files to the containing form.";
        var layout = JsonNode.Parse(form.LayoutJson);
        if ((layout as JsonArray ?? layout?["rows"] as JsonArray)?.OfType<JsonObject>().Any(r => r.ContainsKey("step") || r["t"]?.ToString() is "button" or "button_bar") == true)
            return "Steps and buttons belong to the containing form.";
        return null;
    }

    private static FieldDefinition? Reference(TableDefinition table, JsonNode? name) =>
        table.Fields.Find(f => f.Name == name?.ToString() && f.Name != table.ScopeField && FieldValidation.NormalizeType(f.DataType) == "reference");

    internal static async Task<RelatedForm?> LoadAsync(AppDbContext db, string formId, string releaseId, CancellationToken ct)
    {
        if (await PortalAccess.SnapshotAsync(db, formId, releaseId, ct) is not { } form || ParentOf(form) is not { } name ||
            FormPlan.Read(form.LayoutJson) is not { } plan ||
            await db.Tables.AsNoTracking().Include(t => t.Fields).SingleOrDefaultAsync(t => t.Id == form.TableId, ct) is not { IsProxy: false } table ||
            Reference(table, name) is not { } parent || plan.ConfigureFields(table, apply: true) != null) return null;
        return new(form, table, plan, parent);
    }

    // Forms whose draft or live version contains this form. A live version stays on its pinned release.
    internal static Task<string[]> UsedByAsync(AppDbContext db, string formId, CancellationToken ct) =>
        db.FormConfigs.Where(f => f.Id != formId && (f.LayoutJson.Contains(formId) || f.DraftJson != null && f.DraftJson.Contains(formId)))
            .OrderBy(f => f.Title).Select(f => f.Title).ToArrayAsync(ct);
}
