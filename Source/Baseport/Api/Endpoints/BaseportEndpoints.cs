namespace Baseport;

public static class BaseportEndpoints
{
    public static void MapBaseportEndpoints(this WebApplication app)
    {
        app.MapHealthEndpoints();
        app.MapAuthEndpoints();
        app.MapUserAuthEndpoints();
        app.MapOidcEndpoints();
        app.MapClientErrorEndpoints();
        app.MapStorageEndpoints();
        app.MapSecretEndpoints();
        app.MapConnectionEndpoints();
        app.MapImportEndpoints();
        app.MapCloneEndpoints();
        app.MapTableEndpoints();
        app.MapFormEndpoints();
        app.MapFormDraftEndpoints();
        app.MapPortalEndpoints();
        app.MapPortalAdminEndpoints();
        app.MapReviewEndpoints();
        app.MapActionEndpoints();
        app.MapAutomationEndpoints();
        app.MapAdminEndpoints();
        app.MapPublicApiEndpoints();
        app.MapTransactionEndpoints();
        app.MapMcpEndpoints();
        app.MapFragmentEndpoints();
        app.MapConsoleEndpoints();
    }
}
