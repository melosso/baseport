using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Cronos;

namespace Baseport;

// A trigger with named steps, branches, one level of iteration and waits. An array in ActionDef.StepsJson is the older linear form.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed partial record ActionFlow(int Version, FlowTrigger Trigger, IReadOnlyList<FlowStep> Steps)
{
    internal const int MaxSteps = 100;
    internal const int MaxItems = 1000;
    internal const int MaxWaitMinutes = 43_200;
    internal const int MaxRows = 200;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerOptions.Web)
    {
        AllowDuplicateProperties = false,
        MaxDepth = 16,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_]{0,31}\z")]
    internal static partial Regex Name();

    [GeneratedRegex(@"\{([^{}]+)\}")]
    internal static partial Regex Placeholder();

    internal static bool IsFlow(string? json) => json?.TrimStart().StartsWith('{') == true;

    internal static ActionFlow? Read(string? json)
    {
        if (!IsFlow(json)) return null;
        try { return JsonSerializer.Deserialize<ActionFlow>(json!, Options) is { Version: 2, Trigger: not null, Steps: not null } flow ? flow : null; }
        catch (JsonException) { return null; }
    }

    internal string Json() => JsonSerializer.Serialize(this, Options);

    // Shows an older list of steps in the editor. Queued runs keep the original.
    internal static ActionFlow FromSteps(string trigger, string json)
    {
        static Dictionary<string, string> Map(JsonElement step, string name) => step.TryGetProperty(name, out var map) && map.ValueKind == JsonValueKind.Object
            ? map.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString()) : [];
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json);
        var steps = document.RootElement.EnumerateArray().Select((s, i) => s.GetProperty("type").GetString() switch
        {
            "updateRecord" => new FlowStep($"step{i + 1}", FlowStep.Update) { Set = Map(s, "setJson") },
            "httpRequest" => new FlowStep($"step{i + 1}", FlowStep.Http)
            {
                Url = s.GetProperty("url").GetString(),
                Method = (s.TryGetProperty("method", out var method) ? method.GetString() : null)?.ToUpperInvariant() ?? "POST",
                Headers = Map(s, "headers"),
                Body = Map(s, "bodyTemplate"),
                SupportsIdempotency = s.TryGetProperty("supportsIdempotency", out var retry) && retry.ValueKind == JsonValueKind.True
            },
            _ => new FlowStep($"step{i + 1}", FlowStep.Compute) { Expr = s.TryGetProperty("expr", out var expr) ? expr.GetString() : "" }
        }).ToList();
        return new(2, new(trigger), steps);
    }

    internal enum OpKind { Do, Branch, Jump, Each, Next }

    internal sealed record Op(OpKind Kind, FlowStep? Step, IReadOnlyList<int> Targets);

    // The position of a run is an index into this list, which depends only on the immutable version.
    internal IReadOnlyList<Op> Compile()
    {
        var ops = new List<Op>();
        void Add(IReadOnlyList<FlowStep>? steps)
        {
            foreach (var step in steps ?? [])
            {
                var at = ops.Count;
                if (step.Type == FlowStep.Branch)
                {
                    ops.Add(null!);
                    var targets = new List<int>();
                    var exits = new List<int>();
                    foreach (var body in (step.Branches ?? []).Select(b => b.Steps).Append(step.Otherwise ?? []))
                    {
                        targets.Add(ops.Count);
                        Add(body);
                        exits.Add(ops.Count);
                        ops.Add(null!);
                    }
                    ops[at] = new(OpKind.Branch, step, targets);
                    foreach (var exit in exits) ops[exit] = new(OpKind.Jump, null, [ops.Count]);
                }
                else if (step.Type == FlowStep.ForEach)
                {
                    ops.Add(null!);
                    Add(step.Steps);
                    ops.Add(new(OpKind.Next, step, [at + 1]));
                    ops[at] = new(OpKind.Each, step, [ops.Count]);
                }
                else ops.Add(new(OpKind.Do, step, []));
            }
        }
        Add(Steps);
        return ops;
    }

    internal FlowStep? StepAt(int position) => Compile().Skip(position).FirstOrDefault(o => o.Step != null)?.Step;

    internal IEnumerable<FlowStep> All()
    {
        static IEnumerable<FlowStep> Walk(IReadOnlyList<FlowStep>? steps) => (steps ?? []).SelectMany(s =>
            new[] { s }.Concat((s.Branches ?? []).SelectMany(b => Walk(b.Steps))).Concat(Walk(s.Otherwise)).Concat(Walk(s.Steps)));
        return Walk(Steps);
    }

    // Reports every problem with the step it belongs to. Publication requires an empty list.
    internal IReadOnlyList<FlowIssue> Check(TableDefinition table, IReadOnlyDictionary<string, TableDefinition> tables, IReadOnlyDictionary<string, Connection> connections)
    {
        var issues = new List<FlowIssue>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        void Report(string id, string message) => issues.Add(new(id, message));

        if (Trigger.Problem() is { } trigger) Report(FlowTrigger.Id, trigger);
        if (Steps.Count == 0) Report(FlowTrigger.Id, "Add at least one step.");
        if (All().Count() > MaxSteps) Report(FlowTrigger.Id, $"Use at most {MaxSteps} steps.");

        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Trigger.HasRecord) foreach (var field in table.Fields.Where(f => !FieldTypes.Of(f).Secret)) scope[field.Name] = Kind(field);
        foreach (var (name, type) in Trigger.Outputs()) scope["event." + name] = type;

        void Expression(FlowStep step, string label, string? expression, Dictionary<string, string> known, string? expected = null)
        {
            if (string.IsNullOrWhiteSpace(expression)) { Report(step.Id, $"{label}: enter a value."); return; }
            if (expression.Length > 4000) { Report(step.Id, $"{label}: use at most 4,000 characters."); return; }
            if (JsExpr.Validate(expression, known.Keys) is { Valid: false } invalid) { Report(step.Id, $"{label}: {invalid.Errors[0]}"); return; }
            if (expected != null && known.TryGetValue(FlowState.Reference(expression) ?? "", out var actual) && !Fits(actual, expected))
                Report(step.Id, $"{label}: expects {expected}, not {actual}.");
        }

        void Values(FlowStep step, TableDefinition target, Dictionary<string, string> known)
        {
            if (step.Set is not { Count: > 0 }) Report(step.Id, "Set at least one field.");
            foreach (var (name, expression) in step.Set ?? new Dictionary<string, string>())
                if (target.Fields.Find(f => f.Name == name) is not { } field || FieldTypes.Of(field).Computed || FieldTypes.Of(field).Secret)
                    Report(step.Id, $"'{name}' cannot be set on {target.Name}.");
                else Expression(step, field.Label.Length > 0 ? field.Label : name, expression, known, Kind(field));
        }

        void Walk(IReadOnlyList<FlowStep>? steps, Dictionary<string, string> known, bool inLoop)
        {
            foreach (var step in steps ?? [])
            {
                if (step?.Id == null || !Name().IsMatch(step.Id) || !ids.Add(step.Id)) { Report(step?.Id ?? "", "Give every step its own ID."); continue; }
                if (step.Name is { Length: > 128 }) Report(step.Id, "Use a name of at most 128 characters.");
                var target = step.Table == null ? null : tables.GetValueOrDefault(step.Table);
                if (step.Type is FlowStep.Query or FlowStep.Create && (target == null || target.IsProxy)) { Report(step.Id, "Choose a local table."); continue; }
                void Output(string name, string type) => known[$"steps.{step.Id}.{name}"] = type;
                void Filters(IReadOnlyList<FlowFilter>? filters, TableDefinition of)
                {
                    foreach (var filter in filters ?? [])
                        if (of.Fields.Find(f => f.Name == filter.Field) is not { } field || FieldTypes.Of(field).Secret || !QueryEngine.FilterOperators.Contains(filter.Op))
                            Report(step.Id, "Choose a field and a comparison for every filter.");
                        else Expression(step, field.Name, filter.Value, known);
                }

                switch (step.Type)
                {
                    case FlowStep.Branch:
                        if (step.Branches is not { Count: > 0 and <= 10 }) Report(step.Id, "Add between 1 and 10 conditions.");
                        if (step.Otherwise == null) Report(step.Id, "Keep the path for records that match no condition.");
                        foreach (var branch in step.Branches ?? [])
                        {
                            if (!Name().IsMatch(branch.Id ?? "") || !ids.Add(branch.Id!)) Report(step.Id, "Give every condition its own ID.");
                            Expression(step, string.IsNullOrWhiteSpace(branch.Name) ? "Condition" : branch.Name, branch.When, known);
                            Walk(branch.Steps, new(known), inLoop);
                        }
                        Walk(step.Otherwise, new(known), inLoop);
                        break;
                    case FlowStep.Filter:
                        Expression(step, "Condition", step.When, known);
                        break;
                    case FlowStep.Wait:
                        if (step.Minutes is not (>= 1 and <= MaxWaitMinutes)) Report(step.Id, "Wait between 1 minute and 30 days.");
                        break;
                    case FlowStep.Review:
                        if (inLoop) Report(step.Id, "Move this step out of the iteration.");
                        if (!Trigger.HasRecord || Trigger.Type == ActionTriggers.OnDelete) Report(step.Id, "Use a trigger that belongs to a record.");
                        if (step.Expire is not (>= 1 and <= MaxWaitMinutes)) Report(step.Id, "Let a review expire after 1 minute to 30 days.");
                        if (step.Due is { } due && (due < 1 || due > step.Expire) || step.Remind is { } remind && (remind < 1 || remind > step.Expire))
                            Report(step.Id, "Set the due date and the reminder before the review expires.");
                        if (step.Show is not { Count: > 0 } || step.Show.Any(n => table.Fields.Find(f => f.Name == n) is not { } shown || FieldTypes.Of(shown).Secret))
                            Report(step.Id, "Choose the fields that the reviewer sees.");
                        if (step.Requester != null && !table.Fields.Any(f => f.Name == step.Requester && FieldValidation.NormalizeType(f.DataType) == "text"))
                            Report(step.Id, "Choose a text field that holds the account ID of the requester.");
                        if (step.Lines != null && Reviews.ParentField(tables.GetValueOrDefault(step.Lines), table.Id) == null)
                            Report(step.Id, "Choose a table for the lines that refers to this table.");
                        Output("outcome", "text");
                        Output("reason", "text");
                        Output("reviewer", "text");
                        break;
                    case FlowStep.Compute:
                        Expression(step, "Value", step.Expr, known);
                        Output("value", "any");
                        break;
                    case FlowStep.Query:
                        if (step.Limit is not (>= 1 and <= MaxRows)) Report(step.Id, $"Read between 1 and {MaxRows} records.");
                        Filters(step.Filters, target!);
                        Output("count", "number");
                        Output("items", "list");
                        foreach (var (name, type) in Columns(target!)) Output("first." + name, type);
                        break;
                    case FlowStep.Create:
                        Values(step, target!, known);
                        Output("id", "text");
                        break;
                    case FlowStep.Update:
                        if (step.Table == null && (!Trigger.HasRecord || Trigger.Type == ActionTriggers.OnDelete)) { Report(step.Id, "Choose the table to update."); break; }
                        if (step.Table != null)
                        {
                            if (target == null || target.IsProxy) { Report(step.Id, "Choose a local table."); break; }
                            if (step.Filters is not { Count: > 0 }) Report(step.Id, "Choose how to find the record.");
                            Filters(step.Filters, target);
                        }
                        Values(step, target ?? table, known);
                        Output("id", "text");
                        Output("changed", "boolean");
                        break;
                    case FlowStep.Http:
                        Request(step, known);
                        break;
                    case FlowStep.ForEach:
                        if (inLoop) { Report(step.Id, "Move this step out of the other iteration."); break; }
                        if (step.Max is not (>= 1 and <= MaxItems)) Report(step.Id, $"Process between 1 and {MaxItems} items.");
                        if (step.Steps is not { Count: > 0 }) Report(step.Id, "Add a step for each item.");
                        var body = new Dictionary<string, string>(known);
                        var source = All().FirstOrDefault(s => s.Id == step.Source);
                        if (source == null || known.GetValueOrDefault($"steps.{step.Source}.items") != "list") Report(step.Id, "Choose an earlier step that returns a list.");
                        else foreach (var (name, type) in source.Type == FlowStep.Query && tables.TryGetValue(source.Table ?? "", out var rows)
                            ? Columns(rows) : (source.Fields ?? []).Select(f => (f.Name, f.Type))) body["item." + name] = type;
                        Walk(step.Steps, body, true);
                        Output("count", "number");
                        break;
                    default:
                        Report(step.Id, $"Unknown step type '{step.Type}'.");
                        break;
                }

                void Request(FlowStep http, Dictionary<string, string> values)
                {
                    var connection = http.Connection == null ? null : connections.GetValueOrDefault(http.Connection);
                    if (http.Connection != null && (connection == null || ConnectionProtocols.IsSql(connection.Protocol))) Report(http.Id, "Choose a web connection.");
                    else if (http.Connection == null && ProxyTarget.Problem(Placeholder().Replace(http.Url ?? "", "x")) is { } blocked) Report(http.Id, blocked);
                    foreach (Match part in Placeholder().Matches(http.Url ?? "")) Expression(http, "URL", part.Groups[1].Value, values);
                    if (!FieldValidation.ProxyMethods.Contains(http.Method ?? "")) Report(http.Id, "Choose a request method.");
                    foreach (var (name, expression) in http.Body ?? new Dictionary<string, string>()) Expression(http, name, expression, values);
                    var names = new HashSet<string>();
                    foreach (var field in http.Fields ?? [])
                        if (!Name().IsMatch(field.Name ?? "") || !names.Add(field.Name!) || !FlowTrigger.Types.Contains(field.Type)) Report(http.Id, "Give every response field its own name and a type.");
                        else if (http.Items == null) Output(field.Name!, field.Type);
                    if (http.Items != null && http.Fields is not { Count: > 0 }) Report(http.Id, "Name the fields to read from each item.");
                    Output("status", "number");
                    if (http.Items == null) return;
                    Output("count", "number");
                    Output("items", "list");
                }
            }
        }
        Walk(Steps, scope, false);
        return issues;
    }

    internal static IEnumerable<(string Name, string Type)> Columns(TableDefinition table) =>
        table.Fields.Where(f => !FieldTypes.Of(f).Secret).Select(f => (f.Name, Kind(f))).Prepend(("id", "text"));

    private static string Kind(FieldDefinition field) => FieldTypes.Of(field) switch
    {
        { Computed: true } => "any",
        { Shape: not FieldShape.Scalar } => "list",
        { JsonType: "number" } => "number",
        { JsonType: "boolean" } => "boolean",
        { JsonFormat: "date" } => "date",
        _ => "text"
    };

    private static bool Fits(string actual, string expected) =>
        actual == expected || actual == "any" || expected == "any" || expected == "text" && actual != "list" || expected == "date" && actual == "text";
}

