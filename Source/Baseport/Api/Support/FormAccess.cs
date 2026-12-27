using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;

namespace Baseport;

internal static class FormAccess
{
    private static JsonObject? Config(string json)
    {
        try
        {
            var root = JsonElement.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return root.ValueKind == JsonValueKind.Object ? JsonObject.Create(root) : null;
        }
        catch (JsonException) { return null; }
    }

    internal static bool IsId(string id) =>
        id.Length == 12 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal static string? ReturnPath(IQueryCollection query)
    {
        if (query.ContainsKey("app")) return PortalAccess.ReturnPath(query);
        if (query.ContainsKey("review")) return ReviewEndpoints.Inbox + (IsId(query["review"].ToString()) ? "/" + query["review"] : "");
        var form = query["form"].ToString();
        var record = query["record"].ToString();
        if (!IsId(form) || record.Length > 0 && !IsId(record)) return null;
        return record.Length == 0 ? $"/f/{form}" : $"/f/{form}?record={record}";
    }

    internal static bool DropsAudience(FormConfig current, string nextConfig) =>
        Config(current.ConfigJson)?.ContainsKey("audience") == true && Config(nextConfig)?.ContainsKey("audience") != true;

    internal const string AudienceRequired = "Keep the audience setting or explicitly select public or authenticated.";

    internal static string? Problem(FormConfig form, TableDefinition table, out bool authenticated)
    {
        authenticated = false;
        const string invalid = "Set the form audience to public or authenticated.";
        if (Config(form.ConfigJson) is not { } config) return "Provide a valid form configuration without duplicate properties.";
        if (config.Any(k => k.Key != "audience" && k.Key.Equals("audience", StringComparison.OrdinalIgnoreCase)))
            return invalid;
        if (config.TryGetPropertyValue("audience", out var value))
        {
            if (value is not JsonValue v || !v.TryGetValue<string>(out var mode) || mode is not ("public" or "authenticated"))
                return invalid;
            authenticated = mode == "authenticated";
        }

        var methods = FormMethods.For(form);
        if (RecordPolicy.Problem(form, table, config, authenticated, methods) is { } problem) return problem;
        if (!authenticated && table.ScopeField.Length > 0)
            return "A customer-scoped table requires an authenticated form.";
        if (!authenticated && table.IsProxy && methods.Submit && table.ProxyMethod is "PUT" or "PATCH")
            return "A proxy update requires an authenticated form.";
        if (table.IsProxy && methods.Submit && table.ProxyMethod is "PUT" or "PATCH" && RecordAccess.HasRule(table, Permission.Update))
            return "A proxy cannot enforce a local update rule on remote records.";
        if (!methods.Lookup && !methods.List) return null;

        var fields = table.Fields.ToList();
        var guarded = fields.Where(f => f.IsGuarded).Select(f => f.Name).ToHashSet();
        if (table.IsProxy && (guarded.Count > 0 || RecordAccess.HasRule(table, Permission.Read) || table.ScopeField.Length > 0))
            return "Proxy forms cannot enforce local read rules on remote rows.";
        if (guarded.Count == 0) return null;
        if (!authenticated && QueryEngine.Resolve(fields, config[methods.List ? "columns" : "resultFields"]).FirstOrDefault(f => f.IsSensitive) is { } shown)
            return SensitiveProblem(shown);
        if (methods.Lookup && QueryEngine.Resolve(fields, config["matchFields"]).Any(f => guarded.Contains(f.Name)))
            return "Could not match on a restricted field. Select another field.";
        if (methods.List && (guarded.Contains(config["sortField"]?.ToString() ?? "") ||
            config["filters"] is JsonArray filters && filters.OfType<JsonObject>().Any(f => guarded.Contains(f["field"]?.ToString() ?? ""))))
            return "Could not filter or sort on a restricted field. Select another field.";
        return null;
    }

    internal static string SensitiveProblem(FieldDefinition field) =>
        $"Could not show the sensitive field '{field.Name}' on a public form. Remove the field or require sign-in.";

    internal static async Task<AccessCaller?> ResolveAsync(AppDbContext db, HttpContext ctx, bool authenticated)
    {
        // Public actions never borrow a visiting operator's authority or audit identity.
        if (!authenticated) return new AccessCaller();
        if (ctx.Request.Headers.TryGetValue("Authorization", out var header)
            && (header.Count != 1 || !header.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))) return null;
        if (await db.SettingsAsync() is not { PublicAuthEnabled: true }) return null;
        var user = await UserAuthEndpoints.CurrentAsync(db, ctx);
        if (user is not { IsDisabled: false, IsAnonymous: false, MustChangePassword: false })
        {
            ctx.Items[AdminAuth.ResolvedKey] = "";
            return null;
        }
        ctx.Items[AdminAuth.ResolvedKey] = user.Id;
        return AccessCaller.Of(user);
    }

    // One proof covers the configured line items of a single parent operation.
    private static ITimeLimitedDataProtector ChildProtector(HttpContext ctx, FormConfig form, AccessCaller caller) =>
        ctx.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Baseport.FormChildren.v1", form.Id, form.PublishedRevision, caller.Id ?? "public", ctx.Request.Method)
            .ToTimeLimitedDataProtector();

    internal static string? ChildToken(HttpContext ctx, FormConfig form, FormPlan plan, AccessCaller caller, string id) =>
        plan.Children.Count == 0 ? null : ChildProtector(ctx, form, caller).Protect(id, TimeSpan.FromMinutes(10));

    internal static bool AllowsChild(HttpContext ctx, FormConfig form, AccessCaller caller, string id)
    {
        var proof = ctx.Request.Headers["X-Form-Parent"].ToString();
        if (proof.Length is 0 or > 2048) return false;
        try { return ChildProtector(ctx, form, caller).Unprotect(proof) == id; }
        catch (CryptographicException) { return false; }
    }
}

