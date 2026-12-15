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
        if (!authenticated && table.ScopeField.Length > 0)
            return "A customer-scoped table requires an authenticated form.";
        if (!authenticated && table.IsProxy && methods.Submit && table.ProxyMethod is "PUT" or "PATCH")
            return "A proxy update requires an authenticated form.";
        if (table.IsProxy && methods.Submit && table.ProxyMethod is "PUT" or "PATCH" && RecordAccess.HasRule(table, Permission.Update))
            return "A proxy cannot enforce a local update rule on remote records.";
        if (!methods.Lookup && !methods.List) return null;

        var fields = table.Fields.ToList();
        var guarded = fields.Where(f => !string.IsNullOrWhiteSpace(f.ReadRule)).Select(f => f.Name).ToHashSet();
        if (table.IsProxy && (guarded.Count > 0 || RecordAccess.HasRule(table, Permission.Read) || table.ScopeField.Length > 0))
            return "Proxy forms cannot enforce local read rules on remote rows.";
        if (guarded.Count == 0) return null;
        if (methods.Lookup && QueryEngine.Resolve(fields, config["matchFields"]).Any(f => guarded.Contains(f.Name)))
            return "Lookup cannot match on a field with a read rule.";
        if (methods.List && (guarded.Contains(config["sortField"]?.ToString() ?? "") ||
            config["filters"] is JsonArray filters && filters.OfType<JsonObject>().Any(f => guarded.Contains(f["field"]?.ToString() ?? ""))))
            return "Lists cannot filter or sort on fields with read rules.";
        return null;
    }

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
