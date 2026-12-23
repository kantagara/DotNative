using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using DotNative;

internal static class ListViewTests
{
    private static void VirtualizedByDefault()
    {
        var values = Enumerable.Range(0, 10_000).ToArray();
        var list = new ListView<int>(values, x => new Text(x.ToString()), x => x.ToString());
        Check(list.Height == 200, "Keep the existing ListView viewport default");
        var native = new NativeModel();
        var dispatcher = new Dispatcher();
        using var host = new RenderHost(list, dispatcher, native);
        host.SetViewport(300, 400);
        host.RenderNow();
        Check(
            native.Nodes.Values.Single(n => n.Kind == 4).Virtualized,
            "ListView must select native virtualization by default"
        );
        Check(native.Nodes.Count < 100, "Default list must not realize 10,000 rows");
        list.SetItems([]);
        dispatcher.Drain();
        Check(!native.Nodes.Values.Any(n => n.Kind == 2), "Clear releases row contents");
    }

    public static void Run()
    {
        StaleScrollCallbackRejected();
        VirtualizedByDefault();
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        int built = 0,
            clicked = -1;
        var items = Enumerable.Range(0, 10_000).ToArray();
        var list = new ListView<int>(
            items,
            value =>
            {
                built++;
                return new Button($"Item {value}", () => clicked = value);
            },
            value => value.ToString(CultureInfo.InvariantCulture),
            40
        )
        {
            CacheExtent = 0,
            Height = 400,
            Overscan = 4,
        };
        using var host = new RenderHost(list, dispatcher, native);
        host.SetViewport(300, 400);
        host.RenderNow();
        var scrollId = native.Nodes.Single(x => x.Value.Kind == 4).Key;
        Check(
            native.Nodes[scrollId].Virtualized,
            "VirtualList must opt into the native collection backend"
        );
        Check(built <= 20 && native.Nodes.Count < 50, "10,000 rows must not become 10,000 views");
        var obsoleteButton = native.Find("Item 0");
        Scroll(0, 400, 0);
        dispatcher.Drain();
        Scroll(20_000, 400, 0);
        dispatcher.Drain();
        Check(native.Nodes.Count < 50 && built < 50, "Window size must remain bounded");
        Check(!native.Nodes.ContainsKey(obsoleteButton), "Offscreen views must be released");
        host.DispatchClick(obsoleteButton);
        Check(clicked == -1, "Obsolete row callback must not run");
        var retained = native.Find("Item 500");
        host.DispatchClick(retained);
        Check(clicked == 500, "Visible callback must address correct item");
        int before = built;
        Scroll(20_001, 400, 0);
        dispatcher.Drain();
        Check(
            native.Find("Item 500") == retained && built == before,
            "Pixel scrolling within the same window must retain rows"
        );
        Check(
            host.LastResolvedElements <= 6 && host.LastDiffedNodes <= 6,
            "Pixel scrolling must visit only the window/controller path, not every mounted row"
        );
        list.SetItems(new[] { -1 }.Concat(items).ToArray());
        dispatcher.Drain();
        Check(
            list.Controller.Offset == 20_041 && native.Find("Item 500") == retained,
            "Prepending must preserve visible key and intra-row offset"
        );
        var revision = BinaryPrimitives.ReadUInt32LittleEndian(
            native.Nodes[scrollId].ScrollPosition
        );
        Check(revision > 0, "Anchor adjustment must issue a native scroll request");
        Scroll(0, 400, 0);
        dispatcher.Drain();
        Check(
            list.Controller.Offset == 20_041,
            "Old native events must not undo a programmatic scroll"
        );
        list.SetItems(items.Reverse().ToArray());
        dispatcher.Drain();
        Check(
            list.Controller.Offset == 9499 * 40 + 1 && native.Find("Item 500") == retained,
            "Reordering must preserve the anchor"
        );
        list.ScrollToIndex(9999);
        dispatcher.Drain();
        Check(
            list.Controller.Offset == 399_600 && native.Nodes.Values.Any(n => n.Text == "Item 0"),
            "Jump-to-end must realize the final row"
        );
        list.SetItems([]);
        dispatcher.Drain();
        Check(
            native.Nodes.Count == 4 && list.Controller.Offset == 0,
            "Empty lists must release all row views"
        );
        var bad = new CommandBuffer();
        try
        {
            bad.SetScrollPosition(1, (1, float.NaN, true));
            throw new Exception("Invalid offset accepted");
        }
        catch (ArgumentOutOfRangeException)
        {
            Check(bad.IsEmpty, "Invalid offset wrote a partial command");
        }
        try
        {
            list.SetItems([1, 1]);
            throw new Exception("Duplicate keys accepted");
        }
        catch (ArgumentException)
        {
            Check(native.Nodes.Count == 4, "Invalid data modified the list");
        }
        ThemeChangesAcrossCachedAndRecycledRows();
        CachedWindowCoversFastScroll();
        FirstScreenDoesNotWaitForTheCache();
        AutomaticMeasurements();
        InitiallyTallRowStartsAtTop();
        UnchangedRowsSurviveSnapshots();
        ReplacedContentIsMeasuredAgain();
        RowsMatchTheirSnapshot();
        AppendingDoesNotCopyTheList();
        ReadingPositionSurvivesArrivingRows();
        VariableExtents();
        SharedControllerRejected();
        BackendChangesReplaceNativeNodes();
        OffscreenSubscriptionsAreReleased();
        void Scroll(float offset, float viewport, uint sequence) =>
            host.DispatchInput(
                scrollId,
                NativeEventKind.ScrollChanged,
                offset,
                $"{sequence}:{viewport.ToString(CultureInfo.InvariantCulture)}"
            );
    }