internal sealed record FlowIssue(string StepId, string Message);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FlowTrigger(string Type, string? Cron = null, string? Zone = null, IReadOnlyList<FlowField>? Fields = null)
{
    internal const string Id = "trigger";
    internal static readonly string[] Types = ["text", "number", "boolean", "date"];

    internal bool HasRecord => ActionTriggers.Records.Contains(Type) || Type == ActionTriggers.Button;

    internal IEnumerable<(string Name, string Type)> Outputs() => Type switch
    {
        ActionTriggers.Schedule => [("occurrence", "text"), ("date", "date")],
        ActionTriggers.Webhook => (Fields ?? []).Select(f => (f.Name, f.Type)).Prepend(("id", "text")),
        ActionTriggers.Button => [("recordId", "text"), ("user", "text")],
        _ => [("recordId", "text")]
    };

    internal string? Problem()
    {
        if (Type == ActionTriggers.Schedule)
        {
            if (Jobs.Validate(Cron ?? "") is { } cron) return cron;
            return Zone == null || !TimeZoneInfo.TryFindSystemTimeZoneById(Zone, out _) ? "Choose a time zone." : null;
        }
        if (Type == ActionTriggers.Webhook)
        {
            var names = new HashSet<string>(["id"]);
            return (Fields ?? []).All(f => ActionFlow.Name().IsMatch(f.Name ?? "") && names.Add(f.Name!) && Types.Contains(f.Type)) ? null
                : "Give every event field its own name and a type.";
        }
        return Type == ActionTriggers.Button || ActionTriggers.Records.Contains(Type) ? null : "Choose a trigger.";
    }

