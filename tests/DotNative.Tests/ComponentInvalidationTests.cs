using DotNative;

internal static class ComponentInvalidationTests
{
    private sealed class Sink : ICommandTransport
    {
        public void Flush(ReadOnlySpan<byte> commands) { }
    }

    private static void CheckRetainedTreeAllocations()
    {
        var dispatcher = new Dispatcher();
        var counter = new Counter();
        var stable = new Builder(_ => new VStack(
            Enumerable.Range(0, 10_000).Select(i => (Element)new Text($"row {i}")).ToArray()
        ));
        var root = new Builder(_ => new VStack(stable, counter));
        // NativeModel independently walks the entire tree and allocates its own visited set.
        using var host = new RenderHost(root, dispatcher, new Sink());
        host.RenderNow();
        counter.Value.Value = 1;
        dispatcher.Drain();
        long before = GC.GetAllocatedBytesForCurrentThread();
        counter.Value.Value = 2;
        dispatcher.Drain();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Require(counter.Builds == 3 && host.LastDiffedNodes < 10);
        // One iterator per retained leaf would exceed this budget.
        if (allocated >= 256 * 1024)
            throw new Exception($"Counter update allocated {allocated} bytes for a retained tree.");
    }

    private static void ModifiersShareUnchangedStyles()
    {
        Node Chip() =>
            new VStack(new Text("3").FontSize(13).TextColor(Color.White).Bold())
                .Width(40)
                .Height(26)
                .Padding(8, 0)
                .CornerRadius(8)
                .BackgroundColor(Color.Blue);
        Require(Chip().Layout == Chip().Layout && Chip().Style == Chip().Style);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            Chip();
        long allocated = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;
        // Nine descriptions. Copying every style part with each of them took about 7 KB.
        if (allocated >= 5 * 1024)
            throw new Exception($"Describing a small styled box allocated {allocated} bytes.");
    }

    private static void PendingChangeRendersOnceWithinItsFrame()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var counter = new Counter();
        using var host = new RenderHost(counter, dispatcher, native);
        host.RenderNow();
        int flushes = native.Flushes;
        host.RenderPending();
        Require(native.Flushes == flushes && counter.Builds == 1);

        counter.Value.Value = 1;
        host.RenderPending();
        Require(native.Find("counter 1") != 0 && counter.Builds == 2);
        // The render that was posted for the same change finds nothing left to do.
        dispatcher.Drain();
        Require(counter.Builds == 2);