internal sealed record RecordPolicy(string Owner, string? Status, IReadOnlyList<string> EditableStatuses)
{
    internal static bool NeedsSubmission(FormConfig form, IEnumerable<FieldDefinition> visible) =>
        For(form) != null && visible.Any(f => FieldValidation.NormalizeType(f.DataType) == "file") ||
        OrderPricing.For(form) != null ||
        FormContract.Read(form.ContractJson)?.Bindings.Any(b => b.Storage != null) == true;

    internal static string PublicConfig(FormConfig form)
    {
        var config = QueryEngine.ParseConfig(form.ConfigJson);
        // Visitors learn the limit only by reaching it.
        var limited = config.Remove(FormSubmission.HourlyLimit);
        if (!config.Remove("ownerField")) return limited ? config.ToJsonString() : form.ConfigJson;
        config.Remove("statusField");
        config.Remove("editableStatuses");
        config.Remove("pricing");
        return config.ToJsonString();
    }

    internal static RecordPolicy? For(FormConfig form)
    {
        var config = QueryEngine.ParseConfig(form.ConfigJson);
        return config["ownerField"] is { } owner
            ? new(owner.ToString(), config["statusField"]?.ToString(),
                (config["editableStatuses"] as JsonArray)?.Select(x => x?.ToString() ?? "").ToArray() ?? [])
            : null;
    }

    internal static string? Problem(FormConfig form, TableDefinition table, JsonObject config, bool authenticated, FormMethods methods)
    {
        if (form.Kind == FormKinds.Form && FormActions.Parse(form.Actions).Contains(FormActions.Update) && (!methods.View || form.IsReadOnly))
            return "The update action requires view and a writable form.";
        if (!methods.View && !config.ContainsKey("ownerField") && !config.ContainsKey("statusField") && !config.ContainsKey("editableStatuses")) return null;
        if (!authenticated || table.IsProxy) return "Record actions and ownership require an authenticated form on a local table.";
        if (config["ownerField"] is not JsonValue v || !v.TryGetValue<string>(out var owner) || owner.Contains('"') ||
            owner == table.ScopeField || !table.Fields.Any(f => f.Name == owner && FieldValidation.NormalizeType(f.DataType) == "text"))
            return "Choose a text ownerField separate from customer scope.";
        var plan = FormPlan.Read(form.LayoutJson);
        if (table.ScopeField.Length > 0 && plan?.Bindings.ContainsKey(table.ScopeField) == true)
            return "Remove the server-controlled scope field from the layout.";
        if (plan != null && table.Fields.Any(f => plan.Renders(f) && FormPlan.Editable(f) &&
            FieldValidation.NormalizeType(f.DataType) == "reference" && FieldValidation.RefTableId(f.OptionsJson) is { } target &&
            (target == table.Id || plan.Children.Any(c => c.TableId == target))))
            return "An owned form cannot offer its own records or lines as reference choices.";
        if (plan?.Bindings.ContainsKey(owner) == true)
            return "Remove the server-controlled owner field from the layout.";
        if (!config.ContainsKey("statusField") && !config.ContainsKey("editableStatuses")) return null;
        if (config["statusField"] is not JsonValue value || !value.TryGetValue<string>(out var status) ||
            status == owner || status == table.ScopeField || plan?.Bindings.ContainsKey(status) == true ||
            !table.Fields.Any(f => f.Name == status && FieldValidation.NormalizeType(f.DataType) is "text" or "select"))
            return "Choose a distinct text or select statusField outside the layout.";
        if (config["editableStatuses"] is not JsonArray { Count: > 0 } allowed ||
            allowed.Any(n => n is not JsonValue item || !item.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text)))
            return "List the editableStatuses that permit changes.";
        return null;
    }

    // Only the detached visitor table gets this restriction. Lookup and paging use it before selecting rows.
    internal void Restrict(TableDefinition table)
    {
        var predicate = $"_ROW_.\"{Owner}\" = _USER_.id";
        table.ReadRule = string.IsNullOrWhiteSpace(table.ReadRule) ? predicate : $"({table.ReadRule}) AND ({predicate})";
    }

    internal bool Eligible(JsonObject data) => Status == null || EditableStatuses.Contains(data[Status]?.ToString() ?? "");

    internal void Stamp(JsonObject values, AccessCaller caller)
    {
        values[Owner] = caller.Id;
        if (Status != null) values.Remove(Status);
    }
}
