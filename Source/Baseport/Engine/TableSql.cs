using System.Globalization;

namespace Baseport;

// Describes a table the way the SQL page shows it. Records are stored as JSON, so nothing runs this statement.
internal static class TableSql
{
    internal sealed record Column(string Name, string Type, IReadOnlyList<string> Rules, string Definition);

    internal static IReadOnlyList<Column> Columns(TableDefinition table, IReadOnlyDictionary<string, string> tableNames) =>
    [
        .. table.Fields.OrderBy(f => f.Position).ThenBy(f => f.Id, StringComparer.Ordinal).Select(f => Describe(f, tableNames)),
        new("_created_at", "TEXT", ["Not null"], "NOT NULL"),
        new("_updated_at", "TEXT", ["Not null"], "NOT NULL"),
        new("_id", "TEXT", ["Primary key", "Not null"], "PRIMARY KEY NOT NULL")
    ];

    internal static string Create(string name, IReadOnlyList<Column> columns) =>
        $"CREATE TABLE {Quote(name)} (\n{string.Join(",\n", columns.Select(c => $"    {Quote(c.Name)} {c.Type} {c.Definition}".TrimEnd()))}\n)";

    private static Column Describe(FieldDefinition field, IReadOnlyDictionary<string, string> tableNames)
    {
        var type = FieldTypes.Of(field);
        var name = Quote(field.Name);
        var rules = new List<string>();
        var sql = new List<string>();
        void Add(string rule, string definition)
        {
            rules.Add(rule);
            sql.Add(definition);
        }

        if (field.IsRequired) Add("Not null", "NOT NULL");
        if (field.IsUnique || field.IsIdentifier) Add("Unique", "UNIQUE COLLATE NOCASE");
        if (type.Computed) rules.Add("Computed");
        else if (!string.IsNullOrEmpty(field.DefaultValue)) Add($"Default: {field.DefaultValue}", $"DEFAULT {Default(field, type)}");
        if (type.Name == "select" && FieldValidation.ParseOptions(field.OptionsJson) is { Count: > 0 } options)
            Add($"One of {options.Count}", $"CHECK ({name} IN ({string.Join(", ", options.Select(Literal))}))");
        if (type.JsonType == "number" || type.Group == FieldGroups.Text)
        {
            var value = type.JsonType == "number" ? name : $"length({name})";
            var unit = type.JsonType == "number" ? "" : " characters";
            if (field.Min is { } min) Add($"Min: {Number(min)}{unit}", $"CHECK ({value} >= {Number(min)})");
            if (field.Max is { } max) Add($"Max: {Number(max)}{unit}", $"CHECK ({value} <= {Number(max)})");
        }
        if (type.Name == "reference" && FieldValidation.RefTableId(field.OptionsJson) is { } id && tableNames.TryGetValue(id, out var target))
            Add($"References {target}", $"REFERENCES {Quote(target)} (\"_id\")");

        var column = type.JsonType switch { "number" => "REAL", "boolean" => "INTEGER", _ => "TEXT" };
        return new(field.Name, column, rules, string.Join(' ', sql));
    }

    private static string Default(FieldDefinition field, FieldType type) => type.JsonType switch
    {
        "number" when double.TryParse(field.DefaultValue, FieldValidation.Numeric, CultureInfo.InvariantCulture, out var number) => Number(number),
        "boolean" => field.DefaultValue.Equals("true", StringComparison.OrdinalIgnoreCase) ? "1" : "0",
        _ => Literal(field.DefaultValue)
    };

    private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Literal(string value) => $"'{value.Replace("'", "''")}'";
    private static string Quote(string name) => $"\"{name.Replace("\"", "\"\"")}\"";
}
