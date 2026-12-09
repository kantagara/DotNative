using System.Numerics;
using DotNative;
using DotNative.Hosting;
using DotNative.Plugins;
using DotNative.Skia;
using SkiaSharp;

internal static class HostIntegrationTests
{
    internal static void Run()
    {
        var dispatcher = new Dispatcher();
        using var renderer = new SkiaRenderer(new(NativePlatform.Android));
        var plugins = new PluginTransport();
        var transport = new SkiaHostTransport(renderer, plugins);
        using (
            var session = ApplicationSession.Start(
                () => DotNativeApplication.CreateBuilder().Build().Run<Counter>(),
                dispatcher,
                transport,
                320,
                240
            )
        )
        {
            Check(
                transport.Target.Platform == NativePlatform.Android,
                "host target survives composition"
            );
            var request = session.Channels.Get(new(42)).InvokeMethodAsync("echo", "hello");
            dispatcher.Drain();
            Check(
                plugins.Packet is { Length: > 16 },
                "Skia session reaches platform plugin transport"
            );
            var payload = PluginCodec.Encode("reply");
            var reply = new byte[12 + payload.Length];
            plugins.Packet!.AsSpan(0, 8).CopyTo(reply);
            payload.CopyTo(reply, 12);
            session.Channels.AcceptReply(reply);
            Check(
                request.GetAwaiter().GetResult() as string == "reply",
                "reply resolves the original session request"
            );
            session.SetWindowInsets(20, 10, 80);
            session.Resize(400, 300);
            dispatcher.Drain();
            Check(
                renderer.HitTest(40, 100) != 0,
                "plugin-enabled Skia host still lays out controls"
            );
        }
        var projection = Matrix4x4.Identity;
        projection.M11 = .5f;
        projection.M41 = 10;
        using var projected = new SkiaRenderer();
        using var host = new RenderHost(
            new Root(
                new VStack(
                    new Button("", () => { })
                        .Width(100)
                        .Height(60)
                        .BackgroundColor(new(255, 0, 0))
                        .ProjectiveTransform(projection)
                ).CrossAlignment(CrossAxisAlignment.Start)
            ),
            dispatcher,
            projected
        );
        host.SetViewport(200, 100);
        host.RenderNow();
        Check(
            projected.HitTest(40, 30) != 0
                && projected.HitTest(20, 30) == 0
                && projected.HitTest(90, 30) == 0,
            "projection and hit testing share the transformed plane"
        );
        using var bitmap = new SKBitmap(200, 100);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        projected.Draw(canvas);
        Check(
            bitmap.GetPixel(40, 30).Green == 0 && bitmap.GetPixel(20, 30).Green == 255,
            "projection painting agrees with input"
        );
        using var multiline = new SkiaRenderer();
        var editor = new Editor();
        using var editorHost = new RenderHost(editor, dispatcher, multiline);
        editorHost.SetViewport(200, 160);
        editorHost.RenderNow();
        multiline.Activate(editorHost, 10, 10);
        var input = multiline.TextInput!;
        Check(input.Multiline, "host receives multiline mode");
        multiline.CommitText(editorHost, input.Id, "ab\ncd");
        dispatcher.Drain();
        multiline.UpdateEditing(input.Id, "ab\ncd", 3, 0);
        float lineHeight = multiline.TextInput!.CaretBounds.Height;
        Check(
            multiline.TextInput!.CaretBounds.Top >= lineHeight - .1f,
            "caret moves to second line"
        );
        Check(
            multiline.TextPositionAt(0, lineHeight + 2) == 3,
            "multiline hit testing uses both coordinates"
        );
        multiline.UpdateEditing(input.Id, "ab\ncd", 0, 5, true);
        canvas.Clear(SKColors.White);
        multiline.Draw(canvas);
        Check(
            bitmap.GetPixel(1, (int)lineHeight + 2) != SKColors.White,
            "selection covers the second line"
        );
        multiline.CommitText(editorHost, input.Id, "a\r\nb\r\nc");
        dispatcher.Drain();
        multiline.UpdateEditing(input.Id, "a\r\nb\r\nc", 6, 0);
        Check(
            Math.Abs(multiline.TextInput!.CaretBounds.Top - lineHeight * 2) < .1f,
            "CRLF produces one line break"
        );
        Console.WriteLine(
            "PASS multiline editing, row hit testing, selection, CRLF and caret geometry"
        );
        Console.WriteLine(
            "PASS Skia platform/plugin composition, session replies, viewport/insets and projective painting/input"
        );
    }

    private sealed class Editor : Component
    {
        internal State<string> Value = new("");

        public override Element Build() =>
            new VStack(
                new TextField(Value.Value, v => Value.Value = v)
                {
                    Input = new() { IsMultiline = true },
                }
                    .Width(180)
                    .Height(100)
                    .FontSize(18)
            );
    }

    private sealed class PluginTransport : IPluginTransport
    {
        internal byte[]? Packet;

        public void SendPlugin(ReadOnlySpan<byte> message) => Packet = message.ToArray();
    }

    private sealed class Root(Element child) : Component
    {
        public override Element Build() => child;
    }

    private static void Check(bool value, string message)
    {
        if (!value)
            throw new Exception(message);
    }
}