    // The clock may skip or repeat an hour. Cronos runs once in both cases.
    internal DateTime? NextAfter(DateTime utc) =>
        Type == ActionTriggers.Schedule && Cron != null && Zone != null && TimeZoneInfo.TryFindSystemTimeZoneById(Zone, out var zone)
            ? Jobs.Parse(Cron).GetNextOccurrence(utc, zone) : null;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FlowField(string Name, string Type = "text");

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FlowFilter(string Field, string Op, string Value);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FlowBranch(string Id, string Name, string When, IReadOnlyList<FlowStep> Steps);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FlowStep(string Id, string Type, string? Name = null)
{
    internal const string Branch = "branch";
    internal const string Filter = "filter";
    internal const string ForEach = "forEach";
    internal const string Wait = "wait";
    internal const string Compute = "compute";
    internal const string Query = "query";
    internal const string Create = "create";
    internal const string Update = "update";
    internal const string Http = "http";
    internal const string Review = "review";

    public string? When { get; init; }
    public IReadOnlyList<FlowBranch>? Branches { get; init; }
    public IReadOnlyList<FlowStep>? Otherwise { get; init; }

    public string? Source { get; init; }
    public int? Max { get; init; }
    public bool? ContinueOnError { get; init; }
    public IReadOnlyList<FlowStep>? Steps { get; init; }

    public int? Minutes { get; init; }
    public string? Expr { get; init; }

    public string? Table { get; init; }
    public IReadOnlyList<FlowFilter>? Filters { get; init; }
    public int? Limit { get; init; }
    public IReadOnlyDictionary<string, string>? Set { get; init; }
    public bool? SkipMissing { get; init; }

    // Times are in minutes after the request.
    public string? Assignee { get; init; }
    public string? Requester { get; init; }
    public IReadOnlyList<string>? Show { get; init; }
    public string? Lines { get; init; }
    public int? Due { get; init; }
    public int? Remind { get; init; }
    public int? Expire { get; init; }

    public string? Connection { get; init; }
    public string? Url { get; init; }
    public string? Method { get; init; }
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
    public IReadOnlyDictionary<string, string>? Body { get; init; }
    public bool? SupportsIdempotency { get; init; }
    // The path to a list in the response. An empty path is the response itself.
    public string? Items { get; init; }
    public IReadOnlyList<FlowField>? Fields { get; init; }
}

// What a run remembers between steps. It is stored with the position, in the transaction that saves the step.
internal sealed class FlowState
{
    internal const int MaxBytes = 512 * 1024;

