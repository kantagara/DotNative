using DotNative;

/// <summary>Replacing the rows of a list either takes the whole snapshot or changes nothing.</summary>
internal static class ListRowsTests
{
    private sealed record Row(string Key, float Height);

    // The supported extent is 16 million logical pixels.
    private const float Million = 1_000_000;

    public static void Run()
    {
        ChangedHeightsMatchTheSnapshot();
        RejectedHeightsChangeNothing();
        FailingHeightFunctionChangesNothing();
        OnlyTheFinalExtentIsLimited();
        RejectedSnapshotLeavesTheListUsable();
    }

    private static void ChangedHeightsMatchTheSnapshot()
    {
        var random = new Random(31);
        var heights = new Dictionary<string, float>();
        var expected = new List<Row>();
        var rows = Fixed([], row => heights[row.Key]);
        for (int pass = 0; pass < 1000; pass++)
        {
            int at = random.Next(expected.Count + 1);
            expected.RemoveRange(at, Math.Min(random.Next(4), expected.Count - at));
            for (int added = random.Next(4); added > 0; added--)
            {
                var row = new Row($"{pass}-{added}", 0);
                heights[row.Key] = 1 + random.Next(100);
                expected.Insert(at, row);
            }
            foreach (var row in expected.Where(_ => random.Next(5) == 0))
                heights[row.Key] = 1 + random.Next(100);
            rows.Replace(expected);
            RequireRows(rows, expected.Select(row => (row.Key, heights[row.Key])).ToArray());
        }
    }

    private static void RejectedHeightsChangeNothing()
    {
        Row a = new("a", 10),
            b = new("b", 20),
            c = new("c", 30);
        foreach (float invalid in new[] { 0, -1, float.NaN, float.PositiveInfinity, 17 * Million })
        {
            var broken = new Row("new", invalid);
            RejectedByFixedHeights([a, b, c], [a, b, c, broken]);
            RejectedByFixedHeights([a, b, c], [broken, a, b, c]);
            // The height of a row that stays, next to a valid new one.
            var heights = new Dictionary<string, float> { ["a"] = 10, ["b"] = 20 };
            var rows = Fixed([a, b], row => heights.GetValueOrDefault(row.Key, row.Height));
            heights["a"] = invalid;
            Rejected<ArgumentOutOfRangeException>(rows, [a, b, c]);
            RequireRows(rows, ("a", 10), ("b", 20));
        }
    }

    private static void RejectedByFixedHeights(Row[] before, Row[] after)
    {
        var rows = Fixed(before);
        Rejected<ArgumentOutOfRangeException>(rows, after);
        RequireRows(rows, before.Select(row => (row.Key, row.Height)).ToArray());
    }

    private static void FailingHeightFunctionChangesNothing()
    {
        bool fail = false;
        Row a = new("a", 10),
            b = new("b", 20),
            c = new("c", 30);
        var rows = Fixed(
            [a, b],
            row => fail && row.Key == "b" ? throw new InvalidOperationException() : row.Height
        );
        fail = true;
        Rejected<InvalidOperationException>(rows, [a, b, c]);
        RequireRows(rows, ("a", 10), ("b", 20));
    }

    private static void OnlyTheFinalExtentIsLimited()
    {
        var heights = new Dictionary<string, float> { ["a"] = 10 * Million };
        Row a = new("a", 0),
            b = new("b", 0),
            c = new("c", 0);
        var rows = Fixed([a], row => heights[row.Key]);
        // 10 to 13 million: adding the new row before the old one shrinks would pass 16 million.
        heights["a"] = 5 * Million;
        heights["b"] = 8 * Million;
        rows.Replace([a, b]);
        RequireRows(rows, ("a", 5 * Million), ("b", 8 * Million));
        // Two rows change in opposite directions; the first one alone would pass the limit.
        heights["a"] = 12 * Million;
        heights["b"] = 1 * Million;
        rows.Replace([a, b]);
        RequireRows(rows, ("a", 12 * Million), ("b", 1 * Million));
        // Exactly the limit is allowed and one pixel more is not.
        heights["c"] = 3 * Million;
        rows.Replace([a, b, c]);
        heights["c"]++;
        Rejected<ArgumentOutOfRangeException>(rows, [a, b, c]);
        RequireRows(rows, ("a", 12 * Million), ("b", 1 * Million), ("c", 3 * Million));
    }

    private static void RejectedSnapshotLeavesTheListUsable()
    {
        Row a = new("a", 40),
            b = new("b", 40);
        var list = new ListView<Row>([a], row => new Text(row.Key), row => row.Key, r => r.Height)
        {
            Height = 100,
        };
        var native = new NativeModel();
        using var host = new RenderHost(list, new Dispatcher(), native);
        host.SetViewport(200, 100);
        host.RenderNow();
        try
        {
            list.SetItems([a, new("broken", 0)]);
            throw new Exception("Invalid height accepted");
        }
        catch (ArgumentOutOfRangeException) { }
        host.RenderNow();
        Require(native.Find("a") != 0, "Row disappeared");
        Require(
            native.Nodes.Values.All(node => node.Text != "broken"),
            "Rejected row is on screen"
        );
        list.SetItems([a, b]);
        host.RenderNow();
        Require(native.Find("b") != 0, "List does not accept rows after a rejected snapshot");
    }

    private static ListRows<Row> Fixed(Row[] rows, Func<Row, float>? height = null) =>
        new(rows, row => row.Key, height ?? (row => row.Height), automatic: false);

    private static void Rejected<TError>(ListRows<Row> rows, Row[] snapshot)
        where TError : Exception
    {
        try
        {
            rows.Replace(snapshot);
        }
        catch (TError)
        {
            return;
        }
        throw new Exception("Invalid snapshot accepted");
    }

    private static void RequireRows(
        ListRows<Row> rows,
        params (string Key, float Height)[] expected
    )
    {
        Require(rows.Count == expected.Length, "Row count differs");
        Require(rows.Starts.Length == expected.Length + 1, "Number of row tops differs");
        float top = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            Require(
                rows.Item(i).Key == expected[i].Key && rows.Key(i) == expected[i].Key,
                "Row differs"
            );
            Require(rows.Find(expected[i].Key) == i, "Key points at another row");
            Require(rows.Starts[i] == top, "Row top differs");
            top += expected[i].Height;
        }
        Require(rows.Starts[^1] == top, "List end differs");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
