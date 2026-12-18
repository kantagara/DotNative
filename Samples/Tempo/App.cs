using System;
using System.Linq;
using DotNative;

namespace Tempo;

public sealed class App : Component
{
    private static readonly Color Ink = new(26, 28, 45);
    private static readonly Color Muted = new(93, 99, 121);
    private static readonly Color Blue = new(68, 63, 214);
    private static readonly Color Lime = new(204, 255, 115);
    private static readonly string[] Days = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    private record Run(int Day, string Route, int Km, int Minutes);

    private static readonly Run[] Runs =
    [
        new(6, "Riverside", 8, 42),
        new(5, "Summit trail", 12, 74),
        new(3, "Park loop", 6, 31),
        new(2, "Old town", 3, 18),
        new(0, "Lake circuit", 5, 26),
    ];
    private readonly State<bool> _time = new(false);

    public static void Main() => DotNativeApplication.CreateBuilder().Build().Run<App>();

    private static Text Label(string text, int size, Color color, bool bold = false) =>
        new Text(text).FontSize(size).TextColor(color).Bold(bold);

    private static HStack Row(params Element[] items) =>
        new HStack(items).CrossAlignment(CrossAxisAlignment.Center).Spacing(12);

    private static VStack Bar(string day, int amount, int peak, float height) =>
        new VStack(
            new VStack()
                .Height(Math.Max(5, height * amount / peak))
                .Width(23)
                .BackgroundColor(amount == peak ? Lime : new Color(168, 174, 255))
                .CornerRadius(7),
            Label(day, 12, Color.White)
        )
            .CrossAlignment(CrossAxisAlignment.Center)
            .MainAlignment(MainAxisAlignment.End)
            .Spacing(9);

    internal static VStack Chart(bool time, float height)
    {
        int[] values = Enumerable
            .Range(0, 7)
            .Select(day => Runs.Where(r => r.Day == day).Sum(r => time ? r.Minutes : r.Km))
            .ToArray();
        int peak = values.Max();
        var bars = Days.Select((day, i) => Bar(day, values[i], peak, height)).ToArray();
        return new VStack(
            Label(time ? "Time on feet" : "Weekly distance", 15, Color.White),
            Row(
                Label($"{values.Sum()} {(time ? "min" : "km")}", 40, Color.White, true),
                new Spacer(),
                Label($"{Runs.Length} runs", 15, Lime, true)
            ),
            new HStack(bars).MainAlignment(MainAxisAlignment.SpaceBetween).Margin(0, 12, 0, 0)
        )
#if DOTNATIVE_STUDIO || DOTNATIVE_REMOTE_PREVIEW
            .TrackSource()
#endif
            .Spacing(6)
            .Padding(22)
            .BackgroundColor(Blue)
            .CornerRadius(22);
    }

#if DOTNATIVE_STUDIO
    internal static Element[] Recent(bool time) =>
        Runs.Select(r => (Element)Activity(r, time)).ToArray();
#endif

    private static HStack Activity(Run run, bool time)
    {
        var hill = run.Day == 5;
        var tile = new VStack(Label(Days[run.Day], 13, hill ? new Color(25, 93, 67) : Blue, true))
            .Width(48)
            .Height(44)
            .CornerRadius(12)
            .CrossAlignment(CrossAxisAlignment.Center)
            .MainAlignment(MainAxisAlignment.Center)
            .BackgroundColor(hill ? new Color(216, 247, 218) : new Color(234, 234, 255));
        var distance = $"{run.Km} km";
        var duration = $"{run.Minutes} min";
        return Row(
                tile,
                new VStack(
                    Label(run.Route, 16, Ink, true),
                    Label(time ? distance : duration, 13, Muted)
                )
                    .Spacing(3)
                    .Grow(),
                Label(time ? duration : distance, 17, Ink, true)
            )
            .Padding(14, 10)
            .BackgroundColor(Color.White)
            .CornerRadius(16);
    }

    public override Element Build(BuildContext context)
    {
        var size = context.Get<ViewportSize>();
        bool wide = size.Width >= 720;
        bool time = _time.Value;
        var header = Row(
            new HStack(
                Enumerable
                    .Range(0, 3)
                    .Select(i =>
                        new VStack()
                            .Width(6)
                            .Height(12 + i * 8)
                            .CornerRadius(3)
                            .BackgroundColor(Blue)
                    )
                    .ToArray()
            )
                .Spacing(3)
                .CrossAlignment(CrossAxisAlignment.End),
            Label("Tempo", 28, Ink, true),
            new Spacer(),
            new Button(time ? "Distance" : "Time", () => _time.Value = !time)
                .FontSize(15)
                .Padding(18, 10)
                .TextColor(Blue)
                .BackgroundColor(Color.White)
                .CornerRadius(20)
        );
        var chart = Chart(
            time,
            wide ? 226
                : size.Height > 720 ? 125
                : 85
        );
        var list = new VStack(
            new Element[] { Label("Recent runs", 21, Ink, true).Margin(0, 0, 0, 4) }
                .Concat(Runs.Select(run => Activity(run, time)))
                .ToArray()
        ).Spacing(8);
        Element body = wide
            ? new HStack(chart.Grow().FlexBasis(0), list.Grow().FlexBasis(0)).Spacing(24)
            : new VStack(chart, list).Spacing(22);
        return new ScrollView(new VStack(header, body).Spacing(20).Padding(wide ? 32 : 18))
            .HeightPercent(100)
            .BackgroundColor(new Color(244, 245, 251));
    }
}
