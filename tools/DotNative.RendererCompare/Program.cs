using System.Runtime.InteropServices;
using DotNative;
using DotNative.Skia;
using FaliNamIgrac;
using SkiaSharp;

if (!OperatingSystem.IsMacOS())
    throw new PlatformNotSupportedException("The comparison window currently requires macOS.");
int seconds = 0;
string? capture = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--seconds" && i + 1 < args.Length)
        seconds = int.Parse(args[++i]);
    else if (args[i] == "--capture" && i + 1 < args.Length)
        capture = Path.GetFullPath(args[++i]);
    else
        throw new ArgumentException("Options: --seconds N --capture directory");
}
Environment.SetEnvironmentVariable(
    "FNI_CHAT_URL",
    "https://fixture.appsync-api.example.invalid/graphql"
);
if (capture is not null)
    Directory.CreateDirectory(capture);
using var renderer = new SkiaRenderer();
using var native = new ApplicationPreview(new NativeTransport());
using var skia = new ApplicationPreview(renderer);
Exception? failure = null;
long lastRevision = -1;
(int Width, int Height) lastSize = default;
uint editorId = 0;
string? editorValue = null;
nint nativeView = 0;
int frames = 0;
Mac.Callback callback = Handle;
int result = Mac.Run(callback, seconds);
GC.KeepAlive(callback);
if (failure is not null)
    throw new InvalidOperationException("Comparison host failed.", failure);
if (result != 0)
    throw new InvalidOperationException("Comparison host failed.");
Console.WriteLine("Comparison closed cleanly.");

int Handle(in Mac.Event e)
{
    try
    {
        switch (e.Kind)
        {
            case 1:
                nativeView = e.View;
                if (Mac.InitializeNative(e.View) != 0)
                    throw new InvalidOperationException("AppKit renderer initialization failed.");
                break;
            case 2:
                native.Frame((float)e.X, (float)e.Y);
                ((NativeTransport)native.Transport).DispatchPendingEvents(native.Host);
                native.Fixture.Dispatcher.Drain();
                break;
            case 3:
                skia.Frame((float)e.X, (float)e.Y);
                renderer.DispatchPendingEvents(skia.Host);
                skia.Fixture.Dispatcher.Drain();
                SyncEditor(e.View);
                int width = (int)Math.Ceiling(e.X * e.Z),
                    height = (int)Math.Ceiling(e.Y * e.Z);
                if (width <= 0 || height <= 0 || width > 8192 || height > 8192)
                    break;
                if (lastRevision != renderer.Revision || lastSize != (width, height))
                {
                    using var bitmap = new SKBitmap(
                        new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul)
                    );
                    using var canvas = new SKCanvas(bitmap);
                    canvas.Clear(SKColors.White);
                    canvas.Scale((float)e.Z);
                    renderer.Draw(canvas);
                    Mac.Present(e.View, bitmap.GetPixels(), width, height, bitmap.RowBytes);
                    lastRevision = renderer.Revision;
                    lastSize = (width, height);
                }
                if (++frames == 90 && capture is not null)
                {
                    if (
                        Mac.Capture(nativeView, Path.Combine(capture, "native-login.png")) != 0
                        || Mac.Capture(e.View, Path.Combine(capture, "skia-login.png")) != 0
                    )
                        throw new IOException("Could not save comparison captures.");
                    Console.WriteLine("Captured native and Skia login: " + capture);
                }
                break;
            case 4:
                renderer.Activate(skia.Host, (float)e.X, (float)e.Y);
                skia.Fixture.Dispatcher.Drain();
                SyncEditor(e.View);
                if (renderer.TextInput is not null)
                    Mac.Selection(e.View, renderer.TextPositionAt((float)e.X, (float)e.Y), 0);
                break;
            case 5:
                renderer.ScrollBy(skia.Host, (float)e.X, (float)e.Y, (float)e.Z);
                break;
            case 6:
            case 7:
                if (renderer.TextInput is { } input)
                {
                    var text = Marshal.PtrToStringUTF8(e.Text) ?? "";
                    renderer.UpdateEditing(
                        input.Id,
                        text,
                        e.Start,
                        e.Length,
                        e.Kind == 7 && e.Z != 0
                    );
                    if (e.Kind == 6)
                    {
                        renderer.CommitText(skia.Host, input.Id, text);
                        editorValue = text;
                    }
                }
                break;
            case 8:
                renderer.SubmitText(skia.Host);
                break;
            case 9:
                renderer.FocusNext(skia.Host);
                SyncEditor(e.View);
                break;
        }
        return 0;
    }
    catch (Exception error)
    {
        failure = error;
        return -1;
    }
}

void SyncEditor(nint view)
{
    var input = renderer.TextInput;
    var bounds = input?.CaretBounds ?? default;
    bool reset = editorId != (input?.Id ?? 0) || editorValue != input?.Text;
    editorId = input?.Id ?? 0;
    editorValue = input?.Text;
    Mac.Editor(
        view,
        input?.Text,
        reset ? 1 : 0,
        input?.Password == true ? 1 : 0,
        input?.Multiline == true ? 1 : 0,
        bounds.Left,
        bounds.Top,
        bounds.Width,
        bounds.Height
    );
}

static class Mac
{
    private const string Library = "dotnative_compare";

    [DllImport(Library, EntryPoint = "dn_compare_selection")]
    internal static extern void Selection(nint view, int start, int length);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Event
    {
        public int Kind;
        public nint View;
        public double X,
            Y,
            Z;
        public nint Text;
        public int Start,
            Length;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Callback(in Event value);

    [DllImport(Library, EntryPoint = "dn_compare_run")]
    internal static extern int Run(Callback callback, int seconds);

    [DllImport("core", EntryPoint = "dotnative_macos_initialize")]
    internal static extern int InitializeNative(nint view);

    [DllImport(Library, EntryPoint = "dn_compare_present")]
    internal static extern void Present(nint view, nint pixels, int width, int height, int stride);

    [DllImport(Library, EntryPoint = "dn_compare_editor")]
    internal static extern void Editor(
        nint view,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? text,
        int reset,
        int password,
        int multiline,
        double x,
        double y,
        double width,
        double height
    );

    [DllImport(Library, EntryPoint = "dn_compare_capture")]
    internal static extern int Capture(nint view, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);
}
