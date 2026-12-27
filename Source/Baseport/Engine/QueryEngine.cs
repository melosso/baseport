using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Baseport;

public static class QueryEngine
{
    public const int MaxPageSize = 200;

    public const int CountCeiling = 2000;

    public sealed record Filter(FieldDefinition Field, string Operator, string Value);

    public static readonly string[] FilterOperators = { "eq", "ne", "gt", "lt", "contains" };

    public static IReadOnlyList<Filter> ParseFilters(IReadOnlyList<FieldDefinition> fields, JsonNode? node)
    {
        var result = new List<Filter>();
        if (node is not JsonArray arr) return result;
        foreach (var item in arr.OfType<JsonObject>())
        {
            var field = fields.FirstOrDefault(f => f.Name == (item["field"]?.GetValue<string>() ?? ""));
            if (field is null) continue;
            var op = item["op"]?.GetValue<string>() ?? "eq";
            if (!FilterOperators.Contains(op)) op = "eq";
            result.Add(new Filter(field, op, item["value"]?.ToString() ?? ""));
        }
        return result;
    }

    public sealed record ListPage(IReadOnlyList<Record> Records, int Total, int Page, int PageSize, bool HasMore)
    {
        public int TotalPages => PageSize <= 0 ? 1 : (int)Math.Ceiling(Total / (double)PageSize);

        public bool CountExact => Total < CountCeiling;

        public string? NextCursor { get; init; }
    }

