namespace DotNative.Studio;

public sealed partial class Workspace
{
    private readonly State<string[]?> animationFiles = new(null);
    private readonly State<SourceDesign.Motion?> activeMotion = new(null);
    private readonly State<int> branch = new(0);
    private readonly AnimationController? playback;
    private readonly State<MotionCurve?> dragging = new(null);
    private MotionCurve? startCurve;
    private static readonly Color HandleColor = new(238, 142, 83);

    private readonly IUiDispatcher? ui;
    private FniPreviewClient? client;
    private readonly State<bool> live = new(false);
    private readonly State<ImageSource?> frame = new(null);
    private readonly State<bool> failed = new(false);

    private void StopLive()
    {
        client?.Dispose();
        client = null;
        live.Value = false;
        frame.Value = null;
        failed.Value = false;
    }

    private void StartLive(string scene)
    {
        StopLive();
        live.Value = true;
        client = new(
            scene,
            ui!,
            (sender, image) =>
            {
                if (sender != client)
                    return;
                failed.Value = image == null;
                frame.Value = image;
            }
        );
    }

    private void SelectMotion(SourceDesign.Motion? motion)
    {
        StopLive();
        playback?.SnapTo(0);
        branch.Value = 0;
        activeMotion.Value = motion;
        dragging.Value = null;
        startCurve = null;
    }

    private async void Play(int milliseconds)
    {
        if (playback == null)
            return;
        if (playback.IsAnimating)
        {
            playback.Stop();
            return;
        }
        playback.SnapTo(0);
        try
        {
            await playback.AnimateToAsync(1, TimeSpan.FromMilliseconds(milliseconds));
        }
        catch (OperationCanceledException) { }
    }

    private VStack MotionProperties(SourceDesign design, SourceDesign.Motion motion)
    {
        var curve = dragging.Value ?? design.Curve(motion);
        var items = new List<Element>
        {
            Row(
                    Mark("play", Blue),
                    Type("Animation", 14, Ink, true),
                    new Spacer(),
                    Type($"Ln {motion.Curve.Line}", 12, Muted)
                )
                .Height(32),
            Rule(),
        };
        for (int i = 0; i < motion.Durations.Length; i++)
        {
            var index = i;
            var duration = design.Duration(motion, i);
            void Set(int ms)
            {
                branch.Value = index;
                UpdateSource(() => design.SetDuration(motion, index, Math.Clamp(ms, 1, 60000)));
            }
            items.Add(
                Type(motion.Durations[i].Name, 12, branch.Value == i ? Blue : Muted, true)
                    .OnTap(() => branch.Value = index)
            );
            items.Add(
                Row(
                    ActionButton("−", () => Set(duration - 10)).Width(44),
                    new Spacer(),
                    Type($"{duration} ms", 14, Ink, true),
                    new Spacer(),
                    ActionButton("+", () => Set(duration + 10)).Width(44)
                )
            );
            items.Add(
                new Slider(
                    duration,
                    v => Set((int)Math.Round(v / 10) * 10),
                    1,
                    Math.Max(
                        duration,
                        Math.Min(60000, Math.Max(3000, int.Parse(motion.Durations[i].Start) * 2))
                    )
                )
                    .Height(24)
                    .Semantics(label: motion.Durations[i].Name)
            );
        }
        items.Add(Rule());
        items.Add(Type("Easing", 13, Ink, true));
        void SetCurve(MotionCurve next) => UpdateSource(() => design.SetCurve(motion, next));
        Element Preset(string label, MotionCurve value) =>
            ActionButton(label, () => SetCurve(value), curve == value).Grow().FlexBasis(0);
        items.Add(
            Row(
                Preset("Linear", MotionCurve.Linear),
                Preset("Ease in", motion.Style ? MotionCurve.CubicIn : MotionCurve.In)
            )
        );
        items.Add(
            Row(
                Preset("Ease out", motion.Style ? MotionCurve.CubicOut : MotionCurve.Out),
                Preset("Ease in-out", MotionCurve.Both)
            )
        );
        if (!motion.Style)
        {
            items.Add(Rule());
            items.Add(Type("Cubic Bézier", 13, Ink, true));
            void Axis(string label, float value, Func<float, MotionCurve> change, bool vertical)
            {
                items.Add(
                    Row(
                        Type(label, 12, Muted, true).Width(22),
                        new Slider(
                            value,
                            v => SetCurve(change(MathF.Round(v, 2))),
                            vertical ? -1 : 0,
                            vertical ? 2 : 1
                        )
                            .Height(25)
                            .Grow()
                            .FlexBasis(0)
                            .Semantics(label: label),
                        Type($"{value:0.00}", 12, Blue, true).Width(42)
                    )
                );
            }
            Axis("X1", curve.X1, v => curve with { X1 = v }, false);
            Axis("Y1", curve.Y1, v => curve with { Y1 = v }, true);
            Axis("X2", curve.X2, v => curve with { X2 = v }, false);
            Axis("Y2", curve.Y2, v => curve with { Y2 = v }, true);
        }
        else
            items.Add(
                Type(
                    "Applies when a visual property changes. Use AnimationController for custom curves.",
                    12,
                    Muted
                )
            );
        return new VStack(items.ToArray()).Padding(14).Spacing(10);
    }