    public JsonObject? Data { get; set; }
    public JsonObject Event { get; set; } = [];
    public JsonObject Out { get; set; } = [];
    public FlowLoop? Loop { get; set; }
    // The customer of the record that started the run. Every read and write stays inside it.
    public string? Scope { get; set; }

    internal static FlowState Read(string json) =>
        json.Length == 0 ? new() : JsonSerializer.Deserialize<FlowState>(json, JsonSerializerOptions.Web)!;

    internal string Json()
    {
        var json = JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
        return json.Length <= MaxBytes ? json : throw new FlowStopException("The results of this run are too large. Read fewer records.");
    }

    private JsonNode? Item => Loop is { } loop ? (Out[loop.Source]?["items"] as JsonArray)?[loop.Current.Index] : null;

    internal JsonNode? Get(string path)
    {
        var parts = path.Split('.', 4);
        return parts[0] switch
        {
            "event" when parts.Length == 2 => Event[parts[1]],
            "item" when parts.Length > 1 => Item?[path["item.".Length..]],
            "steps" when parts.Length == 4 && parts[2] == "first" => (Out[parts[1]]?["items"] as JsonArray)?.FirstOrDefault()?[parts[3]],
            "steps" when parts.Length == 3 => Out[parts[1]]?[parts[2]],
            _ => Data?[path]
        };
    }

    // A plain reference keeps its stored value, so a code such as 007 stays text.
    internal static string? Reference(string expression) => JsExpr.Reference(expression);

    internal JsonNode? Value(string expression) => Reference(expression) is { } path ? Get(path)?.DeepClone() : JsExpr.Evaluate(expression, Get) switch
    {
        double d => JsonValue.Create(d),
        bool b => JsonValue.Create(b),
        string s => JsonValue.Create(s),
        _ => null
    };

    internal bool Test(string expression) => JsExpr.EvaluateBool(expression, Get);
}

internal sealed class FlowLoop
{
    public string Id { get; set; } = "";
    public string Source { get; set; } = "";
    public int At { get; set; }
    public List<FlowItem> Queue { get; set; } = [];
    public List<FlowItem> Failed { get; set; } = [];
    public string Error { get; set; } = "";
    [JsonIgnore] public FlowItem Current => Queue[At];
}

// An item resumes at the step that failed, with the results of its earlier steps.
internal sealed record FlowItem(int Index, int Step, JsonObject? Out = null);
