using DotNative;
using DotNative.Skia;
using FaliNamIgrac;
using SkiaSharp;

Environment.SetEnvironmentVariable(
    "FNI_CHAT_URL",
    "https://fixture.appsync-api.example.invalid/graphql"
);
var output = args.FirstOrDefault() ?? "artifacts/fni-renderer";
Directory.CreateDirectory(output);
using var fixture = new Fixture();
using var ui = fixture.Ui(NativePlatform.IOS, FniTheme.Light);
fixture.Presentation.Dimensions.Value = (375, 812);
ui.LoginAnimation.SnapTo(1);
var login = new LoginScreen(ui, fixture.Login, fixture.Session);
using var renderer = new SkiaRenderer();
using var host = new RenderHost(new Root(login), fixture.Dispatcher, renderer);
host.SetViewport(375, 812);
host.RenderNow();
fixture.Dispatcher.Drain();
renderer.DispatchPendingEvents(host);
Capture("login.png");
Check(renderer.Activate(host, 40, 330), "email field must be interactive");
var input =
    renderer.TextInput ?? throw new Exception("Email field not focused at expected geometry.");
renderer.CommitText(host, input.Id, "marko@example.com");
fixture.Dispatcher.Drain();
Check(fixture.Login.Email == "marko@example.com", "real LoginFormNotifier receives input");
Capture("login-email.png");
renderer.FocusNext(host);
var password = renderer.TextInput ?? throw new Exception("Tab did not focus password.");
Check(password.Password, "original password options reach renderer");
renderer.CommitText(host, password.Id, "preview-only");
fixture.Dispatcher.Drain();
Check(fixture.Login.Password == "preview-only", "password reaches original notifier");
Check(renderer.Activate(host, 335, 420), "reveal-password button overlays the input");
fixture.Dispatcher.Drain();
Check(fixture.Login.ShowPassword, "button wins hit-test over underlying text field");
ui.LoginAnimation.SnapTo(.2f);
fixture.Dispatcher.Drain();
Capture("login-animation.png");
ui.LoginAnimation.SnapTo(1);
fixture.Dispatcher.Drain();
var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
fixture.Auth.SignIn = () => pending.Task;
Check(renderer.Click(host, 180, 550), "submit reaches original login handler");
fixture.Dispatcher.Drain();
Check(fixture.Session.Busy, "in-flight sign in uses original busy state");
Capture("login-busy.png");
pending.SetResult();
var deadline = DateTime.UtcNow.AddSeconds(5);
while (fixture.Session.Busy && DateTime.UtcNow < deadline)
{
    fixture.Dispatcher.Drain();
    Thread.Sleep(1);
}
fixture.Dispatcher.Drain();
Check(!fixture.Session.Busy, "fixture sign-in completes before teardown");

host.SetViewport(375, 600);
fixture.Dispatcher.Drain();
Check(renderer.ScrollBy(host, 180, 500, 300), "login scroll content moves");
fixture.Dispatcher.Drain();
Capture("login-scrolled.png");
Console.WriteLine(
    "PASS real FaliNamIgrac LoginScreen: original fonts/images/styles, text input dispatch and scrolling. "
        + Path.GetFullPath(output)
);

NavigationTests.Run(output);

void Capture(string file)
{
    using var bitmap = new SKBitmap(750, 1624);
    using var canvas = new SKCanvas(bitmap);
    canvas.Clear(SKColors.White);
    canvas.Scale(2);
    renderer.Draw(canvas);
    using var image = SKImage.FromBitmap(bitmap);
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    using var stream = File.Create(Path.Combine(output, file));
    data.SaveTo(stream);
}
static void Check(bool condition, string message)
{
    if (!condition)
        throw new Exception(message);
}

sealed class Root(Component child) : Component
{
    public override Element Build() => new Theme(FniTheme.Light, child);
}
