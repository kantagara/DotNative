using DotNative;

namespace ContractApp;

public sealed class App : Component
{
    internal static readonly State<string> Status = new("Starting contract scenarios...");

    public override Element Build() =>
        new VStack(
            new Text("DotNative contract app").FontSize(22),
            new Text(Status.Value).FontSize(14).WithKey("status")
        )
            .Padding(24)
            .BackgroundColor(Color.White);
}
