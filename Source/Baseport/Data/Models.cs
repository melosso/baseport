using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations.Schema;
using System.Security.Cryptography;
using System.Text;

namespace Baseport;

public static class Ids
{
    public static DateTime StartedAt = DateTime.UtcNow;

    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_-";

    public static string NewShortId(int length = 10) => RandomNumberGenerator.GetString(Alphabet, length);
}

public sealed class TableDefinition
{

    public string Id { get; set; } = "";
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = "";
    public bool IsProxy { get; set; } = false;
    public string ProxyUrl { get; set; } = "";
    public string ProxyMethod { get; set; } = "POST";
    public string ProxyTokenProtected { get; set; } = "";
    public string ProxyReadUrl { get; set; } = "";
    public string ProxyQueryJson { get; set; } = "[]";
    public bool ApiEnabled { get; set; } = false;

    public bool ApiDocsEnabled { get; set; } = true;

    public string ApiName { get; set; } = "";

    public string ApiDisplayName { get; set; } = "";

    public string ApiNamespace { get; set; } = "";

    public string ApiDocumentation { get; set; } = "";

    public string ApiMethods { get; set; } = "GET,POST,PATCH,PUT,DELETE";

    public string CreateRule { get; set; } = "";
    public string ReadRule { get; set; } = "";
    public string UpdateRule { get; set; } = "";
    public string DeleteRule { get; set; } = "";
    public string ScopeField { get; set; } = "";

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<FieldDefinition> Fields { get; set; } = new();
}

public sealed class FieldDefinition
{
    public string Id { get; set; } = "";
    public string TableId { get; set; } = "";
    public string Name { get; set; } = string.Empty;
    public string Label { get; set; } = "";
    public string HelpText { get; set; } = "";
    public string DataType { get; set; } = "text";
    public string Expression { get; set; } = string.Empty;
    public string OptionsJson { get; set; } = "[]";
    public string Pattern { get; set; } = string.Empty;
    public string ValidationExpr { get; set; } = string.Empty;
    public string ValidationMessage { get; set; } = string.Empty;
    public string DefaultValue { get; set; } = "";
    public string Currency { get; set; } = "";
    public double? Min { get; set; }
    public double? Max { get; set; }
    public int? Scale { get; set; }
    public int Position { get; set; }
    public bool IsRequired { get; set; } = false;
    public bool IsUnique { get; set; } = false;
    public bool IsHidden { get; set; } = false;
    public bool IsIdentifier { get; set; } = false;
    public bool IsReadOnly { get; set; } = false;
    // Removed from every read unless the account has CanReadSensitive.
    public bool IsSensitive { get; set; } = false;
    public string ReadRule { get; set; } = "";
    public string WriteRule { get; set; } = "";
    public bool IsGuarded => IsSensitive || !string.IsNullOrWhiteSpace(ReadRule);
    // JSON object of current value to allowed next values. Empty allows every change.
    public string Transitions { get; set; } = "";
}

public static class FormKinds
{
    public const string Form = "form";
    public const string List = "list";

    public static string Normalize(string? k) => (k ?? "").ToLowerInvariant() switch
    {
        List => List,
        _ => Form
    };
}

public static class FormActions
{
    public const string Submit = "submit";
    public const string Lookup = "lookup";

    public const string View = "view";
    public const string Update = "update";

    public static readonly string[] All = { Submit, Lookup, View, Update };

    public static IReadOnlyList<string> Parse(string? stored)
    {
        var parsed = (stored ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(a => a.ToLowerInvariant())
            .Where(All.Contains)
            .Distinct()
            .ToList();
        return parsed.Count > 0 ? parsed : new List<string> { Submit };
    }

    public static string Serialize(IEnumerable<string> actions) => string.Join(",", actions);
}

public static class ApiMethods
{
    public static readonly string[] All = { "GET", "POST", "PATCH", "PUT", "DELETE" };