    private VStack MotionCanvas(
        SourceDesign design,
        SourceDesign.Motion motion,
        float width,
        float height
    )
    {
        var curve = dragging.Value ?? design.Curve(motion);
        var duration = design.Duration(motion, branch.Value);
        var progress = playback?.Value ?? 0;
        var trackModel = design.Track(motion) with { Curve = curve };
        var eased = trackModel.Sample()(progress);
        var w = Math.Clamp(width - 80, 180, 510);
        var h = Math.Clamp(height - 148, 125, 320);
        var graph = CurveGraph(design, motion, curve, w, h, progress, eased);
        var track = w * .33f;
        var ball = new VStack()
            .Width(20)
            .Height(20)
            .CornerRadius(10)
            .BackgroundColor(Blue)
            .Position(PositionMode.Absolute)
            .Left(w / 2 + track * (eased - .5f) - 10)
            .Top(3);
        var line = new VStack(
            new VStack().Width(w).Height(2).BackgroundColor(Edge).Margin(0, 12),
            ball
        )
            .Width(w)
            .Height(26);
        var scene = FniPreviewClient.Scene(project?.Project, sourceFile?.Name, motion.Name);
        var header = Row(
            Type(motion.Name, 14, Ink, true),
            new Spacer(),
            Type($"{duration} ms", 12, Muted)
        );
        if (scene != null && ui != null)
            header = Row(
                Type(motion.Name, 14, Ink, true).Grow().FlexBasis(0),
                Type($"{duration} ms", 12, Muted),
                ActionButton(
                    live.Value ? "Curve" : "Live",
                    () =>
                    {
                        if (live.Value)
                            StopLive();
                        else
                            StartLive(scene);
                    },
                    live.Value
                )
            );
        Element display = graph;
        Element status = line;
        if (live.Value)
        {
            client?.Seek(eased);
            var size = Math.Min(Math.Max(120, height - 134), w * 812 / 375);
            display = frame.Value is { } image
                ? new Image(image).Fit(ImageFit.Contain).Width(size * 375 / 812).Height(size)
                : Type(failed.Value ? "FNI preview unavailable" : "Opening FNI…", 14, Muted)
                    .Height(size);
            status = Type(frame.Value != null ? "FNI offline preview" : "FNI", 12, Muted);
        }
        return new VStack(
            header.Width(w),
            display,
            status,
            Type($"Time {progress:P0}    ·    Value {eased:P0}", 12, Muted)
        )
            .Height(height)
            .Spacing(15)
            .CrossAlignment(CrossAxisAlignment.Center)
            .MainAlignment(MainAxisAlignment.Center)
            .BackgroundColor(Stage);
    }

