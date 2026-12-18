using DotNative;
using DotNative.Skia;
using SkiaSharp;

internal static class ExpandedRendererTests
{
    internal static void Run()
    {
        var dispatcher = new Dispatcher();
        using (var renderer = new SkiaRenderer())
        using (
            var host = new RenderHost(
                new Fixed(
                    new VStack(
                        new Button("", () => { })
                            .Width(60)
                            .Height(40)
                            .BackgroundColor(new(255, 0, 0))
                    )
                        .Width(80)
                        .Height(60)
                        .BackgroundColor(new(0, 0, 255))
                        .Translate(50, 30)
                        .Opacity(.5f)
                ),
                dispatcher,
                renderer
            )
        )
        {
            host.SetViewport(200, 160);
            host.RenderNow();
            Check(
                renderer.HitTest(55, 35) != 0 && renderer.HitTest(5, 5) == 0,
                "transformed hit region"
            );
            var pixel = Pixel(renderer, 55, 35);
            Check(
                pixel.Red == 255
                    && pixel.Green is >= 126 and <= 129
                    && pixel.Blue is >= 126 and <= 129,
                "group opacity composites the subtree once, not per primitive"
            );
        }
        using (var renderer = new SkiaRenderer())
        using (
            var host = new RenderHost(
                new Fixed(
                    new VStack(
                        new TextField("private-secret", _ => { })
                        {
                            Placeholder = "Password",
                            AccessibilityLabel = "Account password",
                            Input = new() { IsPassword = true },
                        }.Height(44),
                        new Button("Disabled", () => throw new Exception("Disabled action invoked"))
                            .Enabled(false)
                            .Height(40),
                        new Button("Hidden", () => { }).Opacity(0).Height(40)
                    )
                ),
                dispatcher,
                renderer
            )
        )
        {
            host.SetViewport(200, 200);
            host.RenderNow();
            var nodes = renderer.AccessibilityNodes(host);
            var password = nodes.Single(n => n.Role == SkiaAccessibilityRole.TextField);
            Check(
                password.Password && password.Value == "" && password.Label == "Account password",
                "accessibility never exposes password values"
            );
            Check(
                nodes.All(n => n.Label != "Hidden"),
                "transparent controls are excluded from accessibility"
            );
            var disabled = nodes.Single(n => n.Label == "Disabled");
            Check(
                !disabled.Enabled && !renderer.AccessibilityActivate(host, disabled.Id),
                "accessibility respects disabled state"
            );
            Check(
                renderer.AccessibilityActivate(host, password.Id),
                "accessibility can focus a field"
            );
            Check(
                renderer.TextInput?.Id == password.Id,
                "accessibility focus reaches the shared editor"
            );
        }
        var semantics = new SemanticButton();
        using (var renderer = new SkiaRenderer())
        using (var host = new RenderHost(semantics, dispatcher, renderer))
        {
            host.SetViewport(200, 100);
            host.RenderNow();
            long before = host.AccessibilityRevision;
            semantics.Label.Value = "Hide password";
            dispatcher.Drain();
            Check(
                host.AccessibilityRevision > before,
                "metadata-only commits invalidate platform accessibility"
            );
            Check(
                renderer
                    .AccessibilityNodes(host)
                    .Single(n => n.Role == SkiaAccessibilityRole.Button)
                    .Label == "Hide password",
                "spoken labels update independently of visible glyphs"
            );
        }
        var form = new Form();
        using (var renderer = new SkiaRenderer())
        using (var host = new RenderHost(form, dispatcher, renderer))
        {
            host.SetViewport(200, 200);
            host.RenderNow();
            Check(renderer.Activate(host, 20, 20), "field can focus");
            uint id = renderer.TextInput!.Id;
            renderer.UpdateEditing(id, "Željko", 6, 0, true);
            Check(form.Value.Value == "", "IME composition does not publish committed text");
            renderer.CommitText(host, id, "Željko");
            dispatcher.Drain();
            Check(form.Value.Value == "Željko", "committed Unicode text reaches application state");
            renderer.UpdateEditing(id, "Željko", 0, 6);
            using var bitmap = new SKBitmap(200, 200);
            using var canvas = new SKCanvas(bitmap);
            renderer.Draw(canvas);
            renderer.SubmitText(host);
            Check(form.Submitted == "Željko", "submission uses application text");
            renderer.UpdateEditing(id, "Željko!", 7, 0);
            renderer.CommitText(host, id, "Željko!");
            renderer.SubmitText(host);
            Check(
                form.Submitted == "Željko!",
                "submit before the next render includes the last committed character"
            );
            form.Enabled.Value = false;
            dispatcher.Drain();
            renderer.DispatchPendingEvents(host);
            Check(renderer.TextInput is null, "disabled focused field releases editor");
            renderer.CommitText(host, id, "stale");
            Check(form.Value.Value == "Željko!", "stale text editor cannot mutate disabled field");
        }
        var scroll = new Scroller();
        using (var renderer = new SkiaRenderer())
        using (var host = new RenderHost(scroll, dispatcher, renderer))
        {
            host.SetViewport(160, 100);
            host.RenderNow();
            var clipped = renderer.AccessibilityNodes().Single(n => n.Label == "Target");
            Check(
                clipped.Bounds.Top == 80 && clipped.Bounds.Bottom == 100,
                "accessibility bounds are clipped to the scroll viewport"
            );
            var scrollId = renderer
                .AccessibilityNodes(host)
                .Single(n => n.Role == SkiaAccessibilityRole.ScrollView)
                .Id;
            Check(
                renderer.AccessibilityScroll(host, scrollId, true),
                "accessibility scroll action moves container"
            );
            dispatcher.Drain();
            Check(scroll.Controller.Offset == 80, "scroll reports through existing controller");
            Check(renderer.HitTest(30, 10) != 0, "scrolled child hit follows paint");
            scroll.Controller.JumpTo(0);
            dispatcher.Drain();
            renderer.DispatchPendingEvents(host);
            dispatcher.Drain();
            Check(renderer.HitTest(30, 10) == 0, "controller jump restores geometry");
            scroll.Small.Value = true;
            dispatcher.Drain();
            renderer.DispatchPendingEvents(host);
            dispatcher.Drain();
            Check(!renderer.ScrollBy(host, 30, 30, 999), "scroll clamps after content shrinks");
        }
        using (var source = new SKBitmap(2, 1))
        {
            source.Erase(SKColors.White);
            using var data = source.Encode(SKEncodedImageFormat.Png, 100);
            var image = new DotNative.Image(ImageSource.FromBytes(data.ToArray()))
                .Width(100)
                .Height(100)
                .Fit(ImageFit.Contain)
                .TintColor(new Color(0, 255, 0));
            using var renderer = new SkiaRenderer();
            using var host = new RenderHost(new Fixed(image), dispatcher, renderer);
            host.SetViewport(100, 100);
            host.RenderNow();
            Check(Pixel(renderer, 50, 50) == SKColors.Lime, "image alpha mask tint");
            Check(Pixel(renderer, 50, 10) == SKColors.White, "contain preserves aspect ratio");
        }
        Console.WriteLine(
            "PASS expanded renderer: transformed input, group opacity, Unicode input/IME separation, focus disposal, scrolling/controller and tinted images"
        );
    }

