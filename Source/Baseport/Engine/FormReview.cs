using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

internal sealed record FormReview(FormDocument Document, FormContract Proposed, IReadOnlyList<FormDiagnostic> Diagnostics)
{
    // Bind only the current snapshot. Older releases have no trustworthy schema history.
    // Keep ID-less child blocks on their legacy write protocol until the next publication.
    internal static async Task UpgradeAsync(AppDbContext db, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var forms = await db.FormConfigs.Where(f => f.ContractJson == null && (f.IsPublished || f.DraftJson == null) ||
            f.DraftJson != null && !f.DraftJson.Contains("\"contract\":")).ToListAsync(ct);
        foreach (var form in forms)
        {
            var root = await db.Tables.Include(t => t.Fields).SingleOrDefaultAsync(t => t.Id == form.TableId, ct);
            if (root == null) continue;
            if (form.ContractJson == null && (form.IsPublished || form.DraftJson == null))
            {
                var live = await UpgradeDocumentAsync(form, root, false);
                if (live?.Contract != null)
                {
                    form.ContractJson = live.Contract.Json();
                    form.LayoutJson = live.Layout.GetRawText();
                    form.ConfigJson = live.Config.GetRawText();
                    var release = await db.FormReleases.SingleOrDefaultAsync(r => r.FormId == form.Id &&
                        r.PublishedRevision == form.PublishedRevision, ct);
                    if (release != null) release.ContractJson ??= form.ContractJson;
                }
                else form.ContractJson = "null"; // unresolved snapshot stays closed pending review
            }
            if (form.DraftJson != null && await UpgradeDocumentAsync(form, root, true) is { } draft)
                form.DraftJson = JsonSerializer.Serialize(draft, JsonSerializerOptions.Web);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        async Task<FormDocument?> UpgradeDocumentAsync(FormConfig form, TableDefinition root, bool draft)
        {
            try
            {
                var doc = draft ? FormDocument.Current(form) : FormDocument.Published(form);
                if (doc == null || !doc.IsWellFormed(form.Kind) || doc.Contract != null) return null;
                var review = await ResolveAsync(db, form, root, doc, ct, legacy: !draft);
                return review.Diagnostics.Count == 0 ? review.Document : draft ? review.Document with { NeedsReview = true } : null;
            }
            catch (JsonException) { return null; }
        }
    }

    internal static async Task<FormReview> ResolveAsync(AppDbContext db, FormConfig form, TableDefinition root,
        FormDocument document, CancellationToken ct, bool legacy = false)
    {
        var issues = new List<FormDiagnostic>();
        var bindings = new List<FormContract.Binding>();
        var ids = new HashSet<string>();
        var related = new List<string>();
        var labels = new Dictionary<(string, string), string>();
        var prior = document.Contract;
        var methods = FormMethods.For(document.Candidate(form));
        var tables = new Dictionary<string, TableDefinition> { [root.Id] = root };
        var destinations = new Dictionary<string, FormContract.Destination>
        {
            [root.Id] = FormContract.Destination.From(root, methods.Submit || methods.Update, methods.Lookup || methods.List || methods.View)
        };
        var layout = JsonNode.Parse(document.Layout.GetRawText())!;
        var rows = layout as JsonArray ?? layout["rows"]!.AsArray();
        var config = JsonNode.Parse(document.Config.GetRawText())!.AsObject();
        var names = root.Fields.Select(f => f.Name).ToArray();

        void Bind(TableDefinition table, string name, string component, string path)
        {
            var fields = table.Fields.Where(f => f.Name == name).Take(2).ToArray();
            if (fields.Length != 1)
            {
                issues.Add(new("field.unresolved", component, path, $"Choose a unique existing field for '{name}'."));
                return;
            }
            var binding = FormContract.Binding.From(fields[0], component, path);
            if (prior?.Bindings.FirstOrDefault(b => b.TableId == table.Id && b.PublicName == name) is { } old &&
                old with { ComponentId = component, Path = path, Storage = null } != binding)
                issues.Add(new("field.changed", component, path, $"'{name}' changed. Review the field and save with rebind=true."));
            bindings.Add(binding);
        }

        void BindArray(TableDefinition table, JsonNode? array, string component, string path)
        {
            if (array is not JsonArray fields) return;
            for (var i = 0; i < fields.Count; i++)
                Bind(table, fields[i]?.ToString() ?? "", component, $"{path}[{i}]");
        }

        void Expression(JsonNode? value, string component, string path)
        {
            if (value is not JsonValue v || !v.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text)) return;
            var result = JsExpr.Validate(text, names, condition: path.EndsWith(".showIf", StringComparison.Ordinal));
            if (!result.Valid && path.EndsWith(".showIf", StringComparison.Ordinal))
                issues.Add(new("condition.invalid", component, path, "Check the row condition. " + result.Errors[0]));
            foreach (var name in result.ReferencedFields.Distinct())
                Bind(root, name, component, path);
        }

        string Identify(JsonObject block, string path)
        {
            if (!block.ContainsKey("id"))
                block["id"] = block["t"]?.ToString() == "child_table" && block["table"] is { } table
                    ? FormPlan.Child.LegacyId(table.ToString()) : Ids.NewShortId(12);
            var id = block["id"]?.ToString() ?? "";
            if (block["id"]?.GetValueKind() != JsonValueKind.String || id.Length != 12 ||
                !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') || !ids.Add(id))
                issues.Add(new("component.id", id, path + ".id", "Use a unique 12-character component ID."));
            return id;
        }

        void Visit(JsonObject row, string path)
        {
            var id = Identify(row, path);
            // A step only groups consecutive top-level blocks. Eligibility still belongs to each block.
            if (row.ContainsKey("step"))
            {
                if (row.Parent != rows || row["step"] is not JsonObject step)
                    issues.Add(new("step.invalid", id, path + ".step", "Start a step on a top-level row."));
                else if (step.Any(pair => pair.Key is not ("id" or "title")))
                    issues.Add(new("step.invalid", id, path + ".step", "Use only an ID and a title for a step. Set conditions on its rows."));
                else
                {
                    Identify(step, path + ".step");
                    if (step["title"] is not JsonValue title || !title.TryGetValue<string>(out var text) ||
                        string.IsNullOrWhiteSpace(text) || text.Length > 120)
                        issues.Add(new("step.title", id, path + ".step.title", "Enter a step title of up to 120 characters."));
                }
            }
            foreach (var key in new[] { "expr", "hrefExpr", "showIf" }) Expression(row[key], id, path + "." + key);
            if (row["t"]?.ToString() == "line_items") Bind(root, row["field"]?.ToString() ?? "", id, path + ".field");
            if (row["cols"] is JsonArray cols)
                for (var i = 0; i < cols.Count; i++)
                    if (cols[i] is JsonObject column) BindArray(root, column["items"], id, $"{path}.cols[{i}].items");
            foreach (var key in new[] { "rows", "buttons" })
                if (row[key] is JsonArray nested)
                    for (var i = 0; i < nested.Count; i++)
                        if (nested[i] is JsonObject child) Visit(child, $"{path}.{key}[{i}]");
        }

        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is JsonArray old && layout is JsonArray)
            {
                var cols = new JsonArray();
                foreach (var name in old)
                    cols.Add(new JsonObject
                    {
                        ["t"] = "col",
                        ["w"] = Math.Max(1, 12 / old.Count),
                        ["items"] = name?.ToString() == "spacer" ? new JsonArray() : new JsonArray(name?.DeepClone())
                    });
                rows[i] = new JsonObject { ["t"] = "row", ["cols"] = cols };
            }
            if (rows[i] is not JsonObject row) continue;
            var path = $"layout.rows[{i}]";
            var hadId = row.ContainsKey("id");
            Visit(row, path);
            if (row["t"]?.ToString() != "child_table") continue;
            var id = row["id"]?.ToString() ?? "";
            RelatedForm? subform = null;
            if (row["form"] is { } source)
            {
                subform = row["release"] is { } pin ? await RelatedForm.LoadAsync(db, source.ToString(), pin.ToString(), ct) : null;
                if (subform == null || FieldValidation.RefTableId(subform.Parent.OptionsJson) != root.Id || subform.Table.Id == root.Id)
                {
                    issues.Add(new("subform.unavailable", id, path + ".release", "This related form version was withdrawn or no longer fits. Choose another version."));
                    continue;
                }
                if (config["audience"]?.ToString() != "authenticated")
                    issues.Add(new("subform.audience", id, "config.audience", "A form that contains a related form requires sign-in."));
                related.Add(subform.Form.Id + ":" + row["release"]);
                // The pinned release decides what the rows contain. The layout mirrors it for bindings and pricing.
                row["table"] = subform.Table.Id;
                row["refField"] = subform.Parent.Name;
                row["columns"] = JsonSerializer.SerializeToNode(subform.Plan.Bindings.Keys);
                foreach (var name in subform.Plan.Bindings.Keys)
                    if (((JsonNode.Parse(subform.Form.LayoutJson) as JsonObject)?["fieldSettings"] as JsonObject)?[name]?["referenceLabel"]?.ToString() is { Length: > 0 } chosen)
                        labels[(subform.Table.Id, name)] = chosen;
            }
            foreach (var key in new[] { "min", "max" })
                if (row.ContainsKey(key) && (row[key] is not JsonValue limit || !limit.TryGetValue<int>(out var rowCount) || rowCount < (key == "min" ? 0 : 1) || rowCount > FormPlan.Child.MaxRows))
                    issues.Add(new("child.limit", id, path + "." + key, $"Enter a row limit from {(key == "min" ? 0 : 1)} to {FormPlan.Child.MaxRows}."));
            if (row["min"] is JsonValue low && row["max"] is JsonValue high && low.TryGetValue<int>(out var fewest) && high.TryGetValue<int>(out var most) && fewest > most)
                issues.Add(new("child.limit", id, path + ".min", "The minimum number of rows cannot exceed the maximum."));
            var tableId = row["table"]?.ToString() ?? "";
            var child = await db.Tables.AsNoTracking().Include(t => t.Fields).SingleOrDefaultAsync(t => t.Id == tableId, ct);
            if (child == null || child.IsProxy)
            {
                issues.Add(new("child.unavailable", id, path + ".table", "Choose a local child table."));
                continue;
            }
            tables[child.Id] = child;
            destinations[child.Id] = FormContract.Destination.From(child, methods.Submit || methods.Update, methods.Lookup || methods.View);
            var reference = row["refField"]?.ToString() ?? "";
            Bind(child, reference, id, path + ".refField");
            if (row["columns"] is null or JsonArray { Count: 0 })
            {
                var pinned = prior?.Bindings.Where(b => b.TableId == child.Id && b.ComponentId == id &&
                    b.Path.Contains(".columns[", StringComparison.Ordinal)).Select(b => b.PublicName).ToArray();
                row["columns"] = JsonSerializer.SerializeToNode(pinned is { Length: > 0 } ? pinned :
                    child.Fields.Where(f => f.Name != reference && FormPlan.Readable(f))
                        .OrderBy(f => f.Position).ThenBy(f => f.Id).Select(f => f.Name).ToArray());
            }
            BindArray(child, row["columns"], id, path + ".columns");
            if (methods.Submit || methods.Update)
                foreach (var field in child.Fields.Where(FormContract.NeedsInput))
                    if (field.Name != child.ScopeField && field.Name != reference && (!FormPlan.Editable(field) || !bindings.Any(b => b.FieldId == field.Id)))
                        issues.Add(new("child.required", id, path + ".columns", $"Include required field '{field.Name}' or provide a default."));
            if (legacy && !hadId) row.Remove("id");
        }
        foreach (var key in new[] { "ownerField", "statusField", RelatedForm.ParentField })
            if (config[key] is JsonValue field && field.TryGetValue<string>(out var name))
                Bind(root, name, form.Id, "config." + key);
        if (methods.Lookup)
            foreach (var key in new[] { "matchFields", "resultFields" }) BindArray(root, config[key], form.Id, "config." + key);
        if (methods.Submit) Expression(config["onSuccessRedirect"], form.Id, "config.onSuccessRedirect");
        if (methods.List)
        {
            if (config["searchFields"] is null or JsonArray { Count: 0 }) config["searchFields"] = config["columns"]?.DeepClone();
            foreach (var key in new[] { "columns", "searchFields" }) BindArray(root, config[key], form.Id, "config." + key);
            if (config["sortField"]?.ToString() is { Length: > 0 } sort) Bind(root, sort, form.Id, "config.sortField");
            if (config["filters"] is JsonArray filters)
                for (var i = 0; i < filters.Count; i++)
                    if (filters[i] is JsonObject filter) Bind(root, filter["field"]?.ToString() ?? "", form.Id, $"config.filters[{i}].field");
            if (config["renderers"] is JsonObject renderers)
                foreach (var (name, value) in renderers)
                {
                    Bind(root, name, form.Id, "config.renderers." + name);
                    Expression(value, form.Id, "config.renderers." + name);
                }
            if (config["actions"] is JsonArray actions)
                for (var i = 0; i < actions.Count; i++)
                    if (actions[i] is JsonObject action) Expression(action["hrefExpr"], form.Id, $"config.actions[{i}].hrefExpr");
        }

