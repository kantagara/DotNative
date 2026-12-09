using DotNative;
using DotNative.Hosting;
using DotNative.Skia;
using SkiaSharp;

var output = args.Length == 1 ? args[0] : "artifacts/skia-preview";
Directory.CreateDirectory(output);
using var renderer = new SkiaRenderer();
var dispatcher = new Dispatcher();
var component = new Counter();
using var host = new RenderHost(component, dispatcher, renderer);
host.SetViewport(320, 240);
host.RenderNow();
var first = Capture(renderer, Path.Combine(output, "counter-before.png"));
Assert(renderer.HitTest(40, 80) != 0, "Taffy positioned button can be hit");
Assert(renderer.HitTest(300, 220) == 0, "empty area has no button");
Assert(renderer.Click(host, 40, 80), "click reaches RenderHost");
Assert(component.Count.Value == 1, "click updates shared State<T>");
dispatcher.Drain();
var second = Capture(renderer, Path.Combine(output, "counter-after.png"));
Assert(!first.SequenceEqual(second), "state update changes rendered pixels");
host.SetViewport(400, 300);
dispatcher.Drain();
Assert(renderer.HitTest(40, 80) != 0, "resize preserves hit target");
Exception? threadError = null;
var thread = new Thread(() =>
{
    try
    {
        renderer.HitTest(1, 1);
    }
    catch (Exception e)
    {
        threadError = e;
    }
});
thread.Start();
thread.Join();
Assert(threadError is InvalidOperationException, "cross-thread access is rejected");

// A normal application startup can opt into this transport. Native is unchanged.
using (var independent = new SkiaRenderer())
using (
    var session = ApplicationSession.Start(
        () => DotNativeApplication.CreateBuilder().Build().Run<Counter>(),
        new Dispatcher(),
        independent,
        320,
        240
    )
)
{
    Assert(
        independent.HitTest(40, 80) != 0,
        "application builder can use an independent Skia session"
    );
    Assert(component.Count.Value == 1, "independent session does not reset the first application");
}

using (var empty = new SkiaRenderer())
{
    empty.Dispose();
    Throws<ObjectDisposedException>(() => empty.HitTest(1, 1));
}
using (var bad = new SkiaRenderer())
{
    Throws<NotSupportedException>(() => bad.Flush(new byte[16]));
    Throws<InvalidOperationException>(() => bad.HitTest(1, 1));
}
Reject(new Switch(false, _ => { }));
Reject(new Text("unsupported").LetterSpacing(2));
Reject(new Text("unsupported").TextAlignment(TextAlignment.Justify));

// Disabled buttons must not dispatch clicks.
using (var disabled = new SkiaRenderer())
using (
    var disabledHost = new RenderHost(
        new Fixed(
            new VStack(
                new Button("Disabled", () => throw new Exception("must not click"))
                    .Width(100)
                    .Height(40)
                    .Enabled(false)
            )
        ),
        new Dispatcher(),
        disabled
    )
)
{
    disabledHost.SetViewport(200, 100);
    disabledHost.RenderNow();
    Assert(disabled.HitTest(10, 10) == 0, "disabled button blocks click");
}
SceneConsistencyTests.Run();
ExpandedRendererTests.Run();
BackgroundTypographyTests.Run();
HostIntegrationTests.Run();
ResourceBudgetTests.Run();
TextCacheTests.Run();
SkiaPerformanceBenchmark.Run();
BidiTests.Run();
Console.WriteLine(
    $"PASS Skia/Taffy whole-scene rendering, reactive click, independent app startup, resize, thread affinity, rejection and disposal. PNGs: {Path.GetFullPath(output)}"
);

static byte[] Capture(SkiaRenderer renderer, string path)
{
    using var surface = SKSurface.Create(new SKImageInfo(320, 240));
    surface.Canvas.Clear(SKColors.White);
    renderer.Draw(surface.Canvas);
    using var image = surface.Snapshot();
    using var bitmap = SKBitmap.FromImage(image);
    Assert(
        bitmap.GetPixel(40, 80).Blue > bitmap.GetPixel(40, 80).Red,
        "button background is painted blue"
    );
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    var bytes = data.ToArray();
    File.WriteAllBytes(path, bytes);
    return bytes;
}
static void Reject(Element element)
{
    using var r = new SkiaRenderer();
    var h = new RenderHost(new Fixed(element), new Dispatcher(), r);
    h.SetViewport(200, 100);
    Throws<NotSupportedException>(h.RenderNow);
    // A transport failure faults the host; teardown must not attempt another flush.
    h.Dispose();
}
static void Throws<T>(Action action)
    where T : Exception
{
    try
    {
        action();
    }
    catch (T)
    {
        return;
    }
    throw new Exception($"Expected {typeof(T).Name}");
}
static void Assert(bool value, string message)
{
    if (!value)
        throw new Exception(message);
}

sealed class Fixed(Element value) : Component
{
    public override Element Build() => value;
}

public sealed class Counter : Component
{
    public readonly State<int> Count = new(0);

    public override Element Build() =>
        new VStack(
            new Text($"Skia count: {Count.Value}").FontSize(24).Height(40),
            new Button("Increment", () => Count.Value++)
                .Width(180)
                .Height(48)
                .BackgroundColor(Color.Blue)
                .ForegroundColor(Color.White)
                .CornerRadius(8)
        )
            .Padding(20)
            .BackgroundColor(new Color(247, 245, 240));
}

sealed class Dispatcher : IUiDispatcher
{
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _queue = new();

    public bool CheckAccess() => _thread == Environment.CurrentManagedThreadId;

    public void Post(Action action) => _queue.Enqueue(action);

    public void Drain()
    {
        while (_queue.TryDequeue(out var action))
            action();
    }
}
