using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Baseport;

public readonly record struct ProxyFailure(ApiProblem Problem, string Detail)
{
    public static ProxyFailure Upstream(string detail) => new(ApiProblem.BadGateway, detail);
    public static ProxyFailure Timeout(string detail) => new(ApiProblem.GatewayTimeout, detail);
    public static ProxyFailure Request(string detail) => new(ApiProblem.BadRequest, detail);
}

public static class ProxyQuery
{
    public sealed record Page(IReadOnlyList<JsonObject> Records, int Total);

    // The remote API reports no total, so filters, sorting and paging work on the first rows only.
    internal const int MaxRows = QueryEngine.MaxPageSize * 5;

    public static bool CanRead(TableDefinition table) => !string.IsNullOrWhiteSpace(table.ProxyReadUrl);

    public static async Task<(JsonObject? Record, ProxyFailure? Error)> LookupAsync(
        HttpClient http, TableDefinition table, IReadOnlyList<FieldDefinition> matchFields, string term, CancellationToken ct = default)
    {
        if (matchFields.Count == 0 || string.IsNullOrWhiteSpace(term)) return (null, null);

        var declared = DeclaredQuery(table);
        var query = new List<string>();

        if (declared.Contains("$filter") && matchFields.Count == 1 && ODataLiteral(matchFields[0], term) is { } literal)
            query.Add("$filter=" + Uri.EscapeDataString($"{matchFields[0].Name} eq {literal}"));
        else if (declared.Contains("$top"))
            query.Add($"$top={MaxRows}");

        var (body, error) = await GetAsync(http, table, query, ct);
        if (error != null) return (null, error);

        var records = OpenApiProxy.Records(body);
        var hit = records.FirstOrDefault(r => matchFields.Any(f =>
            string.Equals(Text(r[f.Name]), term.Trim(), StringComparison.OrdinalIgnoreCase)));
        return (hit, null);
    }

    public static async Task<(Page? Page, ProxyFailure? Error)> ListAsync(
        HttpClient http, TableDefinition table, IReadOnlyList<FieldDefinition> searchFields, string? search, int page, int pageSize,
        IReadOnlyList<QueryEngine.Filter>? filters = null, FieldDefinition? sortField = null, bool sortDescending = false, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize <= 0 ? 25 : pageSize, 1, QueryEngine.MaxPageSize);

        var declared = DeclaredQuery(table);
        var query = new List<string>();

        if (declared.Contains("$top")) query.Add($"$top={MaxRows}");

        if (declared.Contains("$filter") && !string.IsNullOrWhiteSpace(search) && searchFields.Count == 1 && IsText(searchFields[0]))
            query.Add("$filter=" + Uri.EscapeDataString($"contains({searchFields[0].Name}, {ODataLiteral(searchFields[0], search)})"));

        var (body, error) = await GetAsync(http, table, query, ct);
        if (error != null) return (null, error);

        var records = OpenApiProxy.Records(body);

