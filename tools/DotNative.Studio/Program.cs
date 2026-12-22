using DotNative.FilePicker;
using DotNative.Tooling;
using Microsoft.Extensions.DependencyInjection;

namespace DotNative.Studio;

public static class Program
{
    public static void Main()
    {
        var builder = DotNativeApplication.CreateBuilder();
        builder.Services.AddFilePicker();
        builder.Build().Run<Workspace>();
    }
}

public sealed partial class Workspace : Component
{
    private ChartDocument document = ChartDocument.Open();
    private readonly State<string> property = new("Padding");
    private readonly State<ChartDocument.Change?> proposal = new(null);
    private readonly State<bool> time = new(false);
    private readonly State<long> version = new(0);
    private readonly State<PreviewSnapshot?> snapshot = new(null);
    private readonly State<int> selection = new(0);
    private readonly State<string> status = new("");

    private Text Label(string text, int size = 14, bool bold = false) =>
        new Text(text).FontSize(EditorSize(size)).Bold(bold).TextColor(bold ? Ink : Muted);

    private Button ActionButton(string text, Action action, bool primary = false) =>
        new Button(text, action)
            .Semantics(role: AccessibilityRole.Button, label: text)
            .FontSize(EditorSize(13))
            .Padding(10, 7)
            .BackgroundColor(primary ? Accent : Tint)
            .TextColor(primary ? Color.White : Blue)
            .CornerRadius(5);

    private VStack Panel(params Element[] children) =>
        new VStack(children).Spacing(12).Padding(16).BackgroundColor(Surface).CornerRadius(16);

    private static HStack Row(params Element[] children) =>
        new HStack(children).Spacing(8).CrossAlignment(CrossAxisAlignment.Center);

    private void Select(string name)
    {
        property.Value = name;
        Cancel();
    }

    private void Undo()
    {
        document.Undo();
        version.Value = document.Version;
        Cancel();
    }

    private void Apply(ChartDocument.Change change)
    {
        if (change != proposal.Value || change.Version != document.Version)
            return;
        document.Apply(change);
        version.Value = document.Version;
        Cancel();
    }

    private void ReviewControls(List<Element> controls)
    {
        if (proposal.Value is { } change)
        {
            controls.Add(Type("−  " + change.Before.Trim(), 12, Removed));
            controls.Add(Type("+  " + change.After.Trim(), 12, Added, true));
            if (review.Value is { } pending)
            {
                controls.Add(
                    Label(
                        pending.Approved
                            ? "Approved · waiting for MCP"
                            : "MCP request · expires in 2 min",
                        14,
                        true
                    )
                );
                if (!pending.Approved)
                    controls.Add(
                        ActionButton("Approve in memory", () => Approve(pending.Id), true)
                    );
            }
            else
            {
                controls.Add(
                    Row(
                        new Spacer(),
                        ActionButton("Cancel", Cancel),
                        ActionButton("Apply", () => Apply(change), true)
                    )
                );
                return;
            }
            controls.Add(ActionButton("Cancel", Cancel));
        }
    }

    private bool refreshing;

    private async void Refresh()
    {
        if (refreshing)
            return;
        Cancel();
        refreshing = true;
        try
        {
            var project = Environment.GetEnvironmentVariable("DOTNATIVE_STUDIO_PROJECT");
            if (
                project == null
                || !Path.IsPathFullyQualified(project)
                || PreviewInspector.ForProject(project) is not { } inspector
            )
                throw new InvalidOperationException();
            var report = await inspector.CaptureAsync();
            selection.Value = Math.Max(
                0,
                Array.FindIndex(report.Nodes, n => n.Id == report.SelectedId)
            );
            snapshot.Value = report;
            status.Value = "";
        }
        catch (Exception)
        {
            snapshot.Value = null;
            status.Value = "Preview unavailable. Check project and inspection label.";
        }
        finally
        {
            refreshing = false;
        }
    }

    private Element Live(PreviewSnapshot view)
    {
        var index = Math.Clamp(selection.Value, 0, view.Nodes.Length - 1);
        var node = view.Nodes[index];
        var box = node.Bounds;
        int start = index / 20 * 20;
        var rows = new List<Element>
        {
            Label(
                $"Nodes {start + 1}–{Math.Min(start + 20, view.Nodes.Length)} of {view.Nodes.Length}",
                14,
                true
            ),
        };
        if (start > 0)
            rows.Add(ActionButton("Previous", () => selection.Value = start - 20));
        foreach (var i in Enumerable.Range(start, Math.Min(20, view.Nodes.Length - start)))
        {
            var entry = view.Nodes[i];
            rows.Add(
                ActionButton($"{entry.Id}   {entry.Kind}", () => selection.Value = i, i == index)
            );
        }
        if (start + 20 < view.Nodes.Length)
            rows.Add(ActionButton("Next", () => selection.Value = start + 20));
        return new HStack(
            Panel(rows.ToArray()).Grow().FlexBasis(0),
            Panel(
                    Label(node.Kind, 18, true),
                    Label(node.Id == view.SelectedId ? "Picked in preview" : "Outline selection"),
                    Label(node.Owner ?? "Root"),
                    Label(
                        node.Source is { } source
                            ? $"{source.File} · {source.Member} · line {source.Line}"
                            : "No source marker"
                    ),
                    node.Parent is { } parent
                        ? ActionButton(
                            "Select parent",
                            () =>
                                selection.Value = Math.Max(
                                    0,
                                    Array.FindIndex(view.Nodes, n => n.Id == parent)
                                )
                        )
                        : new VStack(),
                    Label($"Parent  {node.Parent}    Order  {node.Order}"),
                    Label($"X  {box.X:0.#}    Y  {box.Y:0.#}"),
                    Label($"{box.Width:0.#} × {box.Height:0.#}", 18, true),
                    Label($"Padding  {node.Padding}"),
                    Label($"Spacing  {node.Spacing}"),
                    Label($"Radius  {node.CornerRadius}"),
                    document.MatchesChart(view, node)
                        ? (Element)ActionButton(
                            $"Edit chart padding · line {document.Line("Padding")}",
                            () => OpenChart(view, node),
                            true
                        )
                        : new VStack(),
                    Label(status.Value, 12)
                )
                .Grow()
                .FlexBasis(0)
        ).Spacing(12);
    }

    public override Element Build(BuildContext context)
    {
        var size = context.Get<ViewportSize>();
        if (closing.Value)
            return ClosePrompt();
        if (NeedsTheme)
            return Welcome(size.Width, size.Height);
        if (settingsOpen.Value)
            return Settings(size.Width, size.Height);
        if (creating.Value)
            return NewProject(size.Width, size.Height);
        if (AtHome)
            return ProjectHome(size.Width, size.Height);
        return Content(size.Width, size.Height);
    }

    private Element Content(float width, float height)
    {
        if (Coding)
            return CodeEditor(width, height);
        if (InProject)
            return ProjectEditor(width, height);
        var live = snapshot.Value;
        if (live == null)
            return Editor(width, height);
        return new VStack(
            Toolbar(width),
            new ScrollView(
                new VStack(
                    Row(
                        Label($"{live.Platform}   /   {live.Revision}"),
                        new Spacer(),
                        ActionButton("Refresh", Refresh)
                    ),
                    Live(live)
                )
                    .Padding(14)
                    .Spacing(10)
            )
                .Grow()
                .FlexBasis(0)
        ).BackgroundColor(Paper);
    }
}
