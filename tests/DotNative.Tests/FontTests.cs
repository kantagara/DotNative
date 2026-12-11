using System.Buffers.Binary;
using DotNative;

internal static class FontTests
{
    public static void Run()
    {
        var bytes = new byte[12];
        var font = FontSource.FromBytes("Test", bytes);
        bytes[0] = 255;
        Check(font.Data[0] == 0);
        using var stream = new MemoryStream(bytes);
        var streamed = FontSource.FromStreamAsync("Test", stream).GetAwaiter().GetResult();
        Check(stream.CanRead && streamed.Data[0] == 255);
        var input = new[] { new FontAxis("wght", 650), new FontAxis("wdth", 125) };
        var axes = new FontVariationSettings(input);
        input[0] = new("wght", 100);
        Check(axes.Axes[0].Tag == "wdth" && axes.Axes[1].Value == 650);
        Check(axes.Equals(new FontVariationSettings(new("wdth", 125), new("wght", 650))));
        Reject(() => new FontVariationSettings(new FontAxis("wght", float.NaN)));
        Reject(() => new FontVariationSettings(new FontAxis("bad", 1)));
        Reject(() => new FontVariationSettings(new("wght", 1), new("wght", 2)));
        Reject(() => FontSource.FromBytes("Test", new byte[3]));
        var state = new State<Text>(new Text("font").FontSource(font).FontVariations(axes));
        var native = new NativeModel();
        var dispatcher = new Dispatcher();
        using var host = new RenderHost(new Factory(() => state.Value), dispatcher, native);
        host.RenderNow();
        var id = native.Find("font");
        Check(native.Nodes[id].FontAxes[0] == 2);
        Check(BinaryPrimitives.ReadSingleLittleEndian(native.Nodes[id].FontAxes.AsSpan(5)) == 125);
        Check(native.Nodes[id].FontAsset.Length == 24);
        Check(native.Fonts.Count == 1);
        Check(native.Nodes[id].FontAsset.AsSpan(4, 4).SequenceEqual("Test"u8));
        Check(native.Nodes[id].FontAsset.AsSpan(12).SequenceEqual(font.Data));
        // A new FontSource with identical content must reuse the registration.
        state.Value = state.Value.FontSource(FontSource.FromBytes("Test", font.Data));
        dispatcher.Drain();
        Check(native.Fonts.Count == 1 && native.Nodes[id].FontAsset.Length == 24);
        state.Value = state.Value.FontSource(null).FontVariations(null);
        dispatcher.Drain();
        Check(native.Find("font") == id && native.Nodes[id].FontAxes[0] == 0);
        Check(native.Nodes[id].FontAsset.SequenceEqual(new byte[8]));
        state.Value = state.Value.FontSource(font);
        dispatcher.Drain();
        Check(native.Fonts.Count == 1 && native.Nodes[id].FontAsset.Length == 24);
        Check(new Text("x").FontSource(font).FontFamily("Other").FontAsset is null);
        // Embedded fonts are read once at their exact size and cached per assembly.
        var assembly = typeof(FontTests).Assembly;
        using var resource = assembly.GetManifestResourceStream("DotNativeTest.ttc")!;
        var expected = new byte[resource.Length];
        resource.ReadExactly(expected);
        // A resource font is declared without being read: only mounting a node that uses
        // it, or asking for its bytes, loads it.
        var embedded = FontSource.FromResource(assembly, "Test", "DotNativeTest.ttc");
        var unused = FontSource.FromResource(assembly, "Unused", "DotNativeTest.otc");
        Check(!embedded.IsLoaded && !unused.IsLoaded);
        Check(embedded.CacheKey != unused.CacheKey && !embedded.IsLoaded);
        Check(embedded.CacheKey == embedded.CacheKey);
        var lazyState = new State<Text>(new Text("lazy").FontSource(embedded));
        var lazyNative = new NativeModel();
        using (
            var lazyHost = new RenderHost(
                new Factory(() => lazyState.Value),
                new Dispatcher(),
                lazyNative
            )
        )
        {
            Check(!embedded.IsLoaded);
            lazyHost.RenderNow();
        }
        Check(embedded.IsLoaded && lazyNative.Fonts.Count == 1);
        // The first frame that needed a font starts reading the still-unread declared ones
        // in the background, so a later screen finds its face ready.
        for (int wait = 0; !unused.IsLoaded && wait < 1000; wait++)
            Thread.Sleep(10);
        Check(unused.IsLoaded);
        Check(embedded.Data.SequenceEqual(expected));
        // A missing resource is still reported when declared, without reading anything.
        try
        {
            FontSource.FromResource(assembly, "Test", "missing/font.ttf");
            Check(false);
        }
        catch (FileNotFoundException) { }
        Check(
            ReferenceEquals(
                embedded,
                FontSource.FromResource(assembly, "Test", "DotNativeTest.ttc")
            )
        );
        // Application assets fall back to the assembly's resources off Android.
        Check(AppAssets.Exists(assembly, "DotNativeTest.ttc"));
        Check(!AppAssets.Exists(assembly, "missing/asset.png"));
        Check(AppAssets.ReadAllBytes(assembly, "DotNativeTest.ttc").SequenceEqual(expected));
        try
        {
            AppAssets.Open(assembly, "missing/asset.png");
            Check(false);
        }
        catch (FileNotFoundException) { }
        Check(
            FontSource.FromBytes("test", expected).CacheKey
                == FontSource.FromBytes("TEST", expected).CacheKey
        );
        Check(embedded.CacheKey != font.CacheKey);
        // A length-misreporting or forward-only stream still yields the whole font.
        var forward = FontSource
            .FromStreamAsync("Test", new ForwardOnly(expected))
            .GetAwaiter()
            .GetResult();
        Check(forward.Data.SequenceEqual(expected));
        // A batch that carried a font must not pin its megabytes for later small batches.
        var buffer = new CommandBuffer();
        buffer.SetFontSource(1, FontSource.FromBytes("Test", new byte[2 * 1024 * 1024]));
        Check(buffer.Capacity >= 2 * 1024 * 1024);
        buffer.Reset();
        Check(buffer.Capacity >= 2 * 1024 * 1024);
        buffer.Create(1, NodeKind.Text);
        var small = buffer.WrittenSpan.ToArray();
        buffer.Reset();
        Check(buffer.Capacity <= 256 * 1024);
        buffer.Create(1, NodeKind.Text);
        Check(buffer.WrittenSpan.SequenceEqual(small));
    }

    private sealed class ForwardOnly(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }

    private static void Reject(Action action)
    {
        try
        {
            action();
        }
        catch (ArgumentException)
        {
            return;
        }
        throw new Exception("Invalid font input accepted");
    }

    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Font contract failed");
    }
}
