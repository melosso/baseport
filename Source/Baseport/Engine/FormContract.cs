using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

internal sealed record FormDiagnostic(string Code, string ComponentId, string Path, string Message);

// Only opaque identities and fingerprints cross the editor boundary. Credentials, rule
// expressions, upstream URLs and workflow bodies stay on the owning table or action.
internal sealed record FormContract(
    string Audience, bool IsReadOnly, FormMethods Operations,
    IReadOnlyList<FormContract.Binding> Bindings, IReadOnlyList<FormContract.Destination> Destinations,
    IReadOnlyList<FormContract.Workflow> Workflows, string Permissions,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Related = null)
{
    internal sealed record Binding(string TableId, string FieldId, string PublicName, string DataType, string ComponentId,
        string Path, bool Hidden, bool ReadOnly, string? Target, string? OptionsVersion, string? Storage = null)
    {
        internal static Binding From(FieldDefinition field, string component, string path)
        {
            var type = FieldValidation.NormalizeType(field.DataType) ?? field.DataType;
            return new(field.TableId, field.Id, field.Name, type, component, path, field.IsHidden, field.IsReadOnly,
                type == "reference" ? FieldValidation.RefTableId(field.OptionsJson) : null,
                type is "json" or "array" or "select" or "multiselect" ? ActionRunner.Hash(field.OptionsJson) : null);
        }
    }

    internal sealed record Destination(string TableId, string Scope, string? WriteMethod, string? WriteVersion, string? ReadVersion)
    {
        internal static Destination From(TableDefinition table, bool submit, bool read) =>
            new(table.Id, table.ScopeField, submit ? table.IsProxy ? table.ProxyMethod : "local" : null,
                submit && table.IsProxy ? ActionRunner.Hash(table.ProxyUrl) : null,
                read ? table.IsProxy ? ActionRunner.Hash(table.ProxyReadUrl + "\n" + table.ProxyQueryJson) : "local" : null);
    }

    internal sealed record Workflow(string TableId, string ActionId, string Version, string Trigger = ActionTriggers.OnCreate);

    internal static async Task<Workflow[]> WorkflowsAsync(AppDbContext db, IEnumerable<Destination> destinations, bool updates, CancellationToken ct)
    {
        var ids = destinations.Where(d => d.WriteMethod == "local").Select(d => d.TableId).ToArray();
        if (ids.Length == 0) return [];
        // Versioned automations are reviewed and published on their own, so a live form does not block their next version.
        var actions = await db.Actions.AsNoTracking().Where(a => ids.Contains(a.TableId) && a.IsEnabled && !a.StepsJson.StartsWith("{") && (updates || a.TriggerKind == ActionTriggers.OnCreate))
            .OrderBy(a => a.Id).Select(a => new { a.Id, a.TableId, a.StepsJson, a.TriggerKind }).ToListAsync(ct);
        return actions.Select(a => new Workflow(a.TableId, a.Id, ActionRunner.Hash(a.StepsJson), a.TriggerKind)).ToArray();
    }

    internal static FormContract? Read(string? json) => json == null ? null : JsonSerializer.Deserialize<FormContract>(json, JsonSerializerOptions.Web);
    internal string Json() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    internal IEnumerable<string> Changes(FormContract? previous)
    {
        if (previous == null || !Bindings.Select(b => b with { Storage = null }).SequenceEqual(previous.Bindings.Select(b => b with { Storage = null }))) yield return "fields";
        if (!(Related ?? []).SequenceEqual(previous?.Related ?? [])) yield return "related forms";
        if (!Stored(this).SequenceEqual(Stored(previous))) yield return "file storage";
        if (previous == null || Audience != previous.Audience || IsReadOnly != previous.IsReadOnly || Permissions != previous.Permissions)
            yield return "permissions";
        if (previous == null || !Destinations.SequenceEqual(previous.Destinations)) yield return "destinations";
        if (previous == null || Operations != previous.Operations || !Workflows.SequenceEqual(previous.Workflows)) yield return "actions";
    }

    private static IEnumerable<(string, string?)> Stored(FormContract? contract) =>
        contract?.Bindings.Where(b => b.Storage != null).Select(b => (b.FieldId, b.Storage)).Distinct().Order() ?? Enumerable.Empty<(string, string?)>();

    internal async Task<bool> IsCurrentAsync(AppDbContext db, TableDefinition root, CancellationToken ct)
    {
        var ids = Destinations.Where(d => d.TableId != root.Id).Select(d => d.TableId).ToArray();
        var tables = ids.Length == 0 ? [] : await db.Tables.AsNoTracking().Include(t => t.Fields)
            .Where(t => ids.Contains(t.Id)).ToListAsync(ct);
        tables.Add(root);
        foreach (var destination in Destinations)
        {
            var table = tables.Find(t => t.Id == destination.TableId);
            if (table == null || destination != Destination.From(table, destination.WriteMethod != null, destination.ReadVersion != null)) return false;
            foreach (var binding in Bindings.Where(b => b.TableId == table.Id))
            {
                var field = table.Fields.Find(f => f.Id == binding.FieldId);
                if (field == null || binding with { Storage = null } != Binding.From(field, binding.ComponentId, binding.Path)) return false;
                if (binding.Path.EndsWith(".label", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(field.ReadRule)) return false;
                if (binding.Path.EndsWith(".refField", StringComparison.Ordinal) && (Operations.Lookup || Operations.View) && !string.IsNullOrWhiteSpace(field.ReadRule)) return false;
            }
            if ((Operations.Submit || table.Id != root.Id) && destination.WriteMethod != null && table.Fields.Any(f => NeedsInput(f) && f.Name != table.ScopeField &&
                !Bindings.Any(b => b.FieldId == f.Id && (b.Path is "config.ownerField" or "config." + RelatedForm.ParentField || b.Path.StartsWith("layout.", StringComparison.Ordinal))))) return false;
        }
        foreach (var storage in Bindings.Where(b => b.Storage is not (null or FormFiles.Database)).Select(b => b.Storage!).Distinct())
            if (await FormFiles.PolicyAsync(db, storage, ct) == null) return false;
        return Workflows.SequenceEqual(await WorkflowsAsync(db, Destinations, Operations.Update, ct));
    }

    internal string? LabelOf(FieldDefinition field)
    {
        var target = FieldValidation.RefTableId(field.OptionsJson);
        return Bindings.Where(b => b.FieldId == field.Id && Labelled(b.Path))
            .Select(b => Bindings.FirstOrDefault(l => l.TableId == target && l.Path == b.Path + ".label")?.FieldId).FirstOrDefault(id => id != null);
    }

    // The places where a visitor reads or picks a reference, so its label is part of the review.
    internal static bool Labelled(string path) => path.StartsWith("layout.", StringComparison.Ordinal) || Shown(path);

    internal static bool Shown(string path) =>
        path.StartsWith("config.columns[", StringComparison.Ordinal) || path.StartsWith("config.resultFields[", StringComparison.Ordinal);

    internal static bool NeedsInput(FieldDefinition field) => field.IsRequired && !field.IsHidden &&
        !FieldTypes.Of(field).Computed && string.IsNullOrWhiteSpace(field.DefaultValue) && FieldValidation.NormalizeType(field.DataType) != "slug";

    // Called after saving the proposed schema inside the same immediate transaction.
    internal static async Task<string?> ConflictAsync(AppDbContext db, string tableId, CancellationToken ct)
    {
        var forms = await db.FormConfigs.AsNoTracking().Where(f => f.IsPublished &&
            (f.TableId == tableId || (f.ContractJson != null && f.ContractJson.Contains(tableId)) || f.LayoutJson.Contains(tableId))).ToListAsync(ct);
        foreach (var form in forms)
        {
            var root = await db.Tables.AsNoTracking().Include(t => t.Fields).SingleOrDefaultAsync(t => t.Id == form.TableId, ct);
            if (root == null || Read(form.ContractJson) is { } contract && !await contract.IsCurrentAsync(db, root, ct) ||
                (await FormEndpoints.ValidateDefinitionAsync(db, form, root, ct)).Count != 0)
                return $"Published form '{form.Title}' depends on this configuration. Change or unpublish the form first.";
        }
        return await PortalAccess.ConflictAsync(db, tableId, ct) ?? await ActionEngine.ConflictAsync(db, tableId, ct);
    }
}
