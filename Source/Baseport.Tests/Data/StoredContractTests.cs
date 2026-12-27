using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Baseport.Tests;

// Stored databases contain these names. Add names here; never rename or remove one.
public sealed class StoredContractTests
{
    public static TheoryData<string, string, string> Names() => new()
    {
        { "field types", "text longtext richtext email url slug password number currency date datetime time boolean select multiselect json array file reference calculated derived systemid",
            Join(FieldTypes.All.Select(t => t.Name)) },
        { "field type aliases", "markdown html link encrypted price timestamp checkbox bool tags object list media relation formula internal system_id",
            Join(FieldTypes.All.SelectMany(t => t.Aliases)) },
        { "form kinds", "form list", Constants(typeof(FormKinds)) },
        { "form actions", "submit lookup view update", Join(FormActions.All) },
        { "form distribution", "standalone apps", Constants(typeof(FormDistribution)) },
        { "API methods", "GET POST PATCH PUT DELETE", Join(ApiMethods.All) },
        { "account roles", "admin consumer user", Join(AccountRoles.All) },
        { "action triggers", "onCreate onUpdate onDelete schedule webhook button", Constants(typeof(ActionTriggers)) },
        { "action steps", "branch filter forEach wait compute query create update http review", Constants(typeof(FlowStep)) },
        { "problem types", "bad-request unauthorized forbidden not-found method-not-allowed not-acceptable conflict precondition-failed content-too-large unsupported-media-type range-not-satisfiable validation-failed precondition-required too-many-requests request-header-fields-too-large insufficient-storage internal-error bad-gateway service-unavailable gateway-timeout", Join(ApiProblem.All.Select(p => p.Type.Replace("urn:baseport:problem:", ""))) },
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void StoredNamesAreUnchanged(string group, string expected, string actual) =>
        Assert.True(expected == actual, $"Stored {group} changed.\nExpected: {expected}\nActual:   {actual}");

    [Theory]
    [InlineData("""{"t":"row","cols":[{"t":"col","w":12,"items":["Name"]}]}""")]
    [InlineData("""{"t":"group","title":"Contact","cols":[{"t":"col","w":6,"items":["Name"]},{"t":"col","w":6,"items":[]}]}""")]
    [InlineData("""{"t":"container","title":"More","showIf":"data.Amount > 1","rows":[{"t":"row","cols":[{"t":"col","w":12,"items":["Email"]}]}]}""")]
    [InlineData("""{"t":"text","title":"Before you start","text":"Read this first."}""")]
    [InlineData("""{"t":"subtotal","label":"Total","expr":"data.Amount * 2","format":"currency"}""")]
    [InlineData("""{"t":"line_items","field":"Lines"}""")]
    [InlineData("""{"t":"button","label":"Send","action":"submit"}""")]
    [InlineData("""{"t":"button_bar","align":"flex-end","buttons":[{"label":"Clear","action":"reset"},{"label":"Stop","action":"cancel"},{"label":"Check","action":"validate"},{"label":"Open","action":"link","hrefExpr":"'/x'"},{"label":"Run","action":"run","expr":"1 + 1"}]}""")]
    public void StoredFormBlockIsAccepted(string block)
    {
        var form = new FormConfig
        {
            Title = "T",
            Actions = FormActions.Submit,
            LayoutJson = $$"""{"rows":[{"t":"row","cols":[{"t":"col","w":12,"items":["Amount"]}]},{{block}}]}""",
            ConfigJson = """{"audience":"public","submitLabel":"Send","successMessage":"Thanks","onSuccessRedirect":"'/done'"}"""
        };
        FieldDefinition[] fields =
        [
            new() { Name = "Name" }, new() { Name = "Email", DataType = "email" },
            new() { Name = "Amount", DataType = "number" }, new() { Name = "Lines", DataType = "array", OptionsJson = """{"fields":[{"name":"Item","dataType":"text"}]}""" }
        ];

        Assert.Empty(FieldValidation.ValidateForm(form, fields));
    }

    [Fact]
    public void StoredFormDocumentHasExpectedJsonNames()
    {
        var document = new FormDocument(1, "T", "", [FormActions.Submit], false,
            JsonSerializer.SerializeToElement(new { rows = Array.Empty<object>() }), JsonSerializer.SerializeToElement(new { }));

        Assert.Equal("version title description actions isReadOnly layout config contract needsReview distribution",
            Join(JsonSerializer.SerializeToElement(document, JsonSerializerOptions.Web).EnumerateObject().Select(p => p.Name)));
    }

    [Fact]
    public void ShippedMigrationsAreUnchanged()
    {
        using var db = TestDb.Open("Data Source=:memory:");

        Assert.Equal(Shipped, db.Database.GetMigrations().Take(Shipped.Length));
    }

    [Fact]
    public void ModelHasNoPendingMigration()
    {
        using var db = TestDb.Open("Data Source=:memory:");

        Assert.False(db.Database.HasPendingModelChanges(), "Add an EF migration for the changed model.");
    }

    private static string Join(IEnumerable<string> names) => string.Join(' ', names);

    private static string Constants(Type type) =>
        Join(type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!));

    private static readonly string[] Shipped =
    [
        "20260811163053_InitialCreate",
        "20260812090748_AddProviderSettings",
        "20260813145946_AddPublicUserAuth",
        "20260813161613_AddRecordAccessRules",
        "20260819072053_AddOidcProviders",
        "20260820040319_AddRecordUpdatedAt",
        "20260820074454_AddProxyPrivateTargetsSetting",
        "20260820080638_DropAuthSigningKeyColumn",
        "20260820083425_AddAnonymousAccounts",
        "20260820084246_AddScheduledQueries",
        "20260821062951_AddTimeZoneSetting",
        "20260823100851_AddFieldValidationRuleAndScale",
        "20260826060543_AddActionEngine",
        "20260912135516_AddS3ExportSettings",
        "20260920093412_AddApiTokenMethods",
        "20260920095851_AddAuditLogClientIp",
        "20260925094236_AddUploadsCap",
        "20260925132552_AddAdminTotp",
        "20260929075444_AddBuckets",
        "20260929151046_AddSecrets",
        "20260929151739_AddConnections",
        "20260929152540_AddImportRuns",
        "20260929153148_AddClones",
        "20261001072748_CustomerScope",
        "20261001092014_FieldRules",
        "20261001125830_SqlSources",
        "20261215143258_FormDrafts",
        "20261215201224_FormSubmissions",
        "20261215203639_ActionCheckpoints",
        "20261215203842_FormReleases",
        "20261216083042_FormContracts",
        "20261216084708_FormEdits",
        "20261219120306_PrivateBuckets",
        "20261219144622_OrderRevisions",
        "20261219145741_DeliveryAndApproval",
        "20261219213818_Apps",
        "20261220075750_FormDistribution",
        "20261220082755_Automations",
        "20261220092239_Reviews",
        "20261226143421_ReceiptTime",
        "20261227131013_UnpublishProxyTables",
        "20261227133619_SensitiveFields"
    ];
}
