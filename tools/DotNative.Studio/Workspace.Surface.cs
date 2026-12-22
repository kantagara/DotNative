namespace DotNative.Studio;

public sealed partial class Workspace
{
    private int Value(string key) => (draftChart ?? document).Read(key);

    private readonly State<(string Key, string Text)?> numeric = new(null);
    private string? dragKey;
    private long dragTime;

    internal void EditStyle(string key, int value, bool slider = false)
    {
        if (review.Value != null)
            return;
        numeric.Value = null;
        property.Value = key;
        var (min, max) = ChartDocument.Range(key);
        value = Math.Clamp(value, min, max);
        if (value == document.Read(key))
            return;
        long now = clock.GetTimestamp();
        bool merge =
            slider && dragKey == key && clock.GetElapsedTime(dragTime, now).TotalMilliseconds < 400;
        document.Apply(document.Propose(key, value), merge);
        dragTime = now;
        dragKey = slider ? key : null;
        version.Value = document.Version;
        status.Value = "";
    }

    private readonly State<bool> hideFields = new(false),
        showSource = new(false);

    private Element Section(string title, bool open, Action toggle) =>
        Row(Type(title, 12, Ink, true), new Spacer(), Mark(open ? "down" : "right", Muted, 13))
            .Height(38)
            .Semantics(label: title)
            .OnTap(toggle);

    private Element MeasureField(
        string key,
        string name,
        int value,
        int min,
        int max,
        Action<int, bool> set,
        Action? reset = null
    )
    {
        var editing = numeric.Value is { } n && n.Key == key;
        var field = new TextField(
            editing ? numeric.Value!.Value.Text : value.ToString(),
            text =>
            {
                if (int.TryParse(text, out var next) && next >= min && next <= max)
                {
                    numeric.Value = null;
                    set(next, false);
                }
                else
                    numeric.Value = (key, text);
            }
        )
        {
            OnFocusChanged = focus =>
            {
                if (!focus && numeric.Value?.Key == key)
                    numeric.Value = null;
            },
            OnSubmitted = text =>
            {
                numeric.Value = null;
                if (int.TryParse(text, out var next))
                    set(Math.Clamp(next, min, max), false);
            },
        }
            .Width(40)
            .Height(26)
            .TextColor(editing ? Removed : Ink)
            .FontSize(EditorSize(13))
            .Semantics(label: name + " in points")
            .WithKey(key);
        var number = Row(field, Type("pt", 11, Muted))
            .Spacing(2)
            .Padding(7, 1)
            .BackgroundColor(Paper)
            .CornerRadius(5);
        var slider = new Slider(
            value,
            v =>
            {
                numeric.Value = null;
                set((int)Math.Round(v), true);
            },
            min,
            max
        ).Height(23).Semantics(label: name).WithKey("slider-" + key);
        return new VStack(
            Row(
                    Type(name, 13, reset == null ? Muted : Blue),
                    new Spacer(),
                    reset == null
                        ? (Element)new VStack().Width(24)
                        : Tool("undo", "Reset " + name, reset),
                    number
                )
                .Height(31),
            slider
        )
            .Spacing(1)
            .Margin(0, 3, 0, 7);
    }

    private Element Field(string key)
    {
        var field = ChartDocument.FieldName(key);
        var name = field switch
        {
            "CornerRadius" or "BarRadius" => "Corner radius",
            "BarWidth" => "Width",
            "BarGap" => "Label gap",
            "Padding" or "Spacing" => field,
            _ => "Font size",
        };
        var (min, max) = ChartDocument.Range(key);
        return MeasureField(
            key,
            name,
            Value(key),
            min,
            max,
            (v, drag) => EditStyle(key, v, drag),
            document.HasOverride(key) ? () => EditStyle(key, document.Read(field)) : null
        );
    }

    private VStack Properties()
    {
        var selected = Layers[layer.Value];
        var key = property.Value;
        var title = selected.Fields[0].EndsWith("Size", StringComparison.Ordinal)
            ? "Typography"
            : "Layout";
        var items = new List<Element>
        {
            Row(
                    Mark(Glyph(layer.Value), Blue, 15),
                    Type(LayerTitle, 14, Ink, true),
                    new Spacer(),
                    Type(selected.Kind, 11, Muted)
                )
                .Height(46),
            Rule(),
            Section(title, !hideFields.Value, () => hideFields.Value = !hideFields.Value),
        };
        if (!hideFields.Value)
        {
            if (layer.Value >= 4)
            {
                items.Add(
                    Type(
                            dayIndex.Value < 0 ? "Shared defaults" : $"{Week[dayIndex.Value]} only",
                            12,
                            Muted
                        )
                        .Margin(0, 0, 0, 8)
                );
            }
            foreach (var field in selected.Fields)
                items.Add(Field(ChartDocument.Scoped(field, dayIndex.Value)));
        }
        items.Add(Rule());
        items.Add(
            Section(
                "Source  ·  App.cs  " + document.Line(key),
                showSource.Value,
                () => showSource.Value = !showSource.Value
            )
        );
        if (showSource.Value)
            items.Add(
                new VStack(
                    Type(document.Expression(key), 12, Blue),
                    ActionButton("Open code", OpenCode)
                )
                    .Spacing(12)
                    .Padding(10)
                    .BackgroundColor(Paper)
                    .CornerRadius(5)
            );
        if (proposal.Value != null)
            ReviewControls(items);
        return new VStack(items.ToArray()).Padding(14, 0).BackgroundColor(Surface);
    }

    private Element Artboard(float width, float height)
    {
        var mark = new HStack(
            Enumerable
                .Range(0, 3)
                .Select(i =>
                    new VStack()
                        .Height(9 + i * 6)
                        .Width(5)
                        .BackgroundColor(new Color(68, 63, 214))
                        .CornerRadius(2)
                )
                .ToArray()
        )
            .Spacing(3)
            .CrossAlignment(CrossAxisAlignment.End);
        var header = Row(
            mark,
            Type("Tempo", 22, new Color(26, 28, 45), true),
            new Spacer(),
            new Button(time.Value ? "Distance" : "Time", () => time.Value = !time.Value)
                .FontSize(13)
                .TextColor(new Color(68, 63, 214))
                .BackgroundColor(Color.White)
                .Padding(14, 7)
                .CornerRadius(16)
        );
        var content = new List<Element>
        {
            header,
            CanvasChart(),
            Type("Recent runs", 17, new Color(26, 28, 45), true).Margin(0, 5, 0, 0),
        };
        content.Add(new VStack(Tempo.App.Recent(time.Value)).Spacing(7));
        return new ScrollView(new VStack(content.ToArray()).Spacing(14).Padding(18))
            .Width(width)
            .Height(height)
            .BackgroundColor(new Color(244, 245, 251))
            .CornerRadius(12)
            .Border(1, new Color(205, 210, 222));
    }

    private VStack Canvas(float width, float height)
    {
        var available = Math.Max(280, width - 48);
        var size = Math.Min(device.Value == 0 ? available : device.Value, available);
        var h = Math.Max(280, Math.Min(height - 85, 780));
        return new VStack(
            Row(
                    Mark("phone", Muted, 14),
                    Type("Tempo", 12, Muted, true),
                    new Spacer(),
                    Type($"{size:0} × {h:0}", 12, Muted)
                )
                .Width(size),
            Artboard(size, h)
        )
            .Spacing(8)
            .Height(height)
            .CrossAlignment(CrossAxisAlignment.Center)
            .MainAlignment(MainAxisAlignment.Center)
            .BackgroundColor(Stage)
            .BackgroundImage(Options.HideGrid ? null : Asset(dark.Value ? "grid-dark" : "grid"));
    }

    private Element Editor(float width, float height)
    {
        bool wide = width >= 930;
        budget = wide ? width - 14 - 395 : 0;
        var left = Math.Min(leftWidth.Value, budget - MinRight);
        var right = Math.Min(rightWidth.Value, budget - left);
        var h = Math.Max(360, height - 81);
        if (!wide && !running.Value)
        {
            return new ScrollView(
                new VStack(
                    Toolbar(width),
                    Canvas(width, 560),
                    Outline(),
                    Properties(),
                    StatusBar()
                ).BackgroundColor(Surface)
            ).HeightPercent(100);
        }
        Element body = running.Value
            ? Canvas(width, h)
            : new HStack(
                new ScrollView(Outline()).Width(left).Height(h),
                Grip(false, h),
                Canvas(width - left - right - 14, h).Grow().FlexBasis(0),
                Grip(true, h),
                new ScrollView(Properties()).Width(right).Height(h)
            );
        return new VStack(Toolbar(width), body, StatusBar())
            .HeightPercent(100)
            .BackgroundColor(Surface);
    }
}
