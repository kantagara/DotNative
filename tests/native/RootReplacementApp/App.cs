using DotNative;

namespace RootReplacementApp;

public static class Program
{
    public static void Main() => DotNativeApplication.CreateBuilder().Build().Run<App>();
}

// Build returns a different root for each screen, so every switch removes the
// old native root and mounts a new one. The editor mixes the control kinds the
// WinUI renderer pools with ones it always recreates.
public sealed class App : Component
{
    private readonly State<bool> _prompt = new(false);
    private readonly State<int> _duration = new(300);
    private readonly State<int> _returns = new(0);
    private readonly State<bool> _swapped = new(false);

    // Rows recycle their native controls while scrolling. Every other row is a
    // named group, so a recycled row can change its automation parent.
    private readonly ListView<int> _rows = new(
        Enumerable.Range(0, 1_000).ToArray(),
        id =>
        {
            var row = new VStack(
                new Button($"Row {id}", () => { }).Height(32),
                new Text($"Detail {id}").Height(20)
            ).Spacing(0);
            return id % 2 == 0 ? row.Semantics(label: $"Group {id}") : row;
        },
        id => id.ToString()
    )
    {
        Height = 260,
        Overscan = 2,
    };

    public override Element Build() => _prompt.Value ? Prompt() : Editor();

    private Element Editor() =>
        new VStack(
            new Text($"{_duration.Value} ms").FontSize(20),
            new Text($"Returned {_returns.Value}").FontSize(20),
            new Button("Longer", () => _duration.Value += 10).Height(40),
            new Button("Replace screen", () => _prompt.Value = true).Height(40),
            new ScrollView(
                new VStack(
                    Pair(),
                    new TextField("Name", _ => { }).Height(40),
                    new Switch(false, _ => { }).Height(40),
                    new Text("End of editor")
                )
            ).Height(160),
            _rows,
            new Text("After the list")
        )
            .Padding(24)
            .BackgroundColor(Color.White);

    // Both buttons keep their native controls and only change places.
    private Element Pair()
    {
        var swap = new Button("Swap", () => _swapped.Value = !_swapped.Value)
            .Width(120)
            .Height(40)
            .WithKey("swap");
        var neighbor = new Button("Neighbor", () => { }).Width(120).Height(40).WithKey("neighbor");
        return _swapped.Value ? new HStack(neighbor, swap) : new HStack(swap, neighbor);
    }

    private Element Prompt() => new VStack(
            new Text("Leave the editor?").FontSize(20),
            new Button(
                "Return",
                () =>
                {
                    _returns.Value++;
                    _prompt.Value = false;
                }
            ).Height(40)
        ).Padding(24).BackgroundColor(Color.White);
}