    public readonly record struct Cursor(DateTime CreatedAt, string Id)
    {
        public string Encode() => Base64Url(JsonSerializer.SerializeToUtf8Bytes(new CursorDto(CreatedAt.ToString("O", CultureInfo.InvariantCulture), Id)));

        public static Cursor? Decode(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            try
            {
                var padded = value.Replace('-', '+').Replace('_', '/');
                padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
                var dto = JsonSerializer.Deserialize<CursorDto>(Convert.FromBase64String(padded));
                if (dto is null || string.IsNullOrEmpty(dto.I)) return null;
                if (!DateTime.TryParse(dto.C, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var created)) return null;
                return new Cursor(created, dto.I);
            }
            catch (Exception e) when (e is JsonException or FormatException or ArgumentException)
            {
                return null;
            }
        }

        private static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private sealed record CursorDto(string C, string I);

    public static async Task<Record?> LookupAsync(AppDbContext db, TableDefinition table, IReadOnlyList<FieldDefinition> matchFields, string term,
        IReadOnlyList<FieldDefinition>? accessFields = null, AccessCaller access = default, CancellationToken ct = default)
    {
        if (matchFields.Count == 0 || string.IsNullOrWhiteSpace(term)) return null;

        var args = new List<object> { table.Id, EscapeLike(term.Trim()) };
        var restriction = accessFields is not null && RecordAccess.ListClause(table, accessFields, "r", access, args) is { } clause
            ? $" AND ({clause})" : "";
        var conditions = string.Join(" OR ", matchFields.Select(f => $"{Column(f)} LIKE {{1}} ESCAPE '\\'"));
        var sql = $$"""
            SELECT r."Id", r."TableId", r."JsonData", r."CreatedAt", r."UpdatedAt"
            FROM "_records" r
            WHERE r."TableId" = {0} AND ({{conditions}}){{restriction}}
            ORDER BY r."CreatedAt" DESC
            LIMIT 1
            """;
        var rows = await db.Records.FromSqlRaw(sql, args.ToArray()).AsNoTracking().ToListAsync(ct);
        return rows.FirstOrDefault();
    }

    public static async Task<ListPage> ListAsync(
        AppDbContext db,
        TableDefinition table,
        IReadOnlyList<FieldDefinition> searchFields,
        FieldDefinition? sortField,
        bool sortDescending,
        string? query,
        int page,
        int pageSize,
        IReadOnlyList<Filter>? filters = null,
        IReadOnlyList<FieldDefinition>? accessFields = null,
        AccessCaller access = default,
        Cursor? cursor = null,
        string? systemSort = null,
        bool literal = false,
        string? recordId = null,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize <= 0 ? 25 : pageSize, 1, MaxPageSize);

        var args = new List<object> { table.Id };
        var where = "r.\"TableId\" = {0}";

        if (accessFields is not null && RecordAccess.ListClause(table, accessFields, "r", access, args) is { } clause)
            where += $" AND ({clause})";

        if (recordId != null)
        {
            where += $" AND r.\"Id\" = {{{args.Count}}}";
            args.Add(recordId);
        }

        foreach (var f in filters ?? Array.Empty<Filter>())
        {
            var slot = args.Count;
            args.Add(f.Operator == "contains" ? EscapeLike(f.Value) : Typed(f));
            where += f.Operator switch
            {
                "ne" => $" AND {Column(f.Field)} <> {{{slot}}}",
                "gt" => $" AND {Ordered(f.Field, Column(f.Field))} > {Ordered(f.Field, $"{{{slot}}}")}",
                "lt" => $" AND {Ordered(f.Field, Column(f.Field))} < {Ordered(f.Field, $"{{{slot}}}")}",
                "contains" => $" AND {Column(f.Field)} LIKE '%' || {{{slot}}} || '%' ESCAPE '\\'",
                _ => $" AND {Column(f.Field)} = {{{slot}}}"
            };
        }

        var search = "";
        string? rankJoin = null;
        var isRegex = false;
        if (!string.IsNullOrWhiteSpace(query))
        {
            var slot = args.Count;
            var term = query.Trim();

            isRegex = !literal && term.Length > 2 && term[0] == '/' && term[^1] == '/';
            var hasWildcard = !isRegex && (term.Contains('*') || term.Contains('%'));
            var op = isRegex ? "REGEXP" : "LIKE";
            var escapeClause = isRegex || hasWildcard ? "" : " ESCAPE '\\'";

            bool Unsearchable(FieldDefinition f) => FieldTypes.Of(f).Secret || accessFields is not null && !string.IsNullOrWhiteSpace(f.ReadRule);
            var scope = searchFields;
            if (scope.Count == 0)
            {
                var all = await db.Fields.AsNoTracking().Where(f => f.TableId == table.Id).ToListAsync();
                if (all.Any(Unsearchable)) scope = all;
            }
            var named = scope.Count > 0;
            scope = scope.Where(f => !Unsearchable(f)).ToList();

            string? match = null;
            if (!isRegex && !hasWildcard && !named && RecordSearch.MatchExpression(table.Id, term) is { } expression && await RecordSearch.AvailableAsync(db))
                match = expression;

            var pattern = isRegex ? term[1..^1]
                : hasWildcard ? term.Replace('*', '%')
                : $"%{EscapeLike(term)}%";
            args.Add(match ?? pattern);
            if (named)
                search = scope.Count == 0
                    ? " AND 0"
                    : " AND (" + string.Join(" OR ", scope.Select(f => $"{Column(f)} {op} {{{slot}}}{escapeClause}")) + ")";
            else if (match is not null)
            {

                search = RecordSearch.Clause("r", slot);
                rankJoin = RecordSearch.RankJoin(slot);
            }
            else

                search = $" AND EXISTS (SELECT 1 FROM json_each(r.\"JsonData\") je WHERE je.value {op} {{{slot}}}{escapeClause})";
        }

        var countSql = $"""
            SELECT COUNT(*) AS "Value" FROM (
                SELECT 1 FROM "_records" r WHERE {where}{search} LIMIT {CountCeiling}
            )
            """;
        var total = await SearchedAsync(db.Database.SqlQueryRaw<int>(countSql, args.ToArray()).SingleAsync(ct), isRegex);

        var ranked = rankJoin is not null && sortField is null;
        var order = ranked
            ? "m.\"Rank\""
            : sortField is not null
                ? Column(sortField)
                : systemSort == "UpdatedAt" ? "r.\"UpdatedAt\"" : "r.\"CreatedAt\"";
        var direction = ranked || !sortDescending ? "ASC" : "DESC";

        var keyset = "";
        if (cursor is { } from)
        {
            var createdSlot = args.Count;
            args.Add(from.CreatedAt);
            var idSlot = args.Count;
            args.Add(from.Id);
            keyset = $" AND (r.\"CreatedAt\" < {{{createdSlot}}} OR (r.\"CreatedAt\" = {{{createdSlot}}} AND r.\"Id\" < {{{idSlot}}}))";
        }

        var pageSql = $$"""
            SELECT r."Id", r."TableId", r."JsonData", r."CreatedAt", r."UpdatedAt"
            FROM "_records" r{{(ranked ? rankJoin : "")}}
            WHERE {{where}}{{(ranked ? "" : search)}}{{keyset}}
            ORDER BY {{order}} {{direction}}, r."Id" DESC
            LIMIT {{pageSize + 1}} OFFSET {{(keyset.Length > 0 ? 0 : (page - 1) * pageSize)}}
            """;
        var records = await SearchedAsync(db.Records.FromSqlRaw(pageSql, args.ToArray()).AsNoTracking().ToListAsync(ct), isRegex);

        var hasMore = records.Count > pageSize;
        if (hasMore) records.RemoveAt(records.Count - 1);

        var next = hasMore && records.Count > 0 && CursorsApply(sortField, rankJoin, systemSort)
            ? new Cursor(records[^1].CreatedAt, records[^1].Id).Encode()
            : null;
        return new ListPage(records, total, page, pageSize, hasMore) { NextCursor = next };
    }