        foreach (var binding in bindings.Where(b => b.DataType == "reference" && !b.Path.EndsWith(".refField", StringComparison.Ordinal)).ToArray())
        {
            var targetId = binding.Target ?? "";
            if (!tables.TryGetValue(targetId, out var target))
                target = await db.Tables.AsNoTracking().Include(t => t.Fields).SingleOrDefaultAsync(t => t.Id == targetId, ct);
            if (target == null)
            {
                issues.Add(new("reference.missing", binding.ComponentId, binding.Path, "Select an existing reference target."));
                continue;
            }
            tables[target.Id] = target;
            destinations.TryAdd(target.Id, FormContract.Destination.From(target, false, true));
            var shown = FormContract.Shown(binding.Path);
            if (shown ? legacy || root.IsProxy : legacy && binding.TableId != root.Id || !(methods.Submit || methods.Update) || !binding.Path.StartsWith("layout.", StringComparison.Ordinal)) continue;
            var property = binding.TableId != root.Id ? null : ((layout as JsonObject)?["fieldSettings"] as JsonObject)?[binding.PublicName] as JsonObject;
            var selected = property?["referenceLabel"]?.ToString() ?? labels.GetValueOrDefault((binding.TableId, binding.PublicName));
            var oldPath = prior?.Bindings.FirstOrDefault(b => b.FieldId == binding.FieldId && (shown ? FormContract.Shown(b.Path) : b.Path.StartsWith("layout.", StringComparison.Ordinal)))?.Path;
            var pinned = prior?.Bindings.FirstOrDefault(b => b.TableId == targetId && b.Path == oldPath + ".label");
            var label = target.Fields.Where(f => FormPlan.Readable(f) && !f.IsGuarded)
                .OrderByDescending(f => f.IsIdentifier).ThenBy(f => f.Position).ThenBy(f => f.Id)
                .FirstOrDefault(f => selected != null ? f.Name == selected : pinned == null || pinned.FieldId == f.Id);
            // A list without a readable label still shows the record ID.
            if (label == null && shown) continue;
            if (label == null) issues.Add(new("reference.label", binding.ComponentId, binding.Path, "Choose a reference with a readable label."));
            else Bind(target, label.Name, binding.ComponentId, binding.Path + ".label");
        }