    public static IReadOnlyList<string> Parse(string? stored) =>
        (stored ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(m => m.ToUpperInvariant())
            .Where(All.Contains)
            .Distinct()
            .ToList();

    public static string Serialize(IEnumerable<string> methods) =>
        string.Join(",", methods.Select(m => m.ToUpperInvariant()).Where(All.Contains).Distinct());

    public const string Default = "GET,POST,PATCH,PUT,DELETE";

    public static bool Allows(TableDefinition table, string method) =>
        Parse(table.ApiMethods).Contains(method.ToUpperInvariant());

    // Table ApiMethods AND caller ApiTokenMethods; either narrows a verb independently.
    public static bool Allows(TableDefinition table, UserAccount caller, string method)
    {
        var m = method.ToUpperInvariant();
        return Parse(table.ApiMethods).Contains(m) && Parse(caller.ApiTokenMethods).Contains(m);
    }
}

public static class AccountRoles
{
    public const string Admin = "admin";
    public const string Consumer = "consumer";
    public const string User = "user";

    public static readonly string[] All = { Admin, Consumer, User };

    public static string? Normalize(string? stored)
    {
        var role = (stored ?? "").Trim().ToLowerInvariant();
        return All.Contains(role) ? role : null;
    }
}

// Retained independently of the editable form so receipts keep their publication history.
internal sealed class FormRelease
{
    public string Id { get; init; } = Ids.NewShortId(12);
    public required string FormId { get; init; }
    public required string TableId { get; init; }
    public required string Kind { get; init; }
    public required int Version { get; init; }
    public required string PublishedRevision { get; init; }
    public string? AuthorId { get; init; }
    public string? PublisherId { get; init; }
    public DateTime? PublishedAt { get; init; }
    public required string Summary { get; init; }
    public required string DocumentJson { get; init; }
    public string? ContractJson { get; set; }
    // Set when the form is withdrawn. Publishing again never reopens an app that uses this release.
    public DateTime? RevokedAt { get; set; }
}

internal sealed class PortalApp
{
    public string Id { get; set; } = Ids.NewShortId(12);
    public required string Title { get; set; }
    public required string DraftJson { get; set; }
    public string? ActiveReleaseId { get; set; }
    public string EditRevision { get; set; } = Ids.NewShortId(12);
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

internal sealed class PortalRelease
{
    public string Id { get; init; } = Ids.NewShortId(12);
    public required string AppId { get; init; }
    public required int Version { get; init; }
    public required string DocumentJson { get; init; }
    public string? PublisherId { get; init; }
    public DateTime PublishedAt { get; init; } = DateTime.UtcNow;
}

// One edge per placement, so a form can list the apps that use each of its releases.
internal sealed class PortalPin
{
    public string Id { get; init; } = Ids.NewShortId(12);
    public required string AppId { get; init; }
    public required string ReleaseId { get; init; }
    public required string PlacementId { get; init; }
    public required string FormId { get; init; }
    public required string FormReleaseId { get; init; }
}

internal sealed class PortalMember
{
    public string Id { get; init; } = Ids.NewShortId(12);
    public required string AppId { get; init; }
    public required string UserId { get; init; }
    public required string ScreensJson { get; set; }
}

internal sealed class FormApproval
{
    public string Id { get; set; } = Ids.NewShortId(12);
    public required string FormId { get; set; }
    public required string EditRevision { get; set; }
    public required string Digest { get; set; }
    public string? AuthorId { get; set; }
    public required string RequestedBy { get; set; }
    public DateTime RequestedAt { get; set; }
    public string Status { get; set; } = FormApprovalStatus.Requested;
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string Reason { get; set; } = "";
}

internal static class FormApprovalStatus
{
    internal const string Requested = "requested";
    internal const string Approved = "approved";
    internal const string Rejected = "rejected";
    internal const string Withdrawn = "withdrawn";
    internal const string Invalidated = "invalidated";
    internal const string Published = "published";
}

internal sealed class SubmissionReceipt
{
    public string Id { get; set; } = Ids.NewShortId(12);
    public required string FormId { get; set; }
    public required string PublishedRevision { get; set; }
    public required string RecordId { get; set; }
    public string? ActorId { get; set; }
    public string? AppReleaseId { get; set; }
    public string? PlacementId { get; set; }
    public string? ResultTag { get; set; }
    public required string KeyHash { get; set; }
    public required string Digest { get; set; }
    public required string RowIdsJson { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

// What the customer accepted. Later catalog or policy changes never touch it.
internal sealed class OrderRevision
{
    public string Id { get; set; } = Ids.NewShortId(12);
    public required string FormId { get; set; }
    public required string RecordId { get; set; }
    public required int Revision { get; set; }
    public required string ReceiptId { get; set; }
    public string? ActorId { get; set; }
    public required string AmountsJson { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

internal sealed class FormAttachment
{
    public string Id { get; set; } = Ids.NewShortId(12);
    public required string RecordId { get; set; }
    public required string FieldId { get; set; }
    public required string FormId { get; set; }
    public string? OwnerId { get; set; }
    public required string Name { get; set; }
    public long Size { get; set; }
    // Null on files stored before digests were recorded.
    public string? Sha256 { get; set; }

    // Empty when the bytes are an object in a private bucket. A nullable column would rebuild the table on upgrade.
    public byte[] Content { get; set; } = [];
    public string? BucketId { get; set; }
    public string? ObjectKey { get; set; }

    internal string Path => PathFor(FormId, Id);
    internal static string PathFor(string formId, string id) => $"/api/forms/{formId}/attachments/{id}";
}

public sealed class FormConfig
{
    public string Id { get; set; } = "";
    public string TableId { get; set; } = "";
    public string Kind { get; set; } = FormKinds.Form;
    public string Actions { get; set; } = FormActions.Submit;
    public bool IsReadOnly { get; set; } = false;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = "";
    public string LayoutJson { get; set; } = "[]";
    public string ConfigJson { get; set; } = "{}";
    public string? DraftJson { get; set; }
    public string? ContractJson { get; set; }
    public string? DraftAuthorId { get; set; }
    public string EditRevision { get; set; } = Ids.NewShortId(12);
    public string PublishedRevision { get; set; } = Ids.NewShortId(12);
    // An app-only release never sets IsPublished, so nothing that serves the standalone link can find it.
    public bool IsPublished { get; set; } = true;
    public string Distribution { get; set; } = FormDistribution.Standalone;
    public bool IsReleasedToApps { get; set; }
    public bool IsReleased => IsPublished || IsReleasedToApps;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    internal void Release(bool live)
    {
        IsPublished = live && Distribution == FormDistribution.Standalone;
        IsReleasedToApps = live && !IsPublished;
    }
}

public static class FormDistribution
{
    public const string Standalone = "standalone";
    public const string Apps = "apps";

    public static bool IsKnown(string? value) => value is Standalone or Apps;
}

public sealed class ActionDef
{
    public string Id { get; set; } = "";
    public string TableId { get; set; } = "";
    public string Name { get; set; } = string.Empty;
    public string TriggerKind { get; set; } = ActionTriggers.OnCreate;
    public string StepsJson { get; set; } = "[]";
    public string? DraftJson { get; set; }
    public string? SecretHash { get; set; }
    public DateTime? NextRunAt { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public static class ActionTriggers
{
    public const string OnCreate = "onCreate";
    public const string OnUpdate = "onUpdate";
    public const string OnDelete = "onDelete";

    public const string Schedule = "schedule";
    public const string Webhook = "webhook";
    public const string Button = "button";

    public static readonly string[] Records = [OnCreate, OnUpdate, OnDelete];

    public static string? ForRecordAction(string action) => action switch
    {
        "create" => OnCreate,
        "update" => OnUpdate,
        "delete" => OnDelete,
        _ => null
    };
}

// One request for a decision, for one state of a record and one waiting step of a run.
internal sealed class RequestReview
{
    public string Id { get; init; } = Ids.NewShortId(12);
    public required string RunId { get; init; }
    public required string ActionId { get; init; }
    public required string StepId { get; init; }
    public required string TableId { get; init; }
    public required string RecordId { get; init; }
    public string? LinesTableId { get; init; }
    public required string AssigneeId { get; init; }
    public string? RequesterId { get; init; }
    public string? Scope { get; init; }
    public required string Title { get; init; }
    public required string Digest { get; init; }
    public string Status { get; set; } = ReviewStatus.Pending;
    public string Reason { get; set; } = "";
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionKey { get; set; }
    public string? DecisionDigest { get; set; }
    public int ExpireMinutes { get; init; }
    public DateTime DueAt { get; init; }
    public DateTime? RemindAt { get; init; }
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; init; }
    public DateTime CheckedAt { get; set; }
}

internal static class ReviewStatus
{
    internal const string Pending = "pending";
    internal const string Approved = "approved";
    internal const string Rejected = "rejected";
    internal const string Returned = "returned";
    internal const string Expired = "expired";
    internal const string Superseded = "superseded";
    internal const string Reassigned = "reassigned";
}

// A published definition never changes. Queued runs find theirs by its hash.
public sealed class ActionVersion
{
    public string Id { get; set; } = "";
    public string ActionId { get; set; } = "";
    public int Version { get; set; }
    public string Hash { get; set; } = "";
    public string DefinitionJson { get; set; } = "";
    public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class ActionTrace
{
    public string Id { get; set; } = "";
    public string RunId { get; set; } = "";
    public string StepId { get; set; } = "";
    public int? Item { get; set; }
    public int Attempt { get; set; }
    public string Result { get; set; } = "";
    public string InputJson { get; set; } = "";
    public string OutputJson { get; set; } = "";
    public string Error { get; set; } = "";
    public int DurationMs { get; set; }
    public DateTime CreatedAt { get; set; }

    [NotMapped] public bool Continued { get; set; }
    [NotMapped] public bool Final { get; set; }
}

public static class TraceResult
{
    public const string Done = "done";
    public const string Failed = "failed";
}

public sealed class PendingActionRun
{
    public string Id { get; set; } = "";
    public string? ActorId { get; set; }
    public string ActionDefId { get; set; } = "";
    public string TableId { get; set; } = "";
    public string RecordId { get; set; } = "";
    public string TriggerKind { get; set; } = ActionTriggers.OnCreate;
    public string Status { get; set; } = ActionRunStatus.Pending;
    public int NextStep { get; set; }
    public string StateJson { get; set; } = "";
    public string? TriggerKey { get; set; }
    public string? TriggerDigest { get; set; }
    public string? StepsHash { get; set; }
    public string? RequestHash { get; set; }
    public int Attempts { get; set; } = 0;
    public DateTime NextAttemptAt { get; set; }
    public string LastError { get; set; } = "";
    public string? FormId { get; set; }
    public string? PublishedRevision { get; set; }
    public string? ReceiptId { get; set; }
    public string? Decision { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public static class ActionRunStatus
{
    public const string Pending = "pending";
    public const string Uncertain = "uncertain";
    public const string Closed = "closed";
    public const string Done = "done";

    public const string Failed = "failed";
}

public sealed class Record
{
    public string Id { get; set; } = "";
    public string TableId { get; set; } = "";
    public string JsonData { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class UserAccount
{
    public string Id { get; set; } = "";
    public string Username { get; set; } = "";
    public string Email { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string Role { get; set; } = AccountRoles.Consumer;
    public string Scope { get; set; } = "";

    public bool IsDisabled { get; set; } = false;

    public string ApiTokenHash { get; set; } = "";
    public bool ApiEnabled { get; set; } = false;
    public DateTime? ApiTokenExpiresAt { get; set; }
    public string ApiTokenMethods { get; set; } = ApiMethods.Default;
    public bool CanReadSensitive { get; set; } = false;
    public string PasswordHash { get; set; } = "";
    public bool MustChangePassword { get; set; } = false;
    public DateTime? LastLoginAt { get; set; }

    public bool IsAnonymous { get; set; } = false;

    public string OidcProviderId { get; set; } = "";
    public string OidcSubject { get; set; } = "";

    public string TotpSecretProtected { get; set; } = "";
    public DateTime? TotpEnabledAt { get; set; }
    public long TotpLastStep { get; set; }
}

public sealed class Clone
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ConnectionId { get; set; } = "";
    public string Path { get; set; } = "";
    public string Paging { get; set; } = "auto";
    public string RecordsPointer { get; set; } = "";
    public string TableId { get; set; } = "";
    public string Mode { get; set; } = CloneModes.Upsert;
    public string KeyField { get; set; } = "";
    public string Schedule { get; set; } = "0 0 * * * *";
    public bool Enabled { get; set; } = true;
    public bool AllowLargeDeletes { get; set; }
    public bool AllowInconsistentSource { get; set; }
    public string ColumnsJson { get; set; } = "[]";
    public DateTime? NextRunAt { get; set; }
    public DateTime? LastRunAt { get; set; }
    public string LastRunId { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public static class CloneModes
{
    public const string Append = "append";
    public const string Upsert = "upsert";
    public const string Mirror = "mirror";
    public static readonly string[] All = [Append, Upsert, Mirror];
}

public sealed class ImportRun
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = ImportRunKinds.Import;
    public string CloneId { get; set; } = "";
    public string ConnectionId { get; set; } = "";
    public string Path { get; set; } = "";
    public string Paging { get; set; } = "auto";
    public string RecordsPointer { get; set; } = "";
    public string ColumnsJson { get; set; } = "[]";
    public string TableId { get; set; } = "";
    public string Status { get; set; } = ImportRunStatus.Queued;
    public int Pages { get; set; }
    public int Rows { get; set; }
    public int Inserted { get; set; }
    public int Updated { get; set; }
    public int Deleted { get; set; }
    public int Rejected { get; set; }
    public string Strategy { get; set; } = "";
    public string Message { get; set; } = "";
    public string ErrorsJson { get; set; } = "[]";
    public DateTime CreatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
}

public static class ImportRunKinds
{
    public const string Import = "import";
    public const string Clone = "clone";
}

public static class ImportRunStatus
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";
}

public sealed class Connection
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public string Protocol { get; set; } = ConnectionProtocols.Rest;
    public string AuthKind { get; set; } = ConnectionAuth.None;
    public string AuthHeaderName { get; set; } = "";
    public string BasicUsername { get; set; } = "";
    public string AuthSecretId { get; set; } = "";
    public string HeadersJson { get; set; } = "[]";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public static class ConnectionProtocols
{
    public const string Rest = "rest";
    public const string OData = "odata";
    public const string Baseport = "baseport";
    public const string Sqlite = "sqlite";
    public const string SqlServer = "sqlserver";
    public const string Postgres = "postgres";
    public static readonly string[] All = [Rest, OData, Baseport, Sqlite, SqlServer, Postgres];

    public static bool IsSql(string protocol) => protocol is Sqlite or SqlServer or Postgres;
}

public static class ConnectionAuth
{
    public const string None = "none";
    public const string Bearer = "bearer";
    public const string Basic = "basic";
    public const string Header = "header";
    public static readonly string[] All = [None, Bearer, Basic, Header];
}

public sealed class Secret
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ValueProtected { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
}

public sealed class Bucket
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    // Chosen once. A private bucket has no URL and no storage API; only forms write to it.
    public bool IsPrivate { get; set; } = false;
    public bool ApiEnabled { get; set; } = false;
    public string ApiMethods { get; set; } = BucketMethods.Default;
    public bool AllowJwt { get; set; } = false;
    public int MaxMegabytes { get; set; } = (int)(FileStore.MaxBytes / 1024 / 1024);
    public string ContentTypes { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public static class BucketMethods
{
    public static readonly string[] All = ["GET", "POST", "DELETE"];

    public const string Default = "GET,POST,DELETE";

    public static IReadOnlyList<string> Parse(string? stored) =>
        (stored ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(m => m.ToUpperInvariant())
            .Where(All.Contains)
            .Distinct()
            .ToList();

    public static string Serialize(IEnumerable<string> methods) => string.Join(",", Parse(string.Join(",", methods)));

    public static bool Allows(Bucket bucket, UserAccount caller, string method)
    {
        var m = method.ToUpperInvariant();
        return Parse(bucket.ApiMethods).Contains(m) && ApiMethods.Parse(caller.ApiTokenMethods).Contains(m);
    }

    public static IReadOnlyList<string> ContentTypes(Bucket bucket) =>
        bucket.ContentTypes
            .Split([',', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToLowerInvariant())
            .Distinct()
            .ToList();

    public static bool AcceptsType(Bucket bucket, string contentType)
    {
        var allowed = ContentTypes(bucket);
        if (allowed.Count == 0) return true;
        var type = contentType.ToLowerInvariant();
        return allowed.Any(a => a == type || (a.EndsWith("/*", StringComparison.Ordinal) && type.StartsWith(a[..^1], StringComparison.Ordinal)));
    }
}

public sealed class OidcProvider
{
    public string Id { get; set; } = "";

    public string Slug { get; set; } = "";
    public string Name { get; set; } = "";
    public string Authority { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string ClientSecretProtected { get; set; } = "";
    public string Scopes { get; set; } = "openid profile email";

    public string UsernameClaim { get; set; } = "preferred_username";
    public string EmailClaim { get; set; } = "email";

    public bool IsEnabled { get; set; } = false;
    public bool ConsoleEnabled { get; set; } = false;
    public bool PublicEnabled { get; set; } = false;

    public bool CreateAccounts { get; set; } = false;

    public int Position { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class UserSession
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string RefreshTokenHash { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}

public sealed class SavedQuery
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Sql { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? LastExecutedAt { get; set; }

    public string Schedule { get; set; } = "";

    public bool ScheduleEnabled { get; set; } = false;

    public string WebhookUrl { get; set; } = "";

    public DateTime? NextRunAt { get; set; }
    public string LastResult { get; set; } = "";
}

public sealed class AppSettings
{
    public int Id { get; set; } = 1;
    public string AppName { get; set; } = "Baseport";
    public string SiteUrl { get; set; } = "";
    public int LogRetentionSec { get; set; } = 604800;
    public string Currency { get; set; } = "EUR";

    public string TimeZone { get; set; } = TimeZones.HostDefault;
    public int BackupRetention { get; set; } = 5;
    public int UploadsMaxMegabytes { get; set; } = 10240;

    public bool S3ExportEnabled { get; set; } = false;
    public string S3Bucket { get; set; } = "";
    public string S3Region { get; set; } = "us-east-1";

    public string S3ServiceUrl { get; set; } = "";
    public string S3AccessKey { get; set; } = "";

    public string S3SecretKeyProtected { get; set; } = "";

    public string S3Prefix { get; set; } = "";

    public string PreviewSecret { get; set; } = "";

    public bool PublicAuthEnabled { get; set; } = false;

    public bool PublicRegistrationEnabled { get; set; } = false;

    public bool AnonymousAuthEnabled { get; set; } = false;

    public int AnonymousRetentionDays { get; set; } = 30;

    public string AuthIssuer { get; set; } = "baseport";

    public int AuthTokenLifetimeSec { get; set; } = 3600;
    public int AuthRefreshLifetimeDays { get; set; } = 30;

    public string AllowedOrigins { get; set; } = "";

    public bool FormApprovalRequired { get; set; } = false;

    public bool OpenApiEnabled { get; set; } = true;

    public string ApiTitle { get; set; } = "REST API";

    public string ApiDescription { get; set; } =
        "A secure REST API for managing your resources. All endpoints are under `/api/v1/` and require a bearer token.";

    public bool ProxyPrivateTargetsEnabled { get; set; } = false;

    public bool PostgresEnabled { get; set; } = false;
    public int PostgresPort { get; set; } = 5432;
    public string PostgresBindAddress { get; set; } = "127.0.0.1";

    public bool TdsEnabled { get; set; } = false;
    public int TdsPort { get; set; } = 1433;
    public string TdsBindAddress { get; set; } = "127.0.0.1";
}

public sealed class AuditLog
{
    public string Id { get; set; } = "";
    public DateTime CreatedAt { get; set; }

    public string UserId { get; set; } = "";
    public string Method { get; set; } = "";
    public string Path { get; set; } = "";
    public int Status { get; set; }
    public string TableName { get; set; } = "";
    public string Message { get; set; } = "";
    public string ClientIp { get; set; } = "";
}

public sealed class JobConfig
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Schedule { get; set; } = "";
    public bool Enabled { get; set; }
    public DateTime? NextRunAt { get; set; }
    public DateTime? LastRunAt { get; set; }
    public string LastResult { get; set; } = "";
}