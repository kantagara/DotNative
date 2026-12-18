namespace DotNative.Studio;

public sealed partial class Workspace
{
    private int Value(string key) =>
        review.Value == null && proposal.Value is { } pending && pending.Property == key
            ? pending.Value
            : document.Read(key);

    private void Propose(string key, int value)
    {
        if (review.Value != null)
            return;
        property.Value = key;
        var limits = ChartDocument.Range(key);
        value = Math.Clamp(value, limits.Min, limits.Max);
        proposal.Value = value == document.Read(key) ? null : document.Propose(key, value);
    }

    private Element Field(string key)
    {
        var (icon, name) = key switch
        {
            "CornerRadius" or "BarRadius" => ("radius", "Radius"),
            "BarWidth" => ("space", "Width"),
            "BarGap" => ("space", "Label gap"),
            "Padding" => ("pad", "Padding"),
            "Spacing" => ("space", "Spacing"),
            _ => ("text", "Font size"),
        };
        var active = property.Value == key;
        var value = Value(key);
        var input = Row(
                new Button("−", () => Propose(key, Value(key) - 1))
                    .FontSize(15)
                    .Padding(5, 2)
                    .TextColor(Muted)
                    .Width(26),
                Type(value.ToString(), 13, Ink, true),
                Type("pt", 11, Muted),
                new Button("+", () => Propose(key, Value(key) + 1))
                    .FontSize(15)
                    .Padding(5, 2)
                    .TextColor(Muted)
                    .Width(26)
            )
            .Spacing(5)
            .MainAlignment(MainAxisAlignment.Center)
            .Width(116)
            .Height(30)
            .BackgroundColor(active ? Tint : Paper)
            .CornerRadius(5);
        return Row(
            Row(Mark(icon, active ? Blue : Muted, 14), Type(name, 13, active ? Blue : Ink))
                .Height(34)
                .Grow()
                .OnTap(() => Select(key)),
            input
        );
    }

    private VStack Properties()
    {
        var selected = Layers[layer.Value];
        var key = property.Value;
        var range = ChartDocument.Range(key);
        var controls = new List<Element>
        {
            Row(Mark("control", Ink), Type("Properties", 13, Ink, true)).Height(43).Padding(14, 0),
            Rule(),
            Row(
                    Mark(Glyph(layer.Value), Blue),
                    Type(selected.Name, 14, Ink, true),
                    new Spacer(),
                    Type(selected.Kind, 12, Muted)
                )
                .Padding(14, 16),
            Rule(),
            Type(
                    selected.Fields[0].EndsWith("Size", StringComparison.Ordinal)
                        ? "Typography"
                        : "Layout",
                    12,
                    Ink,
                    true
                )
                .Margin(14, 15, 14, 10),
            new VStack(selected.Fields.Select(Field).ToArray()).Spacing(6).Padding(14, 0),
            new Slider(Value(key), v => Propose(key, (int)Math.Round(v)), range.Min, range.Max)
                .Height(24)
                .Margin(14, 9, 14, 12)
                .Semantics(label: key),
            Rule(),
            Row(
                    Mark("code", Ink),
                    Type("Source", 13, Ink, true),
                    new Spacer(),
                    Type($"App.cs  ·  {document.Line(key)}", 12, Muted)
                )
                .Padding(14, 14),
        };
        if (proposal.Value == null)
            controls.Add(
                new VStack(Type(document.Expression(key), 13, Blue))
                    .Padding(12)
                    .BackgroundColor(Paper)
                    .CornerRadius(5)
                    .Margin(14, 0)
            );
        else
        {
            var reviewItems = new List<Element>();
            ReviewControls(reviewItems);
            controls.Add(new VStack(reviewItems.ToArray()).Spacing(9).Padding(14, 0));
        }
        return new VStack(controls.ToArray()).BackgroundColor(Surface);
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
            .BackgroundImage(Asset(dark.Value ? "grid-dark" : "grid"));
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
                Outline().Width(left).Height(h),
                Grip(false, h),
                Canvas(width - left - right - 14, h).Grow().FlexBasis(0),
                Grip(true, h),
                (
                    h >= 640
                        ? (Element)Properties().Width(right).Height(h)
                        : new ScrollView(Properties().Padding(0, 0, 16, 0)).Width(right).Height(h)
                )
            );
        return new VStack(Toolbar(width), body, StatusBar())
            .HeightPercent(100)
            .BackgroundColor(Surface);
    }
}
