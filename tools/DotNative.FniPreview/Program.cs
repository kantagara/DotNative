using DotNative.Skia;
using DotNative.WheelTimePicker;
using FaliNamIgrac;
using SkiaSharp;

// Never execute the selected project. The worker contains only the prebuilt
// FNI screen graph and offline fixture services. Stdin is normalized time.
if (
    args is not [var scene]
    || scene
        is not (
            "editor"
            or "home"
            or "saved"
            or "updated"
            or "login"
            or "orbit"
            or "route"
            or "register"
            or "fade"
        )
)
    return 2;
using var output = new BinaryWriter(Console.OpenStandardOutput());
Console.SetOut(Console.Error);
Environment.SetEnvironmentVariable("FNI_DEMO", "1");
Environment.SetEnvironmentVariable(
    "FNI_CHAT_URL",
    "https://fixture.appsync-api.example.invalid/graphql"
);
using var renderer = new SkiaRenderer();
using var app = new ApplicationPreview(renderer);
const int width = 375,
    height = 812;
var host = app.Routes.Host;
Action<float> seek;
switch (scene)
{
    case "editor":
    case "home":
    case "saved":
    case "updated":
        app.Fixture.SignIn();
        app.Frame(width, height);
        app.Settle();
        if (scene is "editor" or "home")
        {
            if (scene == "editor")
            {
                var offline = new OfflineEditor();
                var model = new GameEditorNotifier(
                    app.Ui.Dispatcher,
                    offline,
                    new FakePlaces(),
                    () => "fixture",
                    1
                );
                host.OpenFeature(
                    new GameEditorScreen(
                        app.Ui,
                        model,
                        new GameEditorLocalization(app.Ui),
                        offline,
                        host.CloseFeature,
                        _ => { }
                    )
                );
            }
            seek = _ => { };
            break;
        }
        var popup = new GameSavedPopup(app.Ui, scene == "updated", host.CloseFeature);
        host.OpenFeature(popup);
        seek = popup.SeekEntrance;
        break;
    case "register":
    case "route":
        host.ManualTransition = true;
        app.Fixture.Presentation.CurrentScreen.Value = ApplicationScreen.Landing;
        app.Frame(width, height);
        app.Fixture.Presentation.CurrentScreen.Value =
            scene == "register" ? ApplicationScreen.Registration : ApplicationScreen.Login;
        app.Frame(width, height);
        seek = host.SeekPage;
        break;
    case "fade":
        seek = app.Routes.SeekLoading;
        break;
    case "orbit":
        app.Fixture.Presentation.CurrentScreen.Value = ApplicationScreen.Landing;
        seek = app.Ui.OrbitAnimation.SnapTo;
        break;
    default:
        seek = app.Ui.LoginAnimation.SnapTo;
        break;
}
using var bitmap = new SKBitmap(width, height);
using var canvas = new SKCanvas(bitmap);
using var input = new BinaryReader(Console.OpenStandardInput());
while (true)
{
    float progress;
    try
    {
        progress = input.ReadSingle();
    }
    catch (EndOfStreamException)
    {
        break;
    }
    if (!float.IsFinite(progress) || progress is < -1 or > 2)
        return 3;
    seek(progress);
    app.Frame(width, height);
    canvas.Clear(SKColors.White);
    renderer.Draw(canvas);
    using var png = bitmap.Encode(SKEncodedImageFormat.Png, 90);
    output.Write(checked((int)png.Size));
    output.Write(png.AsSpan());
    output.Flush();
}
return 0;

sealed class OfflineEditor : IGameEditorApi, IWheelTimePicker
{
    public Task<TimeOnly?> ShowAsync(
        TimePickerOptions? options = null,
        CancellationToken cancellationToken = default
    ) => Task.FromResult<TimeOnly?>(null);

    public Task<GameEditorAppointment> LoadAsync(string id, CancellationToken token) =>
        throw new NotSupportedException();

    public Task<string> CreateAsync(GameEditorCreate request, CancellationToken token) =>
        throw new NotSupportedException();

    public Task UpdateAsync(string id, GameEditorUpdate request, CancellationToken token) =>
        throw new NotSupportedException();
}
