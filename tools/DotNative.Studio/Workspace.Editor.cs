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
        new("Day bars", "VStack × 7", "BarWidth", "BarRadius", "BarGap"),
        new("Day labels", "Text × 7", "DaySize"),
    ];
    private readonly State<int> layer = new(0);
    private readonly State<bool> running = new(false);
    private static readonly Color SelectionColor = new(50, 208, 245);

    private void ToggleRun()
    {
        Cancel();
        running.Value = !running.Value;
    }

    internal void Pick(int i)
    {
        if (running.Value)
            return;
        layer.Value = i;
        Select(Layers[i].Fields[0]);
    }

    private T Target<T>(T node, int index)
        where T : Node, IVisualBox
    {
        if (running.Value)
            return node;
        if (layer.Value == index)
            node = node.Border(2, SelectionColor);
        return node.OnTap(() => Pick(index));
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
            .Select(column =>
            {
                var bar = (VStack)column.Children[0];
                return (Element)
                    column
                        .WithChildren(
                            Target(
                                bar.Width(Value("BarWidth")).CornerRadius(Value("BarRadius")),
                                4
                            ),
                            Decorate((Text)column.Children[1], 5)
                        )
                        .Spacing(Value("BarGap"));
            })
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