    // A lookaround pattern has a time limit per value, and reaching it aborts the statement.
    private static async Task<T> SearchedAsync<T>(Task<T> query, bool isRegex)
    {
        try { return await query; }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (isRegex && ex.SqliteErrorCode == 1) { throw new SearchPatternException(); }
    }

    public static bool CursorsApply(FieldDefinition? sortField, string? rankJoin, string? systemSort = null) =>
        sortField is null && rankJoin is null && systemSort is null or "CreatedAt";

    public static JsonObject Project(Record record, IReadOnlyList<FieldDefinition> visible)
    {
        var source = JsonNode.Parse(string.IsNullOrWhiteSpace(record.JsonData) ? "{}" : record.JsonData) as JsonObject ?? new JsonObject();
        var result = new JsonObject();
        foreach (var f in visible.Where(f => !FieldTypes.Of(f).Secret))
            result[f.Name] = source.TryGetPropertyValue(f.Name, out var v) ? v?.DeepClone() : null;
        return result;
    }

    // SQLite never finds a stored number or boolean equal to text.
    private static string Ordered(FieldDefinition field, string sql) =>
        FieldValidation.NormalizeType(field.DataType) is "date" or "datetime" or "time" ? $"julianday({sql})" : $"CAST({sql} AS REAL)";

    private static object Typed(Filter filter) => RecordEngine.CoerceText(filter.Field.DataType, filter.Value) switch
    {
        JsonValue v when v.TryGetValue<double>(out var number) => number,
        JsonValue v when v.TryGetValue<bool>(out var flag) => flag ? 1 : 0,
        _ => filter.Value
    };

    private static string Column(FieldDefinition field) =>
        RecordIndexes.ColumnFor(field) is { } column
            ? $"r.\"{column}\""
            : JsonPath(field.Name);

    internal static string JsonPathFor(string fieldName, string alias) => JsonPath(fieldName, alias);

    private static string JsonPath(string fieldName, string alias = "r") =>
        $"json_extract({alias}.\"JsonData\", '$.\"{fieldName.Replace("'", "''").Replace("\"", "\"\"")}\"')";

    private static string EscapeLike(string term) =>
        term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public static IReadOnlyList<FieldDefinition> Resolve(IReadOnlyList<FieldDefinition> fields, JsonNode? names)
    {
        if (names is not JsonArray arr) return new List<FieldDefinition>();
        var wanted = arr.Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList();
        return wanted
            .Select(n => fields.FirstOrDefault(f => f.Name == n))
            .Where(f => f is not null)
            .Select(f => f!)
            .ToList();
    }

    public static JsonObject ParseConfig(string? configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson)) return new JsonObject();
        try { return JsonNode.Parse(configJson) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { return new JsonObject(); }
    }
}

public sealed class SearchPatternException() : BadHttpRequestException("The search pattern takes too long. Simplify it.");