        foreach (var f in filters ?? Array.Empty<QueryEngine.Filter>())
            records = records.Where(r => MatchesFilter(r[f.Field.Name], f)).ToList();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var scope = searchFields.Count > 0 ? searchFields.Select(f => f.Name).ToList() : null;
            records = records.Where(r => (scope ?? r.Select(kv => kv.Key).ToList())
                .Any(n => Text(r[n]).Contains(term, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        records = Sorted(records, sortField, sortDescending);

        var total = records.Count;
        var slice = records.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return (new Page(slice, total), null);
    }

    private static bool IsText(FieldDefinition field) =>
        FieldValidation.NormalizeType(field.DataType) is "text" or "longtext" or "email" or "url" or "select";

    // Null means the remote API cannot compare this type or value. The local match decides then.
    internal static string? ODataLiteral(FieldDefinition field, string value)
    {
        value = value.Trim();
        if (IsText(field)) return $"'{new string(value.Where(c => !char.IsControl(c)).ToArray()).Replace("'", "''")}'";
        return FieldValidation.NormalizeType(field.DataType) switch
        {
            "number" or "currency" when decimal.TryParse(value, FieldValidation.Numeric, CultureInfo.InvariantCulture, out var number) =>
                number.ToString(CultureInfo.InvariantCulture),
            "boolean" when bool.TryParse(value, out var flag) => flag ? "true" : "false",
            _ => null
        };
    }

    private static async Task<(JsonNode? Body, ProxyFailure? Error)> GetAsync(HttpClient http, TableDefinition table, List<string> query, CancellationToken ct)
    {
        var url = table.ProxyReadUrl;
        if (ProxyTarget.Problem(url) is { } blocked) return Failed(blocked);
        if (query.Count > 0) url += (url.Contains('?') ? "&" : "?") + string.Join("&", query);

        return await ProxyLog.TraceAsync("read", table.Name, "GET", url, async () =>
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Accept.ParseAdd("application/json");
                req.Headers.UserAgent.ParseAdd(OpenApiProxy.BrowserUserAgent);
                if (Secrets.Unprotect(table.ProxyTokenProtected) is { Length: > 0 } token)
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

                using var resp = await http.SendAsync(req, ct);
                var raw = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                    return Failed($"status {(int)resp.StatusCode}. {OpenApiProxy.TryParseError(raw)}");
                return (MultipartRecord.Decoded(OpenApiProxy.TryParseJson(raw)), (ProxyFailure?)null);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException) { return Failed(ex.Message); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return ((JsonNode?)null, (ProxyFailure?)ProxyFailure.Timeout("The remote service took too long. Try again later.")); }
        },
        r => r.Item2?.Detail ?? Words.Count(OpenApiProxy.Records(r.Item1).Count, "record"));

        // Visitors get a fixed text. The reason can name an internal host.
        (JsonNode?, ProxyFailure?) Failed(string reason)
        {
            Serilog.Log.Warning("Proxy read {Table} failed: {Error}", table.Name, reason);
            return (null, ProxyFailure.Upstream("The remote service could not be reached."));
        }
    }

    private static List<string> DeclaredQuery(TableDefinition table)
    {
        try
        {
            return (JsonNode.Parse(string.IsNullOrWhiteSpace(table.ProxyQueryJson) ? "[]" : table.ProxyQueryJson) as JsonArray)
                ?.Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
        }
        catch (System.Text.Json.JsonException) { return new List<string>(); }
    }

    public static JsonObject Project(JsonObject source, IReadOnlyList<FieldDefinition> visible)
    {
        var result = new JsonObject();
        foreach (var f in visible)
            result[f.Name] = source.TryGetPropertyValue(f.Name, out var v) ? v?.DeepClone() : null;
        return result;
    }

    internal static bool MatchesFilter(JsonNode? value, QueryEngine.Filter filter)
    {
        var text = Text(value);
        switch (filter.Operator)
        {
            case "ne": return !string.Equals(text, filter.Value, StringComparison.OrdinalIgnoreCase);
            case "contains": return text.Contains(filter.Value, StringComparison.OrdinalIgnoreCase);
            case "gt":
            case "lt":
                if (FieldValidation.NormalizeType(filter.Field.DataType) is "date" or "datetime" or "time")
                    return Moment(text) is { } from && Moment(filter.Value) is { } to && (filter.Operator == "gt" ? from > to : from < to);
                if (!double.TryParse(text, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var left)) return false;
                if (!double.TryParse(filter.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var right)) return false;
                return filter.Operator == "gt" ? left > right : left < right;
            default: return string.Equals(text, filter.Value, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static DateTime? Moment(string text) =>
        DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var moment) ? moment : null;

    internal static IReadOnlyList<JsonObject> Sorted(IReadOnlyList<JsonObject> records, FieldDefinition? sortField, bool descending)
    {
        if (sortField is null) return records;
        var key = (JsonObject r) => Text(r[sortField.Name]);
        return (descending ? records.OrderByDescending(key, NumericAwareComparer.Instance)
                            : records.OrderBy(key, NumericAwareComparer.Instance)).ToList();
    }

    private sealed class NumericAwareComparer : IComparer<string>
    {
        public static readonly NumericAwareComparer Instance = new();
        public int Compare(string? x, string? y)
        {
            if (double.TryParse(x, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var lx) &&
                double.TryParse(y, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var ly))
                return lx.CompareTo(ly);
            return string.CompareOrdinal(x, y);
        }
    }

    private static string Text(JsonNode? v) =>
        v is null ? "" : v is JsonValue jv && jv.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? jv.GetValue<string>()
            : v.ToJsonString().Trim('"');
}
