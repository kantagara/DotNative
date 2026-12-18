namespace DotNative.Studio;

public sealed partial class Workspace
{
    private const int TimelineHeight = 96;

    private Element Timeline(SourceDesign design, SourceDesign.Motion motion, float width)
    {
        var duration = design.Duration(motion, branch.Value);
        var track = design.Track(motion);
        var time = playback?.Value ?? 0;
        var selected = Array.FindIndex(track.Keys, k => k.Time == time);
        var span = Math.Max(100, width - 56);
        void Seek(float t) => playback?.SnapTo(t);
        var markers = new List<Element>
        {
            new VStack()
                .Height(2)
                .Width(span)
                .BackgroundColor(Edge)
                .Position(PositionMode.Absolute)
                .Top(9)
                .Left(10),
        };
        for (int i = 0; i <= 20; i++)
            markers.Add(
                new VStack()
                    .Width(1)
                    .Height(i % 5 == 0 ? 16 : 7)
                    .BackgroundColor(i % 5 == 0 ? Muted : Edge)
                    .Position(PositionMode.Absolute)
                    .Left(10 + i * span / 20)
                    .Top(i % 5 == 0 ? 2 : 6)
            );
        foreach (var (key, _) in track.Keys)
            markers.Add(
                new VStack(
                    new VStack()
                        .Width(10)
                        .Height(10)
                        .Rotate(45)
                        .BackgroundColor(key == time ? HandleColor : Blue)
                )
                    .Padding(5)
                    .Position(PositionMode.Absolute)
                    .Left(span * key)
                    .Top(0)
                    .Semantics(label: $"Key {key * duration:0} ms")
                    .OnTap(() => Seek(key))
            );
        markers.Add(
            new VStack()
                .Height(20)
                .Width(2)
                .BackgroundColor(HandleColor)
                .Position(PositionMode.Absolute)
                .Left(9 + span * time)
                .Top(0)
        );
        var actions = new List<Element>
        {
            ActionButton(
                    playback?.IsAnimating == true ? "Stop" : "Play",
                    () => Play(duration),
                    true
                )
                .Width(74),
            Type($"{time * duration:0} / {duration} ms", 12, Ink, true).Width(122),
            new Slider(time, v => Seek(MathF.Round(v, 3)), 0, 1)
                .Grow()
                .FlexBasis(0)
                .Height(24)
                .Semantics(label: "Timeline"),
        };
        if (!motion.Style && width >= 600)
        {
            if (selected >= 0)
            {
                var value = track.Keys[selected].Value;
                actions.Add(Type($"{value:P0}", 12, Blue, true).Width(52));
                actions.Add(
                    new Slider(
                        value,
                        v => UpdateSource(() => design.SetKey(motion, time, MathF.Round(v, 3))),
                        0,
                        1
                    )
                        .Width(112)
                        .Height(24)
                        .Semantics(label: "Key value")
                );
                actions.Add(
                    ActionButton(
                            "Remove key",
                            () => UpdateSource(() => design.SetKey(motion, time, null))
                        )
                        .Width(114)
                );
            }
            else if (track.Keys.Length < 32)
                actions.Add(
                    ActionButton(
                            "Add key",
                            () =>
                            {
                                var at = time is <= 0 or >= 1 ? .5f : time;
                                if (!track.Keys.Any(k => k.Time == at))
                                    UpdateSource(() =>
                                        design.SetKey(
                                            motion,
                                            at,
                                            Math.Clamp(track.Sample()(at), 0, 1)
                                        )
                                    );
                                Seek(at);
                            }
                        )
                        .Width(114)
                );
        }
        return new VStack(
            new VStack(markers.ToArray()).Height(20).Width(span + 20),
            Row(actions.ToArray()).Height(48)
        )
            .Padding(18, 10)
            .Spacing(6)
            .Height(TimelineHeight)
            .BorderTop(new(1, Edge))
            .BackgroundColor(Surface);
    }
}