    private static SKColor Pixel(SkiaRenderer renderer, int x, int y)
    {
        using var bitmap = new SKBitmap(220, 220);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        renderer.Draw(canvas);
        return bitmap.GetPixel(x, y);
    }

    private static void Check(bool value, string message)
    {
        if (!value)
            throw new Exception(message);
    }

    private sealed class SemanticButton : Component
    {
        public State<string> Label { get; } = new("Show password");

        public override Element Build() =>
            new Button("*", () => { }) { AccessibilityLabel = Label.Value }
                .Width(80)
                .Height(44);
    }

    private sealed class Form : Component
    {
        public State<string> Value { get; } = new("");
        public State<bool> Enabled { get; } = new(true);
        public string? Submitted;

        public override Element Build() =>
            new VStack(
                new TextField(Value.Value, value => Value.Value = value)
                {
                    OnSubmitted = value => Submitted = value,
                }
                    .Width(180)
                    .Height(44)
                    .Enabled(Enabled.Value)
            );
    }

    private sealed class Scroller : Component
    {
        public ScrollController Controller { get; } = new();
        public State<bool> Small { get; } = new(false);

        public override Element Build() =>
            new ScrollView(
                new VStack(
                    new VStack().Height(Small.Value ? 0 : 80).Shrink(0),
                    new Button("Target", () => { }).Height(40).Shrink(0),
                    new VStack().Height(Small.Value ? 0 : 200).Shrink(0)
                )
            )
            {
                Controller = Controller,
            }
                .Width(160)
                .Height(100);
    }

    private sealed class Fixed(Element value) : Component
    {
        public override Element Build() => value;
    }
}
