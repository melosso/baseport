using Microsoft.EntityFrameworkCore;
using System.Text.Json.Nodes;

namespace Baseport;

public static class ApiDtos
{
    public static long? DatabaseBytes(AppDbContext db)
    {
        var path = db.Database.GetDbConnection().DataSource;
        return path != ":memory:" && File.Exists(path) ? new FileInfo(path).Length : null;
    }

    public static long EstimatedIndexBytes(IEnumerable<TableDefinition> tables, Func<string, int> recordCount) =>
        tables.Sum(t => RecordIndexes.EstimateIndexBytes(t, recordCount(t.Id)));

    public static object TableDto(TableDefinition t, int formCount = 0, int recordCount = 0) => new
    {
        t.Id,
        t.Name,
        t.Description,
        t.IsProxy,
        t.ProxyUrl,
        t.ProxyMethod,
        t.ProxyReadUrl,

        HasProxyToken = !string.IsNullOrEmpty(t.ProxyTokenProtected),
        t.ApiEnabled,
        t.ApiDocsEnabled,
        t.ApiName,
        t.ApiDisplayName,
        t.ApiNamespace,
        t.ApiDocumentation,
        ApiMethods = Baseport.ApiMethods.Parse(t.ApiMethods),
        t.CreateRule,
        t.ReadRule,
        t.UpdateRule,
        t.DeleteRule,
        t.ScopeField,
        t.CreatedAt,
        t.UpdatedAt,
        FormCount = formCount,
        RecordCount = recordCount,
        Fields = t.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id).Select(FieldDto)
    };

    public static object FieldDto(FieldDefinition f) => new
    {
        f.Id,
        f.Name,
        f.Label,
        f.HelpText,
        f.DataType,
        f.Expression,
        f.OptionsJson,
        f.Pattern,
        f.ValidationExpr,
        f.ValidationMessage,
        f.DefaultValue,
        f.Currency,
        f.Min,
        f.Max,
        f.Scale,
        f.Position,
        f.IsRequired,
        f.IsUnique,
        f.IsHidden,
        f.IsIdentifier,
        f.IsReadOnly,
        f.IsSensitive,
        f.ReadRule,
        f.WriteRule,
        f.Transitions
    };

    public static JsonObject WithoutSecrets(JsonObject data, IEnumerable<FieldDefinition> fields)
    {
        foreach (var f in fields)
            if (FieldTypes.Of(f).Secret) data.Remove(f.Name);
        return data;
    }

    public static JsonObject RecordDto(Record r, IEnumerable<FieldDefinition> fields, JsonObject? links = null, JsonObject? expanded = null)
    {
        var data = WithoutSecrets((JsonNode.Parse(string.IsNullOrWhiteSpace(r.JsonData) ? "{}" : r.JsonData) as JsonObject) ?? new JsonObject(), fields);

        var dto = new JsonObject
        {
            ["id"] = r.Id,
            // SQLite drops DateTime.Kind. A fresh read must serialize like the write response.
            ["createdAt"] = JsonValue.Create(DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc)),
            ["updatedAt"] = JsonValue.Create(DateTime.SpecifyKind(r.UpdatedAt, DateTimeKind.Utc)),
            ["data"] = data
        };
        if (links is not null) dto["links"] = links;
        if (expanded is not null) dto["expanded"] = expanded;
        return dto;
    }

    public static JsonObject ConsoleRecordDto(Record r, IReadOnlyList<FieldDefinition> fields)
    {
        var dto = RecordDto(r, fields);
        MaskSensitive(dto["data"]!.AsObject(), fields);
        return dto;
    }

    internal static void MaskSensitive(JsonObject data, IEnumerable<FieldDefinition> fields)
    {
        foreach (var f in fields.Where(f => f.IsSensitive && Html.DisplayValue(data[f.Name]).Length > 0)) data[f.Name] = RecordAccess.Mask();
    }

    public static object ActionDto(ActionDef a) => new
    {
        a.Id,
        a.TableId,
        a.Name,
        a.TriggerKind,
        a.StepsJson,
        a.IsEnabled,
        a.CreatedAt,
        a.UpdatedAt
    };

    internal static object ActionRunDto(PendingActionRun r, int steps, (ActionFlow Flow, int Version)? pinned = null) => new
    {
        r.Id,
        r.RecordId,
        r.ActorId,
        r.TriggerKind,
        r.Status,
        r.Attempts,
        r.NextAttemptAt,
        r.LastError,
        Step = Math.Min(r.NextStep + 1, steps),
        Steps = steps,
        pinned?.Version,
        NextStep = pinned?.Flow.StepAt(r.NextStep) is { } next ? new { next.Name, next.Type } : null,
        r.FormId,
        r.PublishedRevision,
        r.ReceiptId,
        r.Decision,
        r.DecidedBy,
        r.DecidedAt,
        r.CreatedAt,
        r.UpdatedAt
    };

    public static object FormDto(FormConfig f, TableDefinition? table = null) => new
    {
        f.Id,
        f.Kind,
        Actions = FormActions.Parse(f.Actions),
        f.IsReadOnly,
        f.Title,
        f.Description,
        f.LayoutJson,
        f.ConfigJson,
        IsPublished = f.IsReleased,
        f.Distribution,
        HasDraft = f.DraftJson is not null,
        f.CreatedAt,
        f.UpdatedAt,
        TableId = table?.Id,
        TableName = table?.Name
    };

    // A bucket id is the operator's business. Visitors get the accepted types and the size limit.
    private static string PublicLayout(string layoutJson)
    {
        if (layoutJson.Contains("\"release\"", StringComparison.Ordinal) && JsonNode.Parse(layoutJson) is JsonObject pinned && pinned["rows"] is JsonArray rows)
        {
            foreach (var row in rows.OfType<JsonObject>())
                foreach (var key in new[] { "form", "release" }) row.Remove(key);
            layoutJson = pinned.ToJsonString();
        }
        if (!layoutJson.Contains("\"bucket\"", StringComparison.Ordinal) ||
            JsonNode.Parse(layoutJson) is not JsonObject layout || layout["fieldSettings"] is not JsonObject settings) return layoutJson;
        foreach (var (_, field) in settings) (field as JsonObject)?.Remove("bucket");
        return layout.ToJsonString();
    }

    internal static object RelatedFormSchema(RelatedForm related, IEnumerable<FieldDefinition> visible) => PublicFormSchema(
        new FormConfig { Title = related.Form.Title, Description = related.Form.Description, LayoutJson = related.Form.LayoutJson, PublishedRevision = "" },
        related.Table, visible, [], "", "", related.Plan.ConditionInputs());

    public static object PublicFormSchema(FormConfig form, TableDefinition table, IEnumerable<FieldDefinition> visibleFields, IEnumerable<object>? childTables = null, string currency = "EUR", string timeZone = "UTC") =>
        PublicFormSchema(form, table, visibleFields, childTables, currency, timeZone, FormPlan.Read(form.LayoutJson)?.ConditionInputs());

    internal static object PublicFormSchema(FormConfig form, TableDefinition table, IEnumerable<FieldDefinition> visibleFields,
        IEnumerable<object>? childTables, string currency, string timeZone, IReadOnlyDictionary<string, List<string>>? conditionInputs,
        IReadOnlyDictionary<string, FilePolicy>? files = null, bool placed = false)
    => new
    {

        Currency = currency,

        TimeZone = timeZone,
        Form = new
        {
            form.Id,
            form.PublishedRevision,
            form.Kind,
            Actions = FormActions.Parse(form.Actions),
            form.IsReadOnly,
            form.Title,
            form.Description,
            LayoutJson = PublicLayout(form.LayoutJson),
            ConfigJson = RecordPolicy.PublicConfig(form),
            ConditionInputs = conditionInputs,
            RequiresSubmission = placed || RecordPolicy.NeedsSubmission(form, visibleFields),
            RequiresQuote = OrderPricing.For(form) != null
        },
        Table = new
        {
            table.Id,
            table.Name,
            Fields = visibleFields.OrderBy(f => f.Position).ThenBy(f => f.Id).Select(f => new
            {
                f.Id,
                f.Name,
                f.Label,
                f.HelpText,
                f.DataType,
                f.Expression,
                f.OptionsJson,
                f.Pattern,
                DefaultValue = FieldTypes.Of(f).Secret ? "" : f.DefaultValue,
                f.Currency,
                f.Min,
                f.Max,
                f.Scale,
                f.IsRequired,
                f.IsReadOnly,
                Accept = files?.GetValueOrDefault(f.Id)?.Extensions,
                files?.GetValueOrDefault(f.Id)?.MaxBytes
            }),
            MaxChildOperations = RecordTransactions.MaxOperations - 1,
            ChildTables = childTables ?? Enumerable.Empty<object>()
        }
    };
}
