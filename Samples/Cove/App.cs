using DotNative;

namespace Cove;

// A local conversation for recording the UI. The benchmark has its own client and data.
public sealed class App : Component, IDisposable
{
    public static void Main() => DotNativeApplication.CreateBuilder().Build().Run<App>();

    private static readonly Color Paper = new(23, 25, 33),
        Bar = new(31, 34, 44),
        Chip = new(44, 48, 61),
        Ink = new(230, 232, 240),
        Soft = new(158, 165, 185),
        Mint = new(119, 231, 191);
    private static readonly string[] Names = ["Mina", "nico", "Jo", "Finn", "Sam"];
    private static readonly Color[] Tints =
    [
        new(255, 168, 133),
        new(148, 197, 255),
        new(220, 177, 255),
        Mint,
        new(255, 207, 114),
    ];

    private static ImageSource Art(string name)
    {
        using var stream = typeof(App).Assembly.GetManifestResourceStream($"Cove.Art.{name}.png")!;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return ImageSource.FromBytes(bytes.ToArray());
    }

    private readonly ImageSource[] avatars = Enumerable
        .Range(0, 5)
        .Select(i => Art($"friend{i}"))
        .ToArray();
    private readonly ImageSource[] pictures = [Art("night"), Art("dusk")];

    private sealed record Post(
        int Person,
        string Copy,
        int Picture = -1,
        string? Emoji = null,
        int Count = 0
    );

    private sealed record Entry(int Id, Post Post)
    {
        public readonly State<bool> Liked = new(false);
    }

    private static readonly Post[] History =
    [
        new(3, "anyone still up for the jam?"),
        new(2, "yep. I finally got the boat moving"),
        new(4, "against the current this time?"),
        new(2, "…mostly", Emoji: "😂", Count: 4),
        new(0, "rough pass on the harbour scene", 0, "🌊", 7),
        new(1, "the tiny windows!!"),
        new(3, "what if the beam follows the boat?"),
        new(0, "oh I love that. might try it after dinner"),
        new(2, "I can send you the path if it helps"),
        new(0, "yes please!"),
        new(1, "can we see the sunset palette again?"),
        new(0, "found it. this one?", 1, "🔥", 12),
        new(3, "that little cabin is where I want to live"),
        new(2, "same. no wifi though", Emoji: "😂", Count: 3),
    ];
    private static readonly Post[] Arrivals =
    [
        new(1, "yesss keep that sky"),
        new(4, "wait, are those birds new?"),
        new(0, "three pixels and a dream", Emoji: "❤️", Count: 5),
        new(3, "blue hour for the title screen maybe?"),
        new(0, "side by side would be easier. here's the other one", 0),
        new(2, "ok I changed my mind. this one"),
        new(1, "can we just let the clock pick?"),
        new(4, "sunset at six, blue hour at seven"),
    ];

    private readonly List<Entry> rows = Enumerable
        .Range(0, 10_000)
        .Select(i => new Entry(
            i,
            History[(i + History.Length - 10000 % History.Length) % History.Length]
        ))
        .ToList();
    private readonly ListView<Entry> list;
    private readonly State<string> draft = new("");
    private readonly CancellationTokenSource stop = new();

    public App(IUiDispatcher dispatcher)
    {
        list = new(rows, Row, entry => entry.Id.ToString())
        {
            FillAvailableHeight = true,
            KeepEndVisible = true,
            EndTolerance = 40,
            Height = 620,
        };
        list.ScrollToEnd();
        _ = Replay(dispatcher, stop.Token);
    }

    private async Task Replay(IUiDispatcher dispatcher, CancellationToken token)
    {
        foreach (var post in Arrivals)
        {
            await Task.Delay(2400, token).ConfigureAwait(false);
            dispatcher.Post(() =>
            {
                if (!token.IsCancellationRequested)
                    Append(post);
            });
        }
    }

    private void Append(Post post)
    {
        rows.Add(new(rows.Count, post));
        list.SetItems(rows);
    }

    private void Send(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        Append(new(4, text.Trim()));
        draft.Value = "";
        list.ScrollToEnd();
    }