        if (config["pricing"] is JsonObject pricing)
        {
            var lines = tables.Values.FirstOrDefault(t => bindings.Any(b => b.TableId == t.Id && t.Id != root.Id && b.ComponentId == pricing["component"]?.ToString()));
            var target = lines?.Fields.Find(f => f.Name == pricing["product"]?.ToString())?.OptionsJson is { } options ? FieldValidation.RefTableId(options) : null;
            foreach (var (owner, keys) in new (TableDefinition?, string[])[]
            {
                (root, ["subtotal", "discount", "tax", "total"]),
                (lines, ["product", "quantity", "linePrice", "lineTotal"]),
                (target == null ? null : tables.GetValueOrDefault(target), ["price", "available", "multiple"])
            })
                foreach (var key in keys)
                    if (owner != null && pricing[key]?.ToString() is { Length: > 0 } name)
                        Bind(owner, name, form.Id, "config.pricing." + key);
        }

        if (!legacy && !root.IsProxy && (methods.Submit || methods.Update))
            for (var i = 0; i < bindings.Count; i++)
            {
                var binding = bindings[i];
                if (binding.DataType != "file" || binding.TableId != root.Id || binding.Hidden || binding.ReadOnly ||
                    !binding.Path.StartsWith("layout.", StringComparison.Ordinal)) continue;
                var storage = ((layout as JsonObject)?["fieldSettings"] as JsonObject)?[binding.PublicName]?["bucket"]?.ToString() ?? FormFiles.Database;
                if (await FormFiles.PolicyAsync(db, storage, ct) is not { Extensions.Count: > 0 })
                    issues.Add(new("storage.unavailable", binding.ComponentId, "layout.fieldSettings." + binding.PublicName,
                        $"{binding.PublicName}: Choose a private bucket that accepts files, or store them in the database."));
                bindings[i] = binding with { Storage = storage };
            }

