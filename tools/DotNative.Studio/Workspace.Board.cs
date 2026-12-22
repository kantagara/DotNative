using System.Numerics;

namespace DotNative.Studio;

public sealed partial class Workspace
{
    private readonly State<FlowViewport> camera = new(FlowViewport.Default);
    private readonly State<Vector2?> wire = new(null);
    private readonly Dictionary<string, ImageSource?> thumbnails = new();
    private FlowViewport startView;
    private readonly State<bool> simulating = new(false);
    private readonly State<bool> arrived = new(false);
    private readonly State<int> routePage = new(0);

    private ImageSource? Thumbnail(string name)
    {
        if (Path.GetFileName(project?.Project) != "FaliNamIgrac.csproj")
            return null;
        var scene = name switch
        {
            "GameEditorScreen" => "editor",
            "GameSavedPopup" => "saved",
            "Close editor" => "home",
            "Login" or "LoginScreen" => "login",
            "Landing" or "LandingScreen" => "orbit",
            "Registration" or "RegistrationScreen" => "register",
            _ => null,
        };
        if (scene == null)
            return null;
        if (thumbnails.TryGetValue(scene, out var value))
            return value;
        try
        {
            var file = Path.Combine(FniPreviewClient.Folder(), scene + ".png");
            return thumbnails[scene] = File.Exists(file)
                ? ImageSource.FromBytes(File.ReadAllBytes(file))
                : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Caption(string name) =>
        name switch
        {
            "GameEditorScreen" => "New game",
            "GameSavedPopup" => "Confirmation",
            "Close editor" => "Home",
            _ when name.EndsWith("Screen", StringComparison.Ordinal) => name[..^6],
            _ => name,
        };

    private VStack FrameCard(string name, ImageSource? image, float w, float h, bool selected)
    {
        Element picture =
            image == null
                ? new VStack(Mark("layers", Muted, 20), Type(Caption(name), 12, Ink, true))
                    .Spacing(8)
                    .MainAlignment(MainAxisAlignment.Center)
                    .CrossAlignment(CrossAxisAlignment.Center)
                    .Width(w - 4)
                    .Height(h - 4)
                    .BackgroundColor(Surface)
                : new Image(image).Width(w - 4).Height(h - 4).Fit(ImageFit.Contain);
        return new VStack(picture)
            .Width(w)
            .Height(h)
            .Padding(2)
            .Border(2, selected ? Accent : Edge)
            .CornerRadius(8)
            .BackgroundColor(Paper)
            .ClipToBounds();
    }

    private Element FlowCanvas(SourceDesign design, float width, float height)
    {
        var link = design.Links[connection.Value];
        var choice = design.Value(link.Action);
        var all = link.Options.Keys.ToArray();
        var options = all.Skip(routePage.Value * 2).Take(2).ToArray();
        var view = camera.Value;
        var center = new Vector2(width / 2, height / 2);
        var size = Math.Min((height - 94) / 2, (width - 126) * .9f);
        var h = Math.Max(96, size) * view.Scale;
        var w = h * 375 / 812;
        var gap = Math.Min(width * .245f, 165);
        Vector2 Map(float x, float y) => center + view.Screen(new Vector2(x, y));
        var source = Map(-gap, 0);
        var origin = source + new Vector2(w / 2, 0);
        var centers = options
            .Select((_, i) => Map(gap, (i - (options.Length - 1) / 2f) * (size + 40)))
            .ToArray();
        var drop = wire.Value is { } point ? FlowViewport.Drop(point, centers, w, h) : -1;
        var parts = new List<Element>();
        var background = new VStack()
            .Width(width)
            .Height(height)
            .BackgroundColor(Stage)
            .BackgroundImage(Options.HideGrid ? null : Asset(dark.Value ? "grid-dark" : "grid"));
        parts.Add(
            background
                .OnPan(p =>
                {
                    if (p.State == GestureState.Began)
                        startView = camera.Value;
                    camera.Value =
                        p.State == GestureState.Cancelled
                            ? startView
                            : startView.Pan(p.Translation);
                })
                .OnPinch(p =>
                {
                    if (p.State == GestureState.Began)
                        startView = camera.Value;
                    camera.Value =
                        p.State == GestureState.Cancelled
                            ? startView
                            : startView.Zoom(p.Scale, p.Location - center);
                })
        );
        void Segment(Vector2 a, Vector2 b, Color color, float thickness)
        {
            var d = b - a;
            var length = d.Length();
            if (length < .5f)
                return;
            parts.Add(
                new VStack()
                    .Width(length + 1)
                    .Height(thickness)
                    .BackgroundColor(color)
                    .Position(PositionMode.Absolute)
                    .Left(a.X + (d.X - length) / 2)
                    .Top(a.Y + (d.Y - thickness) / 2)
                    .Rotate(MathF.Atan2(d.Y, d.X) * 180 / MathF.PI)
            );
        }
        void Card(string name, Vector2 pos, ImageSource? image, bool selected, Action click)
        {
            parts.Add(
                Type(Caption(name), 12, selected ? Blue : Ink, true)
                    .Width(Math.Max(112, w + 12))
                    .Position(PositionMode.Absolute)
                    .Left(pos.X - w / 2)
                    .Top(pos.Y - h / 2 - 20)
            );
            parts.Add(
                FrameCard(name, image, w, h, selected)
                    .Position(PositionMode.Absolute)
                    .Left(pos.X - w / 2)
                    .Top(pos.Y - h / 2)
                    .OnTap(click)
            );
        }
        for (int i = 0; i < options.Length; i++)
        {
            var target = options[i];
            var selected = target == choice;
            var end = centers[i] - new Vector2(w / 2, 0);
            var joint = (origin.X + end.X) / 2;
            var color = selected ? Blue : Edge;
            var thickness = selected ? 2.5f : 1.5f;
            Segment(new(joint, origin.Y), new(joint, end.Y), color, thickness);
            Segment(new(joint, end.Y), end, color, thickness);
            Segment(origin, new(joint, origin.Y), Blue, 2);
            parts.Add(
                new VStack()
                    .Width(10)
                    .Height(10)
                    .CornerRadius(5)
                    .BackgroundColor(color)
                    .Position(PositionMode.Absolute)
                    .Left(end.X - 5)
                    .Top(end.Y - 5)
            );
            void Link() => UpdateSource(() => design.Connect(link, target));
            parts.Add(
                new VStack()
                    .Width(Math.Max(20, end.X - joint))
                    .Height(28)
                    .Position(PositionMode.Absolute)
                    .Left(joint)
                    .Top(end.Y - 14)
                    .OnTap(Link)
            );
            Card(
                target,
                centers[i],
                selected && live.Value ? frame.Value ?? Thumbnail(target) : Thumbnail(target),
                selected || drop == i,
                Link
            );
        }
        Card(link.From, source, Thumbnail(link.From), false, () => simulating.Value = true);
        if (wire.Value is { } cursor)
            Segment(origin, cursor, HandleColor, 3);
        parts.Add(
            new VStack()
                .Width(20)
                .Height(20)
                .BackgroundColor(Accent)
                .CornerRadius(10)
                .Border(3, Surface)
                .Position(PositionMode.Absolute)
                .Left(origin.X - 10)
                .Top(origin.Y - 10)
                .Semantics(label: "Connect destination")
                .OnPan(p =>
                {
                    var tip = origin + p.Translation;
                    var index = FlowViewport.Drop(tip, centers, w, h);
                    wire.Value = p.State is GestureState.Ended or GestureState.Cancelled
                        ? null
                        : tip;
                    if (p.State == GestureState.Ended && index >= 0)
                        UpdateSource(() => design.Connect(link, options[index]));
                })
        );
        return new VStack(parts.ToArray()).Width(width).Height(height).ClipToBounds();
    }
}