    private static Text Label(string s, float size, Color ink) =>
        new Text(s).FontSize(size).TextColor(ink);

    private Node Row(Entry item)
    {
        var p = item.Post;
        var time = new TimeOnly(19, 42).AddMinutes(Math.Floor((item.Id - 10000) / 2.0));
        var body = new List<Element>
        {
            new HStack(
                Label(Names[p.Person], 15, Tints[p.Person]).Bold(),
                Label(time.ToString("HH:mm"), 11, Soft)
            )
                .Spacing(8)
                .CrossAlignment(CrossAxisAlignment.Center),
            Label(p.Copy, 15, Ink),
        };
        if (p.Picture >= 0)
            body.Add(
                new Builder(ctx =>
                {
                    var w = Math.Min(280, ctx.Get<ViewportSize>().Width - 82);
                    return new Image(pictures[p.Picture])
                        .Width(w)
                        .Height(w * 92 / 176)
                        .CornerRadius(9)
                        .Margin(0, 5, 0, 1)
                        .AlignSelf(SelfAlignment.Start);
                })
            );
        if (p.Emoji != null)
            body.Add(
                new HStack(
                    Label(p.Emoji, 13, Ink),
                    Label((p.Count + (item.Liked.Value ? 1 : 0)).ToString(), 12, Ink).Bold()
                )
                    .Height(25)
                    .Padding(9, 0)
                    .Spacing(5)
                    .CornerRadius(12)
                    .Margin(0, 3, 0, 0)
                    .CrossAlignment(CrossAxisAlignment.Center)
                    .AlignSelf(SelfAlignment.Start)
                    .BackgroundColor(item.Liked.Value ? new Color(55, 80, 102) : Chip)
                    .OnTap(() => item.Liked.Value = !item.Liked.Value)
                    .Semantics(AccessibilityRole.Button, $"React {p.Emoji}")
            );
        return new HStack(
            new Image(avatars[p.Person]).Width(36).Height(36).CornerRadius(18),
            new VStack([.. body]).Spacing(2).Grow().Shrink().FlexBasis(0).MinWidth(0)
        )
            .CrossAlignment(CrossAxisAlignment.Start)
            .Spacing(11)
            .Padding(15, 10, 15, 4);
    }

    public override Element Build(BuildContext context)
    {
        var safe = context.Get<WindowInsets>();
        return new VStack(
            new HStack(
                Label("#", 28, Soft),
                new VStack(
                    Label("pixel-art", 17, Color.White).Bold(),
                    Label("Cove Studio", 12, Soft)
                ).Spacing(1),
                new Spacer(),
                new VStack().Width(7).Height(7).CornerRadius(4).BackgroundColor(Mint),
                Label("5 online", 13, Soft)
            )
                .Spacing(9)
                .Padding(17, 0)
                .Height(60)
                .CrossAlignment(CrossAxisAlignment.Center),
            new VStack(list).Grow().Shrink().FlexBasis(0).MinHeight(0).BackgroundColor(Paper),
            new HStack(
                new TextField(draft)
                {
                    Placeholder = "Message #pixel-art",
                    OnSubmitted = Send,
                    Input = new() { Action = TextInputAction.Send, PlaceholderColor = Soft },
                }
                    .Grow()
                    .Shrink()
                    .FlexBasis(0)
                    .Height(43)
                    .FontSize(15)
                    .Padding(16, 0)
                    .CornerRadius(22)
                    .TextColor(Ink)
                    .BackgroundColor(Chip),
                new VStack(Label("↑", 24, Paper).Bold())
                    .Width(42)
                    .Height(42)
                    .CornerRadius(21)
                    .CrossAlignment(CrossAxisAlignment.Center)
                    .MainAlignment(MainAxisAlignment.Center)
                    .BackgroundColor(Mint)
                    .OnTap(() => Send(draft.Value))
                    .Semantics(AccessibilityRole.Button, "Send")
            ).Padding(13, 0).Spacing(10).Height(66).CrossAlignment(CrossAxisAlignment.Center)
        )
            .HeightPercent(100)
            .BackgroundColor(Bar)
            .Padding(0, safe.Top, 0, Math.Max(0, safe.Keyboard - safe.Bottom));
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}
