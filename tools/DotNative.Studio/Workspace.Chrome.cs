namespace DotNative.Studio;

public sealed partial class Workspace
{
    private static readonly Dictionary<string, ImageSource> Art = new();
    private readonly State<int> device = new(390);
    private readonly State<bool> collapsed = new(false);

    private static ImageSource Asset(string name)
    {
        if (Art.TryGetValue(name, out var source))
            return source;
        using var stream = typeof(Workspace).Assembly.GetManifestResourceStream(
            $"Studio.{name}.png"
        )!;
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return Art[name] = ImageSource.FromBytes(data.ToArray());
    }

    private Image Mark(string name, Color? color = null, int size = 16) =>
        new Image(Asset(name)).Width(size).Height(size).TintColor(color ?? Muted);

    private Text Type(string text, int size = 13, Color? color = null, bool heavy = false) =>
        new Text(text)
            .FontSize(EditorSize(size))
            .FontWeight(heavy ? FontWeight.SemiBold : FontWeight.Normal)
            .TextColor(color ?? Ink);

    private VStack Rule() => new VStack().Height(1).BackgroundColor(Edge);

    private VStack Split() => new VStack().Width(1).Height(19).BackgroundColor(Edge);

    private HStack Tool(
        string icon,
        string name,
        Action action,
        bool active = false,
        bool enabled = true
    )
    {
        var view = Row(
                Mark(
                    icon,
                    active ? Blue
                        : enabled ? Ink
                        : Dim,
                    16
                )
            )
            .Padding(7, 6)
            .CornerRadius(5)
            .BackgroundColor(active ? Tint : Color.Transparent)
            .Semantics(label: name);
        return enabled ? view.OnTap(action) : view.Opacity(.46f);
    }

    private void Redo()
    {
        document.Redo();
        version.Value = document.Version;
        Cancel();
    }

    private HStack Toolbar(float width)
    {
        var live = snapshot.Value != null;
        var items = new List<Element>
        {
            Row(Mark("logo", Color.White, 19)).Padding(5).BackgroundColor(Accent).CornerRadius(7),
            Type("DotNative", 14, Ink, true),
        };
        if (width > 620)
        {
            items.Add(Mark("right", Dim, 13));
            items.Add(Type("Tempo", 14, Ink, true));
        }
        if (!live && !running.Value)
            items.Add(
                Row(Mark("file"), Type("Projects"))
                    .Padding(6)
                    .Semantics(label: "Open project")
                    .OnTap(ShowProjects)
            );
        items.Add(new Spacer());
        if (!live && width > 800)
        {
            items.Add(Tool("phone", "Phone 390", () => device.Value = 390, device.Value == 390));
            items.Add(
                Tool("tablet", "Large phone 430", () => device.Value = 430, device.Value == 430)
            );
            items.Add(Tool("fit", "Fit canvas", () => device.Value = 0, device.Value == 0));
            items.Add(Split());
            items.Add(Type(device.Value == 0 ? "Fit" : $"{device.Value} px", 12, Muted));
            items.Add(new Spacer());
        }
        if (!live && !running.Value)
            items.Add(ActionButton("Save", SaveDocument, TempoDirty));
        items.Add(SettingsButton());
        if (!live && width > 580)
        {
            items.Add(Tool("undo", "Undo", Undo, false, document.CanUndo));
            items.Add(Tool("redo", "Redo", Redo, false, document.CanRedo));
            items.Add(Split());
            items.Add(Row(Mark("inspect"), Type("Inspect")).Padding(6).OnTap(Refresh));
        }
        items.Add(
            Row(
                    Mark(live || running.Value ? "stop" : "play", Color.White, 14),
                    Type(live || running.Value ? "Edit" : "Run", 13, Color.White, true)
                )
                .Padding(13, 7)
                .BackgroundColor(Accent)
                .CornerRadius(6)
                .Semantics(label: live || running.Value ? "Edit" : "Run")
                .OnTap(() =>
                {
                    if (live)
                        snapshot.Value = null;
                    else
                        ToggleRun();
                })
        );
        return Row(items.ToArray())
            .Height(52)
            .Padding(15, 0)
            .BackgroundColor(Surface)
            .BorderBottom(new(1, Edge));
    }

