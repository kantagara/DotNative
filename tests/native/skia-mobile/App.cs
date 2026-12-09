using DotNative;

namespace SkiaMobile;

public static class Program
{
    public static void Main() => DotNativeApplication.CreateBuilder().Build().Run<App>();
}

public sealed class App : Component
{
    private readonly State<int> count = new(0);
    private readonly State<string> email = new("");
    private readonly State<string> password = new("");
    private readonly State<string> notes = new("");
    private readonly State<string> submitted = new("");

    public override Element Build() => new ScrollView(new VStack(
                new Text($"Count: {count.Value}").FontSize(24),
                new Button("Increment", () => count.Value++)
                    .Height(55)
                    .BackgroundColor(Color.Blue)
                    .ForegroundColor(Color.White),
                new TextField(email.Value, value => email.Value = value)
                {
                    Placeholder = "Email",
                    Input = new() { Keyboard = TextKeyboard.Email, Action = TextInputAction.Done },
                    OnSubmitted = value => submitted.Value = value,
                }
                    .Height(55)
                    .BackgroundColor(new(235, 235, 235)),
                new TextField(password.Value, value => password.Value = value)
                {
                    Placeholder = "Password",
                    Input = new() { IsPassword = true },
                }
                    .Height(55)
                    .BackgroundColor(new(235, 235, 235)),
                new TextField(notes.Value, value => notes.Value = value)
                {
                    Placeholder = "Notes",
                    Input = new() { IsMultiline = true },
                }
                    .Height(100)
                    .BackgroundColor(new(235, 235, 235)),
                new Text("Email: " + email.Value).FontSize(18),
                new Text("Submitted: " + submitted.Value).FontSize(18),
                new Text("Notes length: " + notes.Value.Length).FontSize(18),
                new VStack().Height(500),
                new Button("Bottom button", () => count.Value += 10)
                    .Height(55)
                    .BackgroundColor(Color.Blue)
                    .ForegroundColor(Color.White)
            ).Spacing(12).Padding(20)).HeightPercent(100).BackgroundColor(Color.White);
}
