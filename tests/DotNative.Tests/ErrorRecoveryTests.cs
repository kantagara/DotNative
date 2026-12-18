using DotNative;

internal static class ErrorRecoveryTests
{
    public static void Run()
    {
        InspectOnlyCommittedNodes();
        BoundaryFallbackAndRetry();
        FallbackFailurePropagatesOutward();
        RejectedBatchWithoutBoundaryKeepsHostUsable();
        RejectedBatchSurfacesToBoundary();
        UncertainRejectionStillFaults();
        HoverRediffsOnlyAffectedPath();
        ListViewRecoversAfterFailedRenders();
    }

    private static void InspectOnlyCommittedNodes()
    {
        var transport = new RejectingTransport();
        int padding = 12;
        using var host = new RenderHost(
            new Factory(() =>
                new VStack(
                    new TextField("private-value", _ => { }).WithKey("private-key"),
                    new Text("private-label")
                        .TrackSource(@"C:\private-dir\Card.cs", 31, "Build")
                        .Padding(5)
                ).Padding(padding)
            ),
            new Dispatcher(),
            transport
        );
        Require(host.CaptureInspection().Count == 0);
        host.SetViewport(360, 640);
        host.RenderNow();
        var before = host.CaptureInspection();
        Require(before.Count == 3 && before[0].Owner == "Factory" && before[0].Padding == 12);
        Require(
            before[2].Source is { File: "Card.cs", Line: 31, Member: "Build" }
                && before[1].Source is null
        );
        Require(before[1].Parent == before[0].Id && before[2].Order == 1);
        Require(!System.Text.Json.JsonSerializer.Serialize(before).Contains("private-"));
        padding = 24;
        transport.RejectNext = true;
        try
        {
            host.RenderNow();
            throw new Exception("Expected rejection");
        }
        catch (NativeEngineException) { }
        Require(before.SequenceEqual(host.CaptureInspection()));
        host.RenderNow();
        Require(host.CaptureInspection()[0].Padding == 24);
    }

    private static void BoundaryFallbackAndRetry()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var fail = new State<bool>(false);
        var errors = new List<Exception>();
        int builds = 0;
        ErrorBoundary boundary = null!;
        boundary = new ErrorBoundary(
            new Builder(_ =>
            {
                builds++;
                return fail.Value
                    ? throw new InvalidOperationException("boom")
                    : new Text("content");
            }),
            error => new Button("retry " + error.Message, () => boundary.Reset())
        )
        {
            OnError = errors.Add,
        };
        using var host = new RenderHost(
            new Factory(() => new VStack(new Text("sibling"), boundary)),
            dispatcher,
            native
        );
        host.RenderNow();
        var sibling = native.Find("sibling");
        Require(native.Find("content") != 0 && errors.Count == 0);

        fail.Value = true;
        dispatcher.Drain();
        Require(errors is [InvalidOperationException { Message: "boom" }]);
        Require(native.Find("sibling") == sibling);
        Require(!native.Nodes.Values.Any(node => node.Text == "content"));
        var retry = native.Find("retry boom");

        // The failed component is not mounted: its state no longer schedules work,
        // and the retained boundary keeps the fallback until Reset.
        fail.Value = false;
        Require(dispatcher.Count == 0);
        host.RenderNow();
        Require(native.Find("retry boom") == retry && errors.Count == 1);

        Require(host.DispatchClick(retry));
        dispatcher.Drain();
        Require(native.Find("content") != 0 && errors.Count == 1);
        Require(!native.Nodes.Values.Any(node => node.Text == "retry boom"));

