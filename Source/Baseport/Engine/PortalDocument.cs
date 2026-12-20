using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace Baseport;

// An app arranges screens. It refers to published form releases and never copies their definitions.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed partial record PortalDocument(int Version, string Title, PortalTheme Theme, IReadOnlyList<PortalScreen> Screens)
{
    internal const int MaxScreens = 50;
    internal const int MaxBlocks = 50;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerOptions.Web) { AllowDuplicateProperties = false };

    internal static PortalDocument Read(string json) =>
        JsonSerializer.Deserialize<PortalDocument>(json, Options) ?? throw new JsonException("Invalid app document.");

    internal string Json() => JsonSerializer.Serialize(this, Options);

    [GeneratedRegex(@"\A#[0-9a-fA-F]{6}\z")]
    private static partial Regex Color();

    // A draft may still miss a form or a destination. Only the shape and the limits are checked here.
    internal string? ShapeProblem()
    {
        if (Version != 1 || Theme == null || Screens == null) return "Expected a version 1 app with a theme and screens.";
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 200) return "Enter an app title of at most 200 characters.";
        if (Theme.Accent == null || !Color().IsMatch(Theme.Accent)) return "Enter the accent color as #rrggbb.";
        if (Theme.Font is not ("sans" or "serif") || Theme.Spacing is not ("comfortable" or "compact")) return "Choose a listed font and spacing.";
        if (Screens.Count > MaxScreens) return $"Use at most {MaxScreens} screens.";
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var screen in Screens)
        {
            if (screen?.Id == null || !FormAccess.IsId(screen.Id) || !ids.Add(screen.Id)) return "Give every screen its own ID.";
            if (string.IsNullOrWhiteSpace(screen.Title) || screen.Title.Length > 200) return "Enter a title of at most 200 characters for every screen.";
            if (screen.Columns is not { Count: 1 or 2 } || screen.Columns.Any(c => c == null)) return "Use one or two columns on a screen.";
            if (screen.Blocks.Count() > MaxBlocks) return $"Use at most {MaxBlocks} components on a screen.";
            foreach (var block in screen.Blocks)
            {
                if (block?.Id == null || !FormAccess.IsId(block.Id) || !ids.Add(block.Id)) return "Give every component its own ID.";
                if (block.Type is not (PortalBlock.Heading or PortalBlock.Paragraph or PortalBlock.Button or PortalBlock.Placement)) return "Use a supported component.";
                if (block.Text is not { Length: <= 4000 }) return "Use at most 4,000 characters in a component.";
                if (block.Operations?.Any(o => !PortalBlock.AllOperations.Contains(o)) == true) return "Choose supported operations.";
            }
        }
        return null;
    }

    internal PortalScreen? Screen(string? id) => Screens.FirstOrDefault(s => s.Id == id);

    internal IEnumerable<(PortalScreen Screen, PortalBlock Block)> Placements() =>
        from screen in Screens from block in screen.Blocks where block.Type == PortalBlock.Placement select (screen, block);

    internal async Task<IReadOnlyList<PortalIssue>> CheckAsync(AppDbContext db, CancellationToken ct)
    {
        var issues = new List<PortalIssue>();
        if (!Screens.Any(s => s.InMenu)) issues.Add(new("", "", "Show at least one screen in the menu."));
        var placed = new Dictionary<string, PortalSource>();
        foreach (var (screen, block) in Placements())
        {
            void Report(string message) => issues.Add(new(screen.Id, block.Id, message));
            if (block.Form == null || block.Release == null)
            {
                Report(block.Form == null ? "Choose a published form." : "Publish this form, then choose its version.");
                continue;
            }
            var source = await PortalAccess.SourceAsync(db, block.Form, block.Release, ct);
            if (source == null) { Report("This form version was withdrawn or no longer exists. Choose another version."); continue; }
            if (source.Problem is { } problem) { Report(problem); continue; }
            placed[block.Id] = source;
            if (block.OpenFrom != null)
            {
                if (block.Operations is not [FormActions.Submit]) Report("A form in a dialog can only create records.");
                if (block.Text.Trim().Length == 0) Report("Enter a button label.");
                if (block.OpenFrom != PortalBlock.FromButton && await SubjectProblemAsync(db, screen, block, source, ct) is { } subject) Report(subject);
                continue;
            }
            var allowed = source.Operations;
            if (block.Operations is not { Count: > 0 }) Report("Allow at least one operation.");
            else if (block.Operations.Except(allowed).Any()) Report("The form does not support every selected operation.");
            else if (block.Operations.Contains(FormActions.Update) && !block.Operations.Contains(FormActions.View)) Report("Editing requires viewing.");
        }
        foreach (var screen in Screens)
        {
            if (screen.Blocks.Count(b => placed.ContainsKey(b.Id) && b.Allows(FormActions.View)) > 1)
                issues.Add(new(screen.Id, "", "Show one record per screen. Move the other form to its own screen."));
            foreach (var block in screen.Blocks)
            {
                if (block.Type == PortalBlock.Button && block.Text.Trim().Length == 0) issues.Add(new(screen.Id, block.Id, "Enter a button label."));
                if (block.Type == PortalBlock.Button && block.OpenFrom != null)
                {
                    if (await ActionProblemAsync(db, screen, block, ct) is { } action) issues.Add(new(screen.Id, block.Id, action));
                    continue;
                }
                if (block.Target == null)
                {
                    if (block.Type == PortalBlock.Button) issues.Add(new(screen.Id, block.Id, "Choose the screen this button opens."));
                    continue;
                }
                if (Screen(block.Target) is not { } target) issues.Add(new(screen.Id, block.Id, "Choose an existing screen to open."));
                else if (placed.TryGetValue(block.Id, out var source) && !target.Blocks.Any(b => b.Allows(FormActions.View) &&
                    placed.TryGetValue(b.Id, out var detail) && detail.TableId == source.TableId))
                    issues.Add(new(screen.Id, block.Id, $"Add a form that shows records from the same table to '{target.Title}'."));
            }
        }
        return issues;
    }

    private static async Task<string?> ActionProblemAsync(AppDbContext db, PortalScreen screen, PortalBlock block, CancellationToken ct)
    {
        if (screen.Blocks.FirstOrDefault(b => b.Id == block.OpenFrom && b.Allows(PortalBlock.ListRecords)) is not { Form: { } form, Release: { } release } ||
            await PortalAccess.SourceAsync(db, form, release, ct) is not { Problem: null } list) return "Choose a list on this screen.";
        return await db.Actions.AnyAsync(a => a.Id == block.Action && a.IsEnabled && a.TriggerKind == ActionTriggers.Button && a.TableId == list.TableId, ct) ? null
            : "Choose a published action with a button trigger on the same table.";
    }

    private static async Task<string?> SubjectProblemAsync(AppDbContext db, PortalScreen screen, PortalBlock block, PortalSource source, CancellationToken ct)
    {
        if (screen.Blocks.FirstOrDefault(b => b.Id == block.OpenFrom && b.Allows(PortalBlock.ListRecords)) is not { Form: { } form, Release: { } release } ||
            await PortalAccess.SourceAsync(db, form, release, ct) is not { Problem: null } list) return "Choose a list on this screen.";
        return PortalSubject.Choices(source).Any(f => f.Id == block.Subject && FieldValidation.RefTableId(f.OptionsJson) == list.TableId) ? null
            : "Choose the field that receives the selected row.";
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PortalTheme(string Accent = "#1a1a1a", string Font = "sans", string Spacing = "comfortable");

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PortalScreen(string Id, string Title, bool InMenu, IReadOnlyList<IReadOnlyList<PortalBlock>> Columns)
{
    internal IEnumerable<PortalBlock> Blocks => Columns.SelectMany(c => c);
}

// Target is the screen a button opens, or the screen that shows a record from this form or list.
// Action is the automation a button starts for a row of the list in OpenFrom.
// OpenFrom shows a form in a dialog, from a button or from the rows of a list. Subject is the field ID that receives the selected row.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PortalBlock(string Id, string Type, string Text = "", string? Form = null, string? Release = null,
    IReadOnlyList<string>? Operations = null, string? Target = null, string? OpenFrom = null, string? Subject = null, string? Action = null)
{
    internal const string Heading = "heading";
    internal const string Paragraph = "text";
    internal const string Button = "button";
    internal const string Placement = "form";
    internal const string ListRecords = "list";
    internal const string FromButton = "button";

    internal static readonly string[] AllOperations = [FormActions.Submit, FormActions.View, FormActions.Update, ListRecords];

    internal bool Allows(string operation) => Type == Placement && Operations?.Contains(operation) == true;
}

internal sealed record PortalIssue(string ScreenId, string BlockId, string Message);

internal sealed record PortalSource(FormConfig Form, string TableId, IReadOnlyList<string> Operations, string? Problem, TableDefinition? Table = null);