    private VStack CurveGraph(
        SourceDesign design,
        SourceDesign.Motion motion,
        MotionCurve curve,
        float w,
        float h,
        float progress,
        float eased
    )
    {
        const float pad = 18;
        var parts = new List<Element>();
        var bounds = startCurve ?? curve;
        var top = Math.Max(1.15f, Math.Max(bounds.Y1, bounds.Y2));
        var bottom = Math.Min(-.15f, Math.Min(bounds.Y1, bounds.Y2));
        var scale = h / (top - bottom);
        float X(float x) => pad + w * x;
        float Y(float y) => pad + scale * (top - y);
        VStack Dot(float x, float y, float diameter, Color color) =>
            new VStack()
                .Width(diameter)
                .Height(diameter)
                .CornerRadius(diameter / 2)
                .BackgroundColor(color)
                .Position(PositionMode.Absolute)
                .Left(X(x) - diameter / 2)
                .Top(Y(y) - diameter / 2);
        void Line(float x, float y, float endX, float endY, Color color, float stroke = 1)
        {
            var dx = X(endX) - X(x);
            var dy = Y(endY) - Y(y);
            var length = MathF.Sqrt(dx * dx + dy * dy);
            parts.Add(
                new VStack()
                    .Width(length + 1)
                    .Height(stroke)
                    .BackgroundColor(color)
                    .Position(PositionMode.Absolute)
                    .Left(X(x) + (dx - length) / 2)
                    .Top(Y(y) + (dy - stroke) / 2)
                    .Rotate(MathF.Atan2(dy, dx) * 180 / MathF.PI)
            );
        }
        for (int i = 0; i <= 4; i++)
        {
            var p = i * .25f;
            Line(p, 0, p, 1, Edge);
            Line(0, p, 1, p, Edge);
        }
        var track = design.Track(motion) with { Curve = curve };
        var sample = track.Sample();
        if (track.Keys.Length == 0)
        {
            Line(0, 0, curve.X1, curve.Y1, Muted);
            Line(1, 1, curve.X2, curve.Y2, Muted);
        }
        static float Axis(float t, float a, float b) =>
            3 * (1 - t) * (1 - t) * t * a + 3 * (1 - t) * t * t * b + t * t * t;
        float lastX = 0,
            lastY = 0;
        for (int i = 1; i <= 64; i++)
        {
            var t = i / 64f;
            float x = Axis(t, curve.X1, curve.X2),
                y = Axis(t, curve.Y1, curve.Y2);
            if (track.Keys.Length != 0)
            {
                x = t;
                y = sample(t);
            }
            Line(lastX, lastY, x, y, Blue, 3);
            lastX = x;
            lastY = y;
        }
        Line(progress, 0, progress, eased, SelectionColor);
        parts.Add(Dot(progress, eased, 10, SelectionColor));
        foreach (var (time, value) in track.Keys)
            parts.Add(Dot(time, value, 12, HandleColor).OnTap(() => playback?.SnapTo(time)));
        if (!motion.Style && track.Keys.Length == 0)
        {
            void Handle(bool first)
            {
                var handle = Dot(
                        first ? curve.X1 : curve.X2,
                        first ? curve.Y1 : curve.Y2,
                        19,
                        HandleColor
                    )
                    .Border(2, Surface)
                    .Semantics(label: first ? "Start handle" : "End handle");
                parts.Add(
                    handle.OnPan(pan =>
                    {
                        if (pan.State == GestureState.Began)
                            startCurve = curve;
                        if (startCurve is not { } start)
                            return;
                        var x = Math.Clamp(
                            (first ? start.X1 : start.X2) + pan.Translation.X / w,
                            0,
                            1
                        );
                        var y = Math.Clamp(
                            (first ? start.Y1 : start.Y2) - pan.Translation.Y / scale,
                            -1,
                            2
                        );
                        x = MathF.Round(x, 3);
                        y = MathF.Round(y, 3);
                        var next = first
                            ? start with
                            {
                                X1 = x,
                                Y1 = y,
                            }
                            : start with
                            {
                                X2 = x,
                                Y2 = y,
                            };
                        if (pan.State is GestureState.Ended or GestureState.Cancelled)
                        {
                            startCurve = null;
                            dragging.Value = null;
                            if (pan.State == GestureState.Ended)
                                UpdateSource(() => design.SetCurve(motion, next));
                        }
                        else
                            dragging.Value = next;
                    })
                );
            }
            Handle(true);
            Handle(false);
        }
        return new VStack(parts.ToArray())
            .Width(w + 2 * pad)
            .Height(h + 2 * pad)
            .CornerRadius(8)
            .BackgroundColor(Surface);
    }
}