        // A retry that fails again shows the fallback and reports again.
        fail.Value = true;
        dispatcher.Drain();
        Require(errors.Count == 2);
        int before = builds;
        boundary.Reset();
        dispatcher.Drain();
        Require(builds == before + 1 && errors.Count == 3 && native.Find("retry boom") != 0);
        fail.Value = false;
        boundary.Reset();
        dispatcher.Drain();
        Require(native.Find("content") != 0 && native.Find("sibling") == sibling);
    }

    private static void FallbackFailurePropagatesOutward()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var inner = new ErrorBoundary(
            new Builder(_ => throw new InvalidOperationException("child")),
            _ => throw new InvalidOperationException("fallback")
        );
        Exception? outerError = null;
        var outer = new ErrorBoundary(inner, error => new Text("outer " + error.Message))
        {
            OnError = error => outerError = error,
        };
        using var host = new RenderHost(new Factory(() => outer), dispatcher, native);
        host.RenderNow();
        Require(native.Find("outer fallback") != 0 && outerError?.Message == "fallback");

        // Without a boundary, a Build exception still aborts the render.
        using var bare = new RenderHost(
            new Builder(_ => throw new InvalidOperationException("bare")),
            dispatcher,
            new NativeModel()
        );
        try
        {
            bare.RenderNow();
            throw new Exception("Expected the build failure to escape.");
        }
        catch (InvalidOperationException error) when (error.Message == "bare") { }
    }

    private static void RejectedBatchWithoutBoundaryKeepsHostUsable()
    {
        var dispatcher = new Dispatcher();
        var transport = new RejectingTransport();
        var native = transport.Native;
        var items = new State<string[]>(["one"]);
        int clicks = 0;
        using var host = new RenderHost(
            new Factory(() =>
                new VStack([
                    new Button("click", () => clicks++).WithKey("button"),
                    .. items.Value.Select(item => new Text(item).WithKey(item)),
                ])
            ),
            dispatcher,
            transport
        );
        host.RenderNow();
        var button = native.Find("click");
        var one = native.Find("one");

        transport.RejectNext = true;
        items.Value = ["one", "two", "three"];
        try
        {
            dispatcher.Drain();
            throw new Exception("Expected the rejection on the host error path.");
        }
        catch (NativeEngineException error) when (error.StateUnchanged) { }
        Require(transport.Rejected == 1 && native.Nodes.Count == 3);

        // The next render re-sends the same changes against the committed tree:
        // ids that native never created are reused without duplicates.
        host.RenderNow();
        Require(native.Find("two") != 0 && native.Find("three") != 0);
        Require(native.Find("one") == one && native.Find("click") == button);
        Require(host.DispatchClick(button) && clicks == 1);

        // Removals roll back too: the rejected delete must be sent again.
        transport.RejectNext = true;
        items.Value = ["one"];
        try
        {
            dispatcher.Drain();
            throw new Exception("Expected the rejection on the host error path.");
        }
        catch (NativeEngineException) { }
        Require(native.Nodes.Count == 5);
        host.RenderNow();
        Require(native.Nodes.Count == 3 && !native.Nodes.Values.Any(node => node.Text == "two"));
    }

    private static void RejectedBatchSurfacesToBoundary()
    {
        var dispatcher = new Dispatcher();
        var transport = new RejectingTransport();
        var native = transport.Native;
        var count = new State<int>(1);
        var errors = new List<Exception>();
        var boundary = new ErrorBoundary(
            new Builder(_ => new VStack(
                Enumerable
                    .Range(0, count.Value)
                    .Select(i => (Element)new Text($"item {i}").WithKey($"item {i}"))
                    .ToArray()
            )),
            error => new Text("fallback")
        )
        {
            OnError = errors.Add,
        };
        using var host = new RenderHost(
            new Factory(() => new VStack(new Text("outside"), boundary)),
            dispatcher,
            transport
        );
        host.RenderNow();
        var outside = native.Find("outside");

        transport.RejectNext = true;
        count.Value = 3;
        dispatcher.Drain();
        Require(transport.Rejected == 1);
        Require(errors is [NativeEngineException { StateUnchanged: true }]);
        Require(native.Find("fallback") != 0 && native.Find("outside") == outside);
        Require(
            !native.Nodes.Values.Any(node => node.Text.StartsWith("item", StringComparison.Ordinal))
        );

        boundary.Reset();
        dispatcher.Drain();
        Require(native.Find("item 2") != 0 && errors.Count == 1);
        Require(!native.Nodes.Values.Any(node => node.Text == "fallback"));
    }

    private static void UncertainRejectionStillFaults()
    {
        var dispatcher = new Dispatcher();
        var transport = new RejectingTransport { StateUnchanged = false };
        var label = new State<string>("a");
        var host = new RenderHost(new Factory(() => new Text(label.Value)), dispatcher, transport);
        host.RenderNow();
        transport.RejectNext = true;
        label.Value = "b";
        try
        {
            dispatcher.Drain();
            throw new Exception("Expected an uncertain native failure.");
        }
        catch (NativeEngineException error) when (!error.StateUnchanged) { }
        try
        {
            host.RenderNow();
            throw new Exception("Uncertain native state must fault the host.");
        }
        catch (InvalidOperationException) { }
    }

    private static void HoverRediffsOnlyAffectedPath()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var button = new Button("hover me", () => { }).OnState(
            InteractionState.Hovered,
            new(Opacity: .5f)
        );
        var sections = Enumerable
            .Range(0, 20)
            .Select(section =>
                (Element)
                    new VStack(
                        Enumerable
                            .Range(0, 50)
                            .Select(i => (Element)new Text($"{section}:{i}"))
                            .Prepend(section == 7 ? new VStack(button) : new Text("pad"))
                            .ToArray()
                    )
            )
            .ToArray();
        using var host = new RenderHost(
            new Factory(() => new VStack(sections)),
            dispatcher,
            native
        );
        host.RenderNow();
        int full = host.LastDiffedNodes;
        Require(full > 1000);
        var id = native.Find("hover me");
        int flushes = native.Flushes;

        host.DispatchInput(id, NativeEventKind.HoverChanged, 1, "");
        dispatcher.Drain();
        // root + 20 sections + 51 children of the hovered section + the button.
        Require(native.Flushes == flushes + 1 && host.LastDiffedNodes < 80);

        host.DispatchInput(id, NativeEventKind.HoverChanged, 0, "");
        dispatcher.Drain();
        Require(native.Flushes == flushes + 2 && host.LastDiffedNodes < 80);

        // Accessibility changes still re-diff the whole tree.
        host.SetSystemAccessibility(AccessibilityPreferences.Default with { FontScale = 1.5f });
        dispatcher.Drain();
        Require(host.LastDiffedNodes >= full);
    }

    private static void ListViewRecoversAfterFailedRenders()
    {
        var dispatcher = new Dispatcher();
        var transport = new RejectingTransport();
        var native = transport.Native;
        var fail = new State<bool>(false);
        var list = new ListView<int>(
            Enumerable.Range(0, 1000).ToArray(),
            value => new Text($"row {value}"),
            value => value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            40
        )
        {
            Height = 200,
            CacheExtent = 0,
            Overscan = 1,
        };
        using var host = new RenderHost(
            new Factory(() =>
                new VStack(
                    list,
                    new Builder(_ =>
                        fail.Value ? throw new InvalidOperationException("sibling") : new Text("ok")
                    )
                )
            ),
            dispatcher,
            transport
        );
        host.SetViewport(300, 400);
        host.RenderNow();
        Require(native.Find("row 0") != 0);

        // ListView builds its new window, then a later sibling fails the render.
        list.SetItems(Enumerable.Range(500, 1000).ToArray());
        fail.Value = true;
        try
        {
            dispatcher.Drain();
            throw new Exception("Expected the sibling build failure.");
        }
        catch (InvalidOperationException error) when (error.Message == "sibling") { }
        Require(native.Find("row 0") != 0);
        fail.Value = false;
        dispatcher.Drain();
        Require(native.Find("row 500") != 0 && !RowTexts(native).Contains("row 0"));

        // Same after a native rejection: the cached window is re-diffed against
        // the committed tree on the next render.
        transport.RejectNext = true;
        list.SetItems(Enumerable.Range(2000, 1000).ToArray());
        try
        {
            dispatcher.Drain();
            throw new Exception("Expected the native rejection.");
        }
        catch (NativeEngineException) { }
        Require(native.Find("row 500") != 0);
        host.RenderNow();
        var rows = RowTexts(native);
        Require(rows.Contains("row 2000") && !rows.Contains("row 500"));
        Require(rows.Count < 20);
    }

    private static List<string> RowTexts(NativeModel native) =>
        native
            .Nodes.Values.Select(node => node.Text)
            .Where(text => text.StartsWith("row ", StringComparison.Ordinal))
            .ToList();

    private static void Require(bool condition)
    {
        if (!condition)
            throw new Exception("Error recovery invariant failed.");
    }

    private sealed class RejectingTransport : ICommandTransport
    {
        public NativeModel Native { get; } = new();
        public bool RejectNext { get; set; }
        public bool StateUnchanged { get; init; } = true;
        public int Rejected { get; private set; }

        public void Flush(ReadOnlySpan<byte> commands)
        {
            if (RejectNext)
            {
                RejectNext = false;
                Rejected++;
                throw new NativeEngineException("Injected rejection", StateUnchanged);
            }
            Native.Flush(commands);
        }
    }
}