    private static void FirstScreenDoesNotWaitForTheCache()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var list = new ListView<int>(
            Enumerable.Range(0, 10_000).ToArray(),
            value => new Text($"First {value}"),
            value => value.ToString(),
            40
        )
        {
            Height = 400,
            Overscan = 0,
        };
        using var host = new RenderHost(list, dispatcher, native);
        host.SetViewport(300, 400);
        host.RenderNow();
        int Rows() => native.Nodes.Values.Count(node => node.Text?.StartsWith("First ") == true);
        int first = Rows();
        Check(first is >= 10 and <= 14, $"The first screen of 10 rows built {first}");
        host.DispatchInput(
            native.Nodes.Single(node => node.Value.Kind == 4).Key,
            NativeEventKind.ScrollChanged,
            0,
            "0:400"
        );
        dispatcher.Drain();
        Check(Rows() >= 20, $"The cache must follow the first report, got {Rows()} rows");
    }

    private static void ThemeChangesAcrossCachedAndRecycledRows()
    {
        var theme = new State<ThemeData>(ThemeData.Light);
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var list = new ListView<int>(
            Enumerable.Range(0, 10_000).ToArray(),
            value => new Text($"Themed {value}"),
            value => value.ToString(),
            40
        )
        {
            Height = 320,
        };
        using var host = new RenderHost(
            new Factory(() => new Theme(theme.Value, list)),
            dispatcher,
            native
        );
        host.SetViewport(390, 844);
        host.RenderNow();
        var scroll = native.Nodes.Single(pair => pair.Value.Kind == 4).Key;
        for (var cycle = 0; cycle < 20; cycle++)
        {
            var dark = cycle % 2 == 0;
            theme.Value = dark ? ThemeData.Dark : ThemeData.Light;
            // Several native offsets arrive before the managed frame; only the latest window matters.
            var offset =
                cycle % 3 == 0 ? 0
                : cycle % 3 == 1 ? 200_000
                : 80_000;
            host.DispatchInput(scroll, NativeEventKind.ScrollChanged, offset / 2, "0:320");
            host.DispatchInput(scroll, NativeEventKind.ScrollChanged, offset, "0:320");
            dispatcher.Drain();
            var visible = native
                .Nodes.Values.Where(node => node.Text.StartsWith("Themed "))
                .ToArray();
            Check(
                visible.Length > 0 && native.Nodes.Count < 100,
                "Theme/scroll changes left an empty or unbounded list."
            );
            Check(
                visible.Any(node => node.Text == $"Themed {offset / 40}"),
                "Latest scroll target is missing."
            );
            var color = dark ? new byte[] { 255, 255, 255, 255 } : new byte[] { 0, 0, 0, 255 };
            Check(
                visible.All(node => node.Style.AsSpan(12, 4).SequenceEqual(color)),
                "Cached/recycled rows retained an obsolete theme foreground."
            );
        }
    }

    private static void CachedWindowCoversFastScroll()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var list = new ListView<int>(
            Enumerable.Range(0, 10_000).ToArray(),
            value => new Text($"Cached {value}"),
            value => value.ToString(),
            40
        )
        {
            Height = 400,
            Overscan = 0,
            CacheExtent = 800,
            FillAvailableHeight = true,
        };
        using var host = new RenderHost(list, dispatcher, native);
        host.SetViewport(300, 400);
        host.RenderNow();
        var scroll = native.Nodes.Single(n => n.Value.Kind == 4).Key;
        foreach (float offset in new[] { 4000f, 8000f, 12000f, 20000f })
            host.DispatchInput(scroll, NativeEventKind.ScrollChanged, offset, "0:400");
        dispatcher.Drain();
        Check(
            native.Nodes.Values.Any(n => n.Text == "Cached 480")
                && native.Nodes.Values.Any(n => n.Text == "Cached 530"),
            "Fast scrolling must prepare two viewports ahead and behind the latest offset"
        );
        Check(
            native.Nodes.Count < 120,
            "Cache must remain bounded independently of 10,000-item count"
        );
        host.DispatchInput(scroll, NativeEventKind.ScrollChanged, 16000, "0:600");
        dispatcher.Drain();
        Check(
            native.Nodes.Values.Any(n => n.Text == "Cached 380")
                && native.Nodes.Values.Any(n => n.Text == "Cached 435"),
            "Direction reversal and viewport resize must prepare the new visible range plus cache"
        );
    }

    private sealed record Item(int Id, string Title);

    private static void UnchangedRowsSurviveSnapshots()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var items = Enumerable.Range(0, 100).Select(i => new Item(i, $"Content {i}")).ToArray();
        int built = 0;
        string clicked = "";
        var list = new ListView<Item>(
            items,
            item =>
            {
                built++;
                return new Button(item.Title, () => clicked = item.Title);
            },
            item => item.Id.ToString()
        );
        using var host = new RenderHost(list, dispatcher, native);
        host.SetViewport(300, 400);
        host.RenderNow();
        int baseline = built;
        uint id = native.Find("Content 0");
        list.SetItems(items.Select(item => item with { }).ToArray());
        dispatcher.Drain();
        Check(
            built == baseline,
            "An equal snapshot must not rebuild unchanged visible row content"
        );
        items[0] = new Item(0, "Updated content");
        list.SetItems(items);
        dispatcher.Drain();
        Check(
            built == baseline + 1 && native.Find("Updated content") == id,
            "Content diff must rebuild only the changed row and retain its native identity"
        );
        host.DispatchClick(id);
        Check(
            clicked == "Updated content",
            "Retained native identity must dispatch to current content"
        );
    }

    private static void InitiallyTallRowStartsAtTop()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var list = new ListView<int>([1], x => new Text("Tall"), x => x.ToString())
        {
            CacheExtent = 0,
            Height = 200,
        };
        using var host = new RenderHost(list, dispatcher, native);
        host.RenderNow();
        var observed = native.Nodes.Single(n => n.Value.LayoutRevision != 0);
        host.DispatchInput(
            observed.Key,
            NativeEventKind.LayoutMeasured,
            1000,
            $"{observed.Value.LayoutRevision}:300"
        );
        dispatcher.Drain();
        Check(
            list.Controller.Offset == 0,
            "First measurement must not move a tall initial row to its bottom"
        );
    }

    private static void AutomaticMeasurements()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var items = Enumerable.Range(0, 1000).ToArray();
        int built = 0;
        var list = new ListView<int>(
            items,
            x =>
            {
                built++;
                return new Text($"Auto {x}");
            },
            x => x.ToString()
        )
        {
            CacheExtent = 0,
            Height = 200,
        };
        using var host = new RenderHost(list, dispatcher, native);
        host.SetViewport(300, 200);
        host.RenderNow();
        uint Wrapper(int index) =>
            native.Nodes.Single(n => n.Value.Children.Contains(native.Find($"Auto {index}"))).Key;
        void Measure(int index, float height, float width = 300, uint? revision = null)
        {
            var id = Wrapper(index);
            host.DispatchInput(
                id,
                NativeEventKind.LayoutMeasured,
                height,
                $"{revision ?? native.Nodes[id].LayoutRevision}:{width}"
            );
            dispatcher.Drain();
        }
        list.ScrollToIndex(5);
        dispatcher.Drain();
        var retained = native.Find("Auto 5");
        var builders = built;
        Measure(4, 100);
        Check(
            list.Controller.Offset == 324 && native.Find("Auto 5") == retained && built == builders,
            "Measuring a preceding row must preserve anchor and row components"
        );
        Measure(4, 20);
        Check(list.Controller.Offset == 244, "A preceding row shrinking must adjust the anchor");
        Measure(5, 180);
        Check(list.Controller.Offset == 244, "Anchor row growth must retain its top position");
        Measure(4, 40, 240);
        Check(
            list.Controller.Offset == 264,
            "Width changes must invalidate cached heights and retain the anchor"
        );
        var measured = native.Nodes[Wrapper(4)].LayoutRevision;
        list.SetItems(items);
        dispatcher.Drain();
        Check(
            native.Nodes[Wrapper(4)].LayoutRevision == measured && list.Controller.Offset == 264,
            "Unchanged rows must not be measured again"
        );
        list.SetItems(new[] { -1 }.Concat(items).ToArray());
        dispatcher.Drain();
        Check(
            list.Controller.Offset == 320,
            "Prepend must retain measured heights for unchanged keys"
        );
        list.ScrollToEnd();
        dispatcher.Drain();
        var before = list.Controller.Offset;
        Measure(999, 120, 240);
        Check(
            list.Controller.Offset == before + 64,
            "Final row measurement must keep a requested end visible"
        );
        Check(native.Nodes.Count < 50, "Automatic heights must retain a bounded window");
    }

    private sealed record Note(int Id, string Text);

    private static void ReplacedContentIsMeasuredAgain()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var notes = Enumerable.Range(0, 1000).Select(i => new Note(i, "Short")).ToArray();
        var list = new ListView<Note>(
            notes,
            note => new Text($"{note.Id} {note.Text}"),
            note => note.Id.ToString()
        )
        {
            CacheExtent = 0,
            Height = 200,
        };
        using var host = new RenderHost(list, dispatcher, native);
        host.SetViewport(300, 200);
        host.RenderNow();
        list.ScrollToIndex(5);
        dispatcher.Drain();
        uint Wrapper(string text) =>
            native.Nodes.Single(n => n.Value.Children.Contains(native.Find(text))).Key;
        void Measure(uint id, uint revision, float height) =>
            host.DispatchInput(id, NativeEventKind.LayoutMeasured, height, $"{revision}:300");
        var row = Wrapper("4 Short");
        var revision = native.Nodes[row].LayoutRevision;
        Measure(row, revision, 100);
        dispatcher.Drain();
        Check(list.Controller.Offset == 324, "The row above the viewport must be measured");
        // The old content is measured once more while its replacement is on the way.
        list.SetItems([.. notes[..4], new(4, "Long"), .. notes[5..]]);
        Check(list.Controller.Offset == 280, "Replaced content must return to the estimate");
        Measure(row, revision, 300);
        dispatcher.Drain();
        Measure(row, revision, 300);
        dispatcher.Drain();
        Check(list.Controller.Offset == 280, "Measurements of replaced content must be ignored");
        row = Wrapper("4 Long");
        Measure(row, native.Nodes[row].LayoutRevision, 120);
        dispatcher.Drain();
        Check(list.Controller.Offset == 344, "The new content must be measured");
    }

    // Compares the incremental rows with a plain rebuild after random edits.
    private static void RowsMatchTheirSnapshot()
    {
        var random = new Random(97);
        var expected = new List<Note>();
        var heights = new Dictionary<Note, float>();
        int nextId = 0;
        Note Create() => new(nextId++, "");
        for (int i = 0; i < 40; i++)
            expected.Add(Create());
        static float Estimate(Note note) => 10 + note.Id % 7 + note.Text.Length;
        var rows = new ListRows<Note>(expected.ToArray(), n => $"n{n.Id}", Estimate, true);
        for (int pass = 0; pass < 2000; pass++)
        {
            int at = random.Next(expected.Count + 1);
            int size = random.Next(4);
            switch (random.Next(8))
            {
                case 0:
                    expected.AddRange(Enumerable.Range(0, size).Select(_ => Create()));
                    break;
                case 1:
                    expected.InsertRange(0, Enumerable.Range(0, size).Select(_ => Create()));
                    break;
                case 2:
                    expected.InsertRange(at, Enumerable.Range(0, size).Select(_ => Create()));
                    break;
                case 3:
                    expected.RemoveRange(at, Math.Min(size, expected.Count - at));
                    break;
                case 4 when at < expected.Count:
                    expected[at] = expected[at] with { Text = expected[at].Text + "x" };
                    break;
                case 5 when at < expected.Count:
                    var moved = expected[at];
                    expected.RemoveAt(at);
                    expected.Insert(random.Next(expected.Count + 1), moved);
                    break;
                case 6 when at < expected.Count:
                    heights[expected[at]] = 20 + random.Next(200);
                    rows.Measure(at, heights[expected[at]]);
                    break;
                case 7 when expected.Count > 1 && at + 1 < expected.Count:
                    // A duplicate key must be rejected without changing anything.
                    try
                    {
                        rows.Replace([.. expected, expected[at]]);
                        throw new Exception("Duplicate key accepted");
                    }
                    catch (ArgumentException) { }
                    break;
            }
            // Equal copies stand for a new immutable snapshot.
            var snapshot = expected.Select(n => pass % 3 == 0 ? n with { } : n);
            rows.Replace(
                (pass % 4) switch
                {
                    0 => snapshot.ToArray(),
                    1 => snapshot.ToList(),
                    2 => snapshot.ToImmutableList(),
                    _ => snapshot.ToList().AsReadOnly(),
                }
            );
            Check(rows.Count == expected.Count, "Row count differs");
            float top = 0;
            for (int i = 0; i < expected.Count; i++)
            {
                var note = expected[i];
                Check(rows.Item(i) == note && rows.Key(i) == $"n{note.Id}", "Row differs");
                Check(rows.Find($"n{note.Id}") == i, "Key points at another row");
                bool known = heights.TryGetValue(note, out float height);
                Check(rows.Measured(i) == (known ? height : null), "Measurement differs");
                Check(rows.Starts[i] == top, "Row top differs");
                top += known ? height : Estimate(note);
            }
            Check(rows.Starts[^1] == top && rows.Find("n-1") == -1, "List end differs");
            // A row that left the list and comes back is measured again.
            foreach (var gone in heights.Keys.Except(expected).ToArray())
                heights.Remove(gone);
        }
    }

    private static void AppendingDoesNotCopyTheList()
    {
        var source = Enumerable.Range(0, 10_000).Select(i => new Note(i, "")).ToList();
        var list = new ListView<Note>(source, n => new Text(n.Text), n => n.Id.ToString());
        void Append()
        {
            source.Add(new(source.Count, ""));
            list.SetItems(source);
        }
        for (int i = 0; i < 50; i++)
            Append();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            Append();
        long perRow = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;
        Check(perRow < 4096, $"Appending one row to 10,000 allocated {perRow} bytes");
    }

    private static void VariableExtents()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var list = new ListView<int>(
            Enumerable.Range(0, 1000).ToArray(),
            x => new Text(x.ToString()),
            x => x.ToString(),
            x => x % 2 == 0 ? 20 : 60
        )
        {
            CacheExtent = 0,
            Height = 200,
            Overscan = 2,
            KeepEndVisible = true,
        };
        using var host = new RenderHost(list, dispatcher, native);
        host.SetViewport(300, 200);
        host.RenderNow();
        list.ScrollToIndex(101);
        dispatcher.Drain();
        Check(list.Controller.Offset == 4020, "Variable extents must use prefix sums");
        list.ScrollToEnd();
        dispatcher.Drain();
        list.SetItems(Enumerable.Range(0, 1001).ToArray());
        dispatcher.Drain();
        Check(list.Controller.Offset == 39820, "Appending while at end must keep the end visible");
        list.ScrollToIndex(100);
        dispatcher.Drain();
        list.SetItems(Enumerable.Range(0, 1002).ToArray());
        dispatcher.Drain();
        Check(
            list.Controller.Offset == 4000,
            "Appending while reading earlier rows must not jump to end"
        );
    }

    // A native list reports where its user is while rows keep arriving. Every report here was sent
    // before the latest rows were committed, as it is on a phone at 100 messages per second.
    private static void ReadingPositionSurvivesArrivingRows()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        int count = 1000,
            first = 0;
        var list = new ListView<int>(
            Enumerable.Range(0, count).ToArray(),
            x => new Text(x.ToString()),
            x => x.ToString(),
            40
        )
        {
            CacheExtent = 0,
            Height = 200,
            KeepEndVisible = true,
            EndTolerance = 30,
        };
        using var host = new RenderHost(list, dispatcher, native);
        host.RenderNow();
        list.ScrollToEnd();
        dispatcher.Drain();
        var node = native.Nodes.Single(n => n.Value.Virtualized);
        (uint Revision, uint Jump, float Shift, float Tolerance, bool End) Sent()
        {
            var anchor = node.Value.ScrollAnchor;
            return (
                BitConverter.ToUInt32(node.Value.ScrollPosition),
                BitConverter.ToUInt32(anchor),
                BitConverter.ToSingle(anchor, 4),
                BitConverter.ToSingle(anchor, 8),
                anchor[12] == 1
            );
        }
        void Report(
            (uint Revision, uint Jump, float Shift, float Tolerance, bool End) at,
            float offset,
            bool following
        ) =>
            host.DispatchInput(
                node.Key,
                NativeEventKind.ScrollChanged,
                offset,
                FormattableString.Invariant(
                    $"{at.Revision}:200:{at.Jump}:{at.Shift}:{(following ? 1 : 0)}"
                )
            );
        void Arrive() => list.SetItems(Enumerable.Range(first, ++count - first).ToArray());

        var sent = Sent();
        Check(sent is { End: true, Tolerance: 30 }, "A jump to the end must reach the native list");
        Report(sent, 39_800, true);
        Arrive();
        dispatcher.Drain();
        Check(list.Controller.Offset == 39_840, "A list at its end must follow appended rows");
        Check(Sent().Jump == sent.Jump, "Following must not look like a new destination");

        // The user drags away; each report crosses another arriving row.
        float reading = 39_840;
        for (int i = 0; i < 20; i++)
        {
            sent = Sent();
            Arrive();
            reading -= 25;
            Report(sent, reading, false);
            dispatcher.Drain();
            Check(
                list.Controller.Offset == reading,
                "Arriving rows must not take the list away from its user"
            );
        }
        // Older rows are added above while a report is on its way.
        sent = Sent();
        first = -10;
        Arrive();
        Report(sent, reading, false);
        dispatcher.Drain();
        Check(
            list.Controller.Offset == reading + 400 && Sent().Shift == sent.Shift + 400,
            "A report from before a prepend must be moved with its rows"
        );
        // Back at the end: following resumes.
        sent = Sent();
        Report(sent, (count - first) * 40 - 200, true);
        Arrive();
        dispatcher.Drain();
        Check(
            list.Controller.Offset == (count - first) * 40 - 200,
            "Returning to the end must resume following"
        );
        // A position the application asks for wins over reports on their way.
        sent = Sent();
        list.ScrollToIndex(10);
        Report(sent, 5000, false);
        dispatcher.Drain();
        Check(
            list.Controller.Offset == 400
                && Sent() is { End: false } next
                && next.Jump != sent.Jump,
            "A report from before a jump must be ignored"
        );
    }

    private static void OffscreenSubscriptionsAreReleased()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var rowState = new State<int>(0);
        var list = new ListView<int>(
            Enumerable.Range(0, 1000).ToArray(),
            x => new Text(x == 0 ? $"Live {rowState.Value}" : $"Row {x}"),
            x => x.ToString(),
            40
        );
        using var host = new RenderHost(list, dispatcher, native);
        host.RenderNow();
        rowState.Value = 1;
        dispatcher.Drain();
        Check(
            native.Nodes.Values.Any(n => n.Text == "Live 1"),
            "Visible row state must still rebuild independently"
        );
        list.ScrollToIndex(500);
        dispatcher.Drain();
        var flushes = native.Flushes;
        rowState.Value = 2;
        dispatcher.Drain();
        Check(native.Flushes == flushes, "Offscreen row subscriptions must be released");
    }

    private static void BackendChangesReplaceNativeNodes()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var virtualized = new State<bool>(false);
        using var host = new RenderHost(
            new Factory(() =>
                new ScrollView(new VStack(new Text("Row"))) { Virtualized = virtualized.Value }
            ),
            dispatcher,
            native
        );
        host.RenderNow();
        var plain = native.Root;
        virtualized.Value = true;
        dispatcher.Drain();
        var collection = native.Root;
        Check(
            collection != plain
                && native.Nodes[collection].Virtualized
                && !native.Nodes.ContainsKey(plain),
            "Changing to a native collection must replace the underlying native class"
        );
        virtualized.Value = false;
        dispatcher.Drain();
        Check(
            native.Root != collection && !native.Nodes[native.Root].Virtualized,
            "Changing back to plain scrolling must replace the collection"
        );
    }

    private static void StaleScrollCallbackRejected()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var controller = new ScrollController();
        var callbacks = 0;
        using var host = new RenderHost(
            new Factory(() =>
                new ScrollView(new Container().Height(1000))
                {
                    Controller = controller,
                    OnScrolled = _ =>
                    {
                        callbacks++;
                        if (callbacks == 1)
                            controller.JumpTo(100);
                    },
                }
            ),
            dispatcher,
            native
        );
        host.RenderNow();
        var id = native.Root;
        host.DispatchInput(id, NativeEventKind.ScrollChanged, 20, "0:100");
        // The mounted tree still has revision zero until the queued render runs.
        host.DispatchInput(id, NativeEventKind.ScrollChanged, 30, "0:100");
        Check(
            callbacks == 1 && controller.Offset == 100,
            "A controller reset must reject stale callbacks before the next render"
        );
        dispatcher.Drain();
        host.DispatchInput(id, NativeEventKind.ScrollChanged, 100, "1:100");
        Check(callbacks == 2, "Reports for the current revision must still reach the callback");
    }

    private static void SharedControllerRejected()
    {
        var controller = new ScrollController();
        using var host = new RenderHost(
            new Factory(() =>
                new VStack(
                    new ScrollView(new Text("a")) { Controller = controller },
                    new ScrollView(new Text("b")) { Controller = controller }
                )
            ),
            new Dispatcher(),
            new NativeModel()
        );
        try
        {
            host.RenderNow();
            throw new Exception("Shared scroll controller accepted");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("only one")) { }
    }

    private static void Check(bool value, string message)
    {
        if (!value)
            throw new Exception(message);
    }
}
