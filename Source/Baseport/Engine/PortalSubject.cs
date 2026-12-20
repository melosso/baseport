using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

// The row a visitor selected in a list before opening a form about it, such as a colleague in a directory.
internal static class PortalSubject
{
    internal const string Header = "X-Portal-Context";

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    // Only a field the visitor would otherwise always fill in, so the selected row cannot be dropped on submit.
    internal static IReadOnlyList<FieldDefinition> Choices(PortalSource source)
    {
        if (source.Table is not { } table || source.Form.Kind != FormKinds.Form || FormPlan.Read(source.Form.LayoutJson) is not { } plan ||
            plan.ConfigureFields(table, apply: true) != null) return [];
        return [.. table.Fields.Where(f => FieldValidation.NormalizeType(f.DataType) == "reference" && plan.Bindings.TryGetValue(f.Name, out var condition) &&
            condition == null && plan.Renders(f) && FormPlan.Editable(f) && f.Name != table.ScopeField)];
    }

    private static ITimeLimitedDataProtector Protector(HttpContext ctx, string userId, string appRelease, string placement) =>
        ctx.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Baseport.PortalContext.v1", userId, appRelease, placement).ToTimeLimitedDataProtector();

    internal static string Issue(HttpContext ctx, string userId, PortalAccess.Placement placement, string recordId) =>
        Protector(ctx, userId, placement.ReleaseId, placement.Id).Protect(recordId, Lifetime);

    internal static string? Read(HttpContext ctx, string userId, string appRelease, string placement)
    {
        var token = ctx.Request.Headers[Header].ToString();
        if (token.Length is 0 or > 2048) return null;
        try { return Protector(ctx, userId, appRelease, placement).Unprotect(token); }
        catch (CryptographicException) { return null; }
    }

    // The row must still be in the list the visitor opened the form from, under the rules that apply now.
    internal static async Task<bool> IsListedAsync(AppDbContext db, HttpContext ctx, PortalAccess.Placement placement, string recordId)
    {
        if (await FormEndpoints.LoadAsync(db, placement.OpenFrom!, ctx) is not { Methods.List: true } list) return false;
        var filters = QueryEngine.ParseFilters(list.Fields, QueryEngine.ParseConfig(list.Form.ConfigJson)["filters"]);
        var page = await QueryEngine.ListAsync(db, list.Table, [], null, true, null, 1, 1, filters, list.Table.Fields.ToList(), list.Caller,
            recordId: recordId, ct: ctx.RequestAborted);
        return page.Records.Count == 1;
    }
}