        foreach (var table in tables.Values.Where(t => t.ScopeField.Length != 0))
            Bind(table, table.ScopeField, form.Id, "contract.destinations." + table.Id + ".scope");

        var permissions = tables.Values.OrderBy(t => t.Id, StringComparer.Ordinal).Select(t => new
        {
            t.Id,
            t.CreateRule,
            t.ReadRule,
            t.ScopeField,
            Fields = t.Fields.Where(f => bindings.Any(b => b.FieldId == f.Id) && (f.IsGuarded || f.WriteRule.Length > 0))
                .OrderBy(f => f.Id, StringComparer.Ordinal).Select(f => new { f.Id, ReadRule = RecordAccess.FieldReadRule(f.ReadRule, f.IsSensitive), f.WriteRule })
        });
        var policy = JsonSerializer.Serialize(permissions);
        if (layout is JsonObject rootLayout && rootLayout["fieldSettings"] is JsonObject settings)
            policy += settings.ToJsonString();
        if (methods.Update)
            policy += JsonSerializer.Serialize(tables.Values.OrderBy(t => t.Id, StringComparer.Ordinal).Select(t => new { t.Id, t.UpdateRule, t.DeleteRule }));
        var workflows = await FormContract.WorkflowsAsync(db, destinations.Values, methods.Update, ct);
        var contract = new FormContract(config["audience"]?.ToString() ?? "public", document.IsReadOnly, methods, bindings,
            destinations.Values.OrderBy(d => d.TableId, StringComparer.Ordinal).ToArray(), workflows, ActionRunner.Hash(policy + config["editableStatuses"]?.ToJsonString() + config["pricing"]?.ToJsonString()),
            related.Count == 0 ? null : related);
        if (prior != null)
        {
            foreach (var d in contract.Destinations)
            {
                var old = prior.Destinations.FirstOrDefault(p => p.TableId == d.TableId);
                if (old == null) continue;
                if (old.Scope != d.Scope || old.WriteMethod != null && d.WriteMethod != null && (old.WriteMethod != d.WriteMethod || old.WriteVersion != d.WriteVersion)
                    || old.ReadVersion != null && d.ReadVersion != null && old.ReadVersion != d.ReadVersion)
                    issues.Add(new("destination.changed", form.Id, "contract.destinations", "Review the changed connection or scope and save with rebind=true."));
                if (old.WriteMethod == "local" && d.WriteMethod == "local" &&
                    !prior.Workflows.Where(w => w.TableId == d.TableId).SequenceEqual(workflows.Where(w => w.TableId == d.TableId)))
                    issues.Add(new("workflow.changed", form.Id, "contract.workflows", "Review the changed actions and save with rebind=true."));
            }
        }
        var result = document with
        {
            Layout = JsonSerializer.SerializeToElement(layout is JsonArray ? new JsonObject { ["rows"] = rows } : layout),
            Config = JsonSerializer.SerializeToElement(config),
            Contract = issues.Count == 0 ? contract : prior ?? contract
        };
        return new(result, contract, issues);
    }
}