    private HStack StatusBar()
    {
        _ = version.Value;
        return Row(
                Mark("file", Muted, 13),
                Type("App.cs", 12),
                Mark("right", Dim, 11),
                Type("Weekly chart", 12),
                layer.Value > 0 ? Row(Mark("right", Dim, 11), Type(LayerTitle, 12)) : new VStack(),
                new Spacer(),
                Type(
                    saveFailed.Value ? "Theme could not be saved"
                        : status.Value != "" ? status.Value
                        : TempoDirty ? "Unsaved changes"
                        : tempoExists ? "Saved"
                        : "Tempo demo",
                    12,
                    Muted
                ),
                Split(),
                Type($"Ln {document.Line(property.Value)}", 12, Muted)
            )
            .Padding(14, 0)
            .Height(29)
            .BackgroundColor(Surface)
            .BorderTop(new(1, Edge));
    }

    private static string Glyph(int i) =>
        i == 0 ? "frame"
        : i == 4 ? "bars"
        : "text";

    private VStack Outline()
    {
        var items = new List<Element>
        {
            Row(
                    Mark("layers", Ink),
                    Type("Layers", 13, Ink, true),
                    new Spacer(),
                    ActionButton("Code", OpenCode)
                )
                .Height(46)
                .Padding(14, 0),
            Rule(),
            Row(
                    Mark("file", Muted, 15),
                    Type("App.cs", 13, Ink, true),
                    new Spacer(),
                    Type(TempoDirty ? "Edited" : "", 11, Muted)
                )
                .Padding(12, 10)
                .OnTap(OpenCode),
        };
        for (int i = 0; i < (collapsed.Value ? 1 : Layers.Length); i++)
        {
            int index = i;
            var item = Layers[i];
            bool selected = layer.Value == i && dayIndex.Value < 0;
            var color = selected ? Blue : Ink;
            Element leading =
                i == 0
                    ? Row(Mark(collapsed.Value ? "right" : "down", Muted, 13))
                        .Padding(3)
                        .OnTap(() => collapsed.Value = !collapsed.Value)
                    : new VStack().Width(29);
            items.Add(
                Row(
                        leading,
                        Mark(Glyph(i), selected ? Blue : Muted, 15),
                        Type(item.Name, 13, color, selected),
                        new Spacer(),
                        i >= 4
                            ? Mark(expanded.Value == i ? "down" : "right", Muted, 13)
                            : new VStack()
                    )
                    .Padding(6, 0)
                    .Height(31)
                    .Margin(7, 1)
                    .CornerRadius(5)
                    .BackgroundColor(selected ? Tint : Surface)
                    .Semantics(label: item.Name)
                    .OnTap(() =>
                    {
                        collapsed.Value = false;
                        var close = expanded.Value == index;
                        Pick(index);
                        if (close)
                            expanded.Value = -1;
                    })
            );
            if (i >= 4 && expanded.Value == i)
                for (int d = 0; d < Week.Length; d++)
                {
                    int day = d;
                    bool active = layer.Value == i && dayIndex.Value == day;
                    var custom = item.Fields.Any(f =>
                        document.HasOverride(ChartDocument.Scoped(f, day))
                    );
                    items.Add(
                        Row(
                                Mark(Glyph(i), active ? Blue : Dim, 13),
                                Type(Week[d], 12, active ? Blue : Ink, active),
                                new Spacer(),
                                Type(
                                    $"{document.Read(ChartDocument.Scoped(item.Fields[0], day))} pt",
                                    11,
                                    custom ? Blue : Muted
                                )
                            )
                            .Semantics(label: Week[d] + (i == 4 ? " bar" : " label"))
                            .Height(29)
                            .Padding(8, 0)
                            .Margin(34, 1, 8, 1)
                            .CornerRadius(4)
                            .BackgroundColor(active ? Tint : Surface)
                            .OnTap(() => Pick(index, day))
                    );
                }
        }
        return new VStack(items.ToArray()).BackgroundColor(Surface);
    }
}
