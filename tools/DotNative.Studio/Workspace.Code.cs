namespace DotNative.Studio;

public sealed partial class Workspace
{
    private readonly State<string?> buffer = new(null);
    private readonly State<string> codeError = new("");
    private ChartDocument? draftChart;
    private SourceDesign? draftDesign;
    private bool Coding => buffer.Value != null;

    private void OpenCode()
    {
        if (Coding || review.Value != null)
            return;
        StopLive();
        playback?.Stop();
        codeError.Value = "";
        if (sourceFile is { } file)
        {
            draftDesign = SourceFile.Parse(file.Design.Render());
            buffer.Value = file.Design.Render();
        }
        else
        {
            draftChart = new(document.Source);
            if (proposal.Value is { } change)
                draftChart.Apply(draftChart.Propose(change.Property, change.Value));
            Cancel();
            buffer.Value = draftChart.MethodText(property.Value);
        }
    }

    private void ChangeCode(string text)
    {
        buffer.Value = text;
        try
        {
            if (text.Length > 1024 * 1024)
                throw new InvalidDataException("Source exceeds 1 MiB.");
            if (sourceFile == null)
                draftChart = document.PreviewMethod(property.Value, text);
            else
            {
                if (sourceFile.Baseline.Contains("\r\n"))
                    text = text.ReplaceLineEndings("\r\n");
                else
                    text = text.ReplaceLineEndings("\n");
                draftDesign = SourceFile.Parse(text);
            }
            codeError.Value = "";
        }
        catch (Exception ex)
            when (ex
                    is InvalidDataException
                        or InvalidOperationException
                        or ArgumentException
                        or OverflowException
            )
        {
            codeError.Value =
                ex is InvalidDataException
                    ? ex.Message
                    : "Check the selected method and its numeric values.";
        }
    }

    private void CloseCode(bool apply)
    {
        if (apply && codeError.Value != "")
            return;
        if (apply && sourceFile is { } file)
        {
            file.ReplaceDesign(draftDesign!);
            SelectMotion(null);
            sourceSelection.Value = 0;
            SelectConnection(
                file.Design,
                file.Design.Layers.Count == 0 && file.Design.Links.Count > 0 ? 0 : -1
            );
            sourceRevision.Value++;
        }
        else if (apply)
        {
            document.Commit(draftChart!);
            version.Value = document.Version;
        }
        buffer.Value = null;
        draftDesign = null;
        draftChart = null;
        codeError.Value = "";
    }

    private Element CodeEditor(float width, float height)
    {
        var name = sourceFile?.Name ?? "Tempo / App.cs";
        var narrow = width < 760;
        var h = Math.Max(240, (height - 92) / (narrow ? 2 : 1));
        var right = narrow ? width : Math.Min(450, width * .43f);
        Element editor = new TextField(buffer.Value!, ChangeCode)
        {
            Input = new() { IsMultiline = true, Autocorrect = false },
        }
            .FontFamily(
                OperatingSystem.IsMacOS() ? "Menlo"
                : OperatingSystem.IsWindows() ? "Consolas"
                : "monospace"
            )
            .FontSize(EditorSize(13))
            .TextColor(Ink)
            .BackgroundColor(Paper)
            .Semantics(label: "C# source")
            .Height(h - 24)
            .WithKey("studio-source");
        if (OperatingSystem.IsLinux())
        {
            var lines = buffer.Value!.Split('\n');
            editor = new ScrollView(
                new VStack(
                    lines
                        .Select(
                            (line, i) =>
                                (Element)Row(
                                    Type((i + 1).ToString(), 11, Muted).Width(34),
                                    new TextField(
                                        line.TrimEnd('\r'),
                                        v =>
                                        {
                                            var current = buffer.Value!.Split('\n');
                                            current[i] = v;
                                            ChangeCode(string.Join("\n", current));
                                        }
                                    ).FontFamily("monospace").FontSize(EditorSize(12)).TextColor(Ink).BackgroundColor(Paper).Height(28).Grow().FlexBasis(0).WithKey($"line-{i}")
                                )
                        )
                        .ToArray()
                )
            ).Height(h - 24);
        }
        var pane = new VStack(editor)
            .Padding(12)
            .Width(narrow ? width : width - right)
            .Height(h)
            .BackgroundColor(Paper);
        var preview = sourceFile == null ? Canvas(right, h) : SourceCanvas(draftDesign!, right, h);
        return new VStack(
            Row(
                    Mark("code", Blue),
                    Type(name, 13, Ink, true).Grow().FlexBasis(0),
                    ActionButton("Cancel", () => CloseCode(false)),
                    ActionButton("Done", () => CloseCode(true)),
                    ActionButton("Save", SaveDocument, true)
                )
                .Padding(12, 6)
                .Height(52),
            narrow ? (Element)new VStack(pane, preview) : new HStack(pane, preview),
            Type(
                    codeError.Value != "" ? codeError.Value
                        : sourceFile == null
                            ? "Live · Edit numeric styles · Save writes Tempo/App.cs"
                        : "Live · Done keeps changes in memory · Save writes to disk",
                    12,
                    codeError.Value == "" ? Muted : Removed
                )
                .Margin(12, 8)
        ).Height(height).BackgroundColor(Surface);
    }
}
