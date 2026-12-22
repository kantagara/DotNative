namespace DotNative.Studio;

public sealed partial class Workspace
{
    private sealed record Layer(string Name, string Kind, params string[] Fields);

    private static readonly Layer[] Layers =
    [
        new("Weekly chart", "VStack", "Padding", "Spacing", "CornerRadius"),
        new("Heading", "Text", "HeadingSize"),
        new("Total", "Text", "TotalSize"),
        new("Run count", "Text", "CountSize"),
        new("Day bars", "VStack", "BarWidth", "BarRadius", "BarGap"),
        new("Day labels", "Text", "DaySize"),
    ];
    private readonly State<int> layer = new(0);
    private readonly State<bool> running = new(false);
    private static readonly Color SelectionColor = new(50, 208, 245);

    private void ToggleRun()
    {
        Cancel();
        running.Value = !running.Value;
    }

    private static readonly string[] Week =
    [
        "Monday",
        "Tuesday",
        "Wednesday",
        "Thursday",
        "Friday",
        "Saturday",
        "Sunday",
    ];
    private readonly State<int> dayIndex = new(-1),
        expanded = new(-1);
    private string LayerTitle =>
        dayIndex.Value < 0
            ? Layers[layer.Value].Name
            : Week[dayIndex.Value] + (layer.Value == 4 ? " bar" : " label");

    internal void Pick(int i, int day = -1)
    {
        if (running.Value)
            return;
        layer.Value = i;
        dayIndex.Value = day;
        if (i >= 4)
            expanded.Value = i;
        Select(ChartDocument.Scoped(Layers[i].Fields[0], day));
    }

    private T Target<T>(T node, int index, int day = -1)
        where T : Node, IVisualBox
    {
        if (running.Value || Coding)
            return node;
        if (layer.Value == index && (dayIndex.Value < 0 || day == dayIndex.Value))
            node = node.Border(2, SelectionColor);
        return node.OnTap(() => Pick(index, day));
    }

    private VStack CanvasChart()
    {
        var source = Tempo.App.Chart(time.Value, 104);
        var summary = (HStack)source.Children[1];
        var days = (HStack)source.Children[2];
        Text Decorate(Text text, int index) =>
            Target(text.FontSize(Value(Layers[index].Fields[0])), index);
        var columns = days
            .Children.Cast<VStack>()
            .Select(
                (column, day) =>
                {
                    var bar = (VStack)column.Children[0];
                    return (Element)
                        column
                            .WithChildren(
                                Target(
                                    bar.Width(Value(ChartDocument.Scoped("BarWidth", day)))
                                        .CornerRadius(
                                            Value(ChartDocument.Scoped("BarRadius", day))
                                        ),
                                    4,
                                    day
                                ),
                                Target(
                                    ((Text)column.Children[1]).FontSize(
                                        Value(ChartDocument.Scoped("DaySize", day))
                                    ),
                                    5,
                                    day
                                )
                            )
                            .Spacing(Value(ChartDocument.Scoped("BarGap", day)));
                }
            )
            .ToArray();
        var chart = source
            .WithChildren(
                Decorate((Text)source.Children[0], 1),
                summary.WithChildren(
                    Decorate((Text)summary.Children[0], 2),
                    summary.Children[1],
                    Decorate((Text)summary.Children[2], 3)
                ),
                days.WithChildren(columns)
            )
            .Padding(Value("Padding"))
            .Spacing(Value("Spacing"))
            .CornerRadius(Value("CornerRadius"));
        return Target(chart, 0);
    }
}