        counter.Value.Value = 2;
        dispatcher.Drain();
        Require(native.Find("counter 2") != 0 && counter.Builds == 3);
    }

    public static void Run()
    {
        CheckRetainedTreeAllocations();
        ModifiersShareUnchangedStyles();
        PendingChangeRendersOnceWithinItsFrame();
        WideSiblingAllocations(keyed: false);
        WideSiblingAllocations(keyed: true);
        SameLengthOccurrenceChanges();
        ChangedKeysAndKinds();
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var counter = new Counter();
        int rootBuilds = 0;
        int staticBuilds = 0;
        var show = new State<bool>(true);
        var theme = new State<ThemeData>(ThemeData.Light);
        var unrelatedContext = new State<string>("first");
        var staticBranch = new Builder(_ =>
        {
            staticBuilds++;
            return new VStack(
                Enumerable.Range(0, 10_000).Select(i => (Element)new Text($"static {i}")).ToArray()
            );
        });
        var root = new Builder(_ =>
        {
            rootBuilds++;
            return new ContextScope<string>(
                unrelatedContext.Value,
                new Theme(
                    theme.Value,
                    new VStack(staticBranch, show.Value ? counter : new Text("hidden"))
                )
            );
        });
        using var host = new RenderHost(root, dispatcher, native);
        host.RenderNow();
        Require(host.LastResolvedElements > 10_000);
        counter.Value.Value = 1;
        counter.Value.Value = 2;
        dispatcher.Drain();
        Require(rootBuilds == 1 && staticBuilds == 1 && counter.Builds == 2);
        Require(host.LastResolvedElements < 20 && host.LastDiffedNodes < 10);
        Require(native.Find("counter 2") != 0);

        // A skipped branch must retain callbacks, including freshly built closures.
        Require(host.DispatchClick(native.Find("capture 2")));
        Require(counter.Captured == 2);
        theme.Value = ThemeData.Dark;
        dispatcher.Drain();
        Require(rootBuilds == 2 && staticBuilds == 1 && counter.Builds == 3);
        Require(
            native
                .Nodes[native.Find("static 9999")]
                .Style.AsSpan(12, 4)
                .SequenceEqual(new byte[] { 255, 255, 255, 255 })
        );
        unrelatedContext.Value = "second";
        dispatcher.Drain();
        Require(counter.Builds == 3 && staticBuilds == 1);

        // Failed candidates retain the previous subscriptions and can be retried.
        counter.Fail = true;
        counter.Value.Value = 3;
        try
        {
            dispatcher.Drain();
            throw new Exception("Expected failed build.");
        }
        catch (BuildException) { }
        Require(native.Find("counter 2") != 0);
        counter.Fail = false;
        counter.Value.Value = 4;
        dispatcher.Drain();
        Require(native.Find("counter 4") != 0);

        show.Value = false;
        dispatcher.Drain();
        int builds = counter.Builds;
        int flushes = native.Flushes;
        counter.Value.Value = 5;
        dispatcher.Drain();
        Require(counter.Builds == builds && native.Flushes == flushes);
        show.Value = true;
        dispatcher.Drain();
        Require(counter.Builds == builds + 1 && native.Find("counter 5") != 0);

        int beforeReload = staticBuilds;
        host.RequestRebuild();
        dispatcher.Drain();
        Require(staticBuilds == beforeReload + 1);
        host.Dispose();
        counter.Value.Value = 6;
        dispatcher.Drain();
        RetainedInsertionAndSharedOccurrences();
        RejectDuplicateAcrossRetainedBranch();
    }

    private static void WideSiblingAllocations(bool keyed)
    {
        var dispatcher = new Dispatcher();
        var version = new State<int>(0);
        var rows = Enumerable
            .Range(0, 5_000)
            .Select(i => (Element)(keyed ? new Text("row").WithKey($"r{i}") : new Text("row")))
            .ToArray();
        var root = new Factory(() =>
        {
            var changed = new Text(version.Value.ToString());
            rows[2500] = keyed ? changed.WithKey("r2500") : changed;
            return new VStack(rows);
        });
        using var host = new RenderHost(root, dispatcher, new Sink());
        host.RenderNow();
        version.Value = 1;
        dispatcher.Drain();
        long before = GC.GetAllocatedBytesForCurrentThread();
        version.Value = 2;
        dispatcher.Drain();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Require(host.LastDiffedNodes == rows.Length + 1);
        // Four reference arrays plus normal rendering overhead. A dictionary
        // and queue per child would cost over a MiB even without native work.
        if (allocated >= 320 * 1024)
            throw new Exception(
                $"Wide sibling update (keyed={keyed}) allocated {allocated} bytes."
            );
    }

    private static void SameLengthOccurrenceChanges()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        int builds = 0;
        var shared = new Builder(_ => new Text($"occurrence {++builds}"));
        var repeat = new State<bool>(false);
        var other = new Text("other");
        var root = new Factory(() => new VStack(repeat.Value ? shared : other, shared));
        using var host = new RenderHost(root, dispatcher, native);
        host.RenderNow();
        repeat.Value = true;
        dispatcher.Drain();
        Require(builds == 2);
        Require(native.Nodes[native.Root].Children[0] == native.Find("occurrence 1"));
        repeat.Value = false;
        dispatcher.Drain();
        Require(builds == 2);
        Require(native.Nodes[native.Root].Children[1] == native.Find("occurrence 1"));
    }

    private static void ChangedKeysAndKinds()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var first = new Text("first").WithKey("a");
        Element last = new Text("last").WithKey("b");
        var root = new Factory(() => new VStack(first, last));
        using var host = new RenderHost(root, dispatcher, native);
        host.RenderNow();
        uint original = native.Find("last");
        last = new Text("collision").WithKey("a");
        try
        {
            host.RenderNow();
            throw new Exception("Expected a duplicate key error");
        }
        catch (InvalidOperationException error)
            when (error.Message.Contains("Duplicate sibling key")) { }
        Require(native.Find("last") == original);
        last = new Button("changed", () => { }).WithKey("b");
        host.RenderNow();
        Require(!native.Nodes.ContainsKey(original));
        Require(native.Nodes[native.Root].Children[1] == native.Find("changed"));
    }

    private static void RejectDuplicateAcrossRetainedBranch()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var controller = new ScrollController();
        var add = new State<bool>(false);
        int builds = 0;
        var retained = new Builder(_ =>
        {
            builds++;
            return new ScrollView(new Text("first")) { Controller = controller };
        });
        var sibling = new Builder(_ =>
            add.Value
                ? new ScrollView(new Text("duplicate")) { Controller = controller }
                : new Text("original")
        );
        using var host = new RenderHost(
            new Factory(() => new VStack(retained, sibling)),
            dispatcher,
            native
        );
        host.RenderNow();
        int flushes = native.Flushes;
        add.Value = true;
        try
        {
            dispatcher.Drain();
            throw new Exception("A retained controller was mounted twice.");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("ScrollController")) { }
        Require(builds == 1 && native.Flushes == flushes && native.Find("original") != 0);
    }

    private static void RetainedInsertionAndSharedOccurrences()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var prepend = new State<bool>(false);
        var value = new State<int>(0);
        int builds = 0;
        var child = new Builder(_ =>
        {
            builds++;
            return new Text($"retained {value.Value}").WithKey("retained");
        });
        using var host = new RenderHost(
            new Factory(() =>
                prepend.Value ? new VStack(new Text("new"), child) : new VStack(child)
            ),
            dispatcher,
            native
        );
        host.RenderNow();
        uint id = native.Find("retained 0");
        prepend.Value = true;
        dispatcher.Drain();
        Require(builds == 1 && native.Find("retained 0") == id);
        value.Value = 1;
        dispatcher.Drain();
        Require(builds == 2 && native.Find("retained 1") == id);

        var shared = new Counter();
        var two = new State<bool>(true);
        var otherNative = new NativeModel();
        using var other = new RenderHost(
            new Factory(() => two.Value ? new VStack(shared, shared) : new VStack(shared)),
            dispatcher,
            otherNative
        );
        other.RenderNow();
        Require(shared.Builds == 2);
        two.Value = false;
        dispatcher.Drain();
        shared.Value.Value = 1;
        dispatcher.Drain();
        Require(shared.Builds == 3 && otherNative.Find("counter 1") != 0);
    }

    private static void Require(bool value)
    {
        if (!value)
            throw new Exception("Component invalidation assertion failed.");
    }

    private sealed class BuildException : Exception { }

    private sealed class Counter : Component
    {
        internal readonly State<int> Value = new(0);
        internal int Builds;
        internal int Captured;
        internal bool Fail;

        public override Element Build(BuildContext context)
        {
            Builds++;
            _ = Theme.Of(context);
            int value = Value.Value;
            if (Fail)
                throw new BuildException();
            return new VStack(
                new Text($"counter {value}"),
                new Button($"capture {value}", () => Captured = value)
            );
        }
    }
}
