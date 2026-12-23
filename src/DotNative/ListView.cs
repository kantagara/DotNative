namespace DotNative;

/// <summary>Windowed vertical list with native measurement, stable keys and scroll anchoring.</summary>
public class ListView<T> : Component
{
    // Published after the rows changed; the rows themselves are updated in place.
    private sealed class Version;

    private sealed class Row(T value, Func<T, Node> builder, uint revision) : Component
    {
        internal Element? Container;
        internal readonly T Value = value;

        // A changed item gets a new row. Its revision rejects measurements of the old content.
        internal readonly uint Revision = revision;
        internal float Extent;

        public override Element Build() => builder(Value);
    }

    private Dictionary<string, Row> _rows = new(StringComparer.Ordinal);
    private Dictionary<string, Row> _spareRows = new(StringComparer.Ordinal);
    private Element? _window;
    private int _first,
        _end;
    private Version? _rendered;
    private readonly State<Version> _version = new(new());
    private readonly ListRows<T> _source;
    private readonly Func<T, Node> _builder;
    private readonly bool _automatic;
    private uint _lastRevision;
    private float _measuredWidth;
    public ScrollController Controller { get; } = new();
    public float Height { get; init; } = 200;
    public int Overscan { get; init; } = 4;

    /// <summary>Extra logical pixels prepared on either side; null uses one viewport. Overscan adds rows beyond this cache.</summary>
    public float? CacheExtent { get; init; }

    /// <summary>Fill the parent's available height; Height supplies the initial viewport estimate.</summary>
    public bool FillAvailableHeight { get; init; }

    /// <summary>
    /// Follow appended rows while the list is at its end. A user who scrolls away keeps the
    /// reading position, also while rows keep arriving.
    /// </summary>
    public bool KeepEndVisible { get; init; }

    /// <summary>Logical pixels from the end that still count as being at the end. Default 1.</summary>
    public float EndTolerance { get; init; } = 1;
    public NestedScrollMode NestedScrolling { get; init; } = NestedScrollMode.Contain;

    /// <summary>Pull-to-refresh; the native indicator stays until the task completes.</summary>
    public Func<Task>? OnRefresh { get; init; }

    /// <summary>Automatically measures native row heights; unseen rows initially estimate 56 logical pixels.</summary>
    public ListView(IReadOnlyList<T> items, Func<T, Node> item, Func<T, string> key)
        : this(items, item, key, _ => 56, automatic: true) { }

    public ListView(
        IReadOnlyList<T> items,
        Func<T, Node> item,
        Func<T, string> key,
        float itemExtent
    )
        : this(items, item, key, _ => itemExtent) { }

    public ListView(
        IReadOnlyList<T> items,
        Func<T, Node> item,
        Func<T, string> key,
        Func<T, float> itemExtent
    )
        : this(items, item, key, itemExtent, automatic: false) { }

    private ListView(
        IReadOnlyList<T> items,
        Func<T, Node> item,
        Func<T, string> key,
        Func<T, float> itemExtent,
        bool automatic
    )
    {
        _builder = item ?? throw new ArgumentNullException(nameof(item));
        _automatic = automatic;
        _source = new(
            items,
            key ?? throw new ArgumentNullException(nameof(key)),
            itemExtent ?? throw new ArgumentNullException(nameof(itemExtent)),
            automatic
        );
    }

    /// <summary>Replace the snapshot on the UI thread, retaining the first visible item's key and offset where possible.</summary>
    public void SetItems(IReadOnlyList<T> items) => Change(() => _source.Replace(items), false);

    // Changes the rows and keeps the end, or the first visible row, where the user sees it.
    private void Change(Action change, bool measurement)
    {
        Controller.VerifyCanChange();
        var starts = _source.Starts;
        var offset = Controller.Offset;
        var viewport = Viewport;
        bool atEnd =
            (KeepEndVisible || (measurement && starts[^1] > viewport)) && AtEnd(offset, viewport);
        int anchor = starts.IndexAt(offset);
        float start = starts[anchor],
            shift = 0;
        var key = _source.Count > 0 ? _source.Key(anchor) : null;
        change();
        _version.Value = new();
        int index = key is null ? -1 : _source.Find(key);
        if (index >= 0)
        {
            shift = starts[index] - start;
            offset = starts[index] + Math.Min(offset - start, starts[index + 1] - starts[index]);
        }
        var maximum = Math.Max(0, starts[^1] - viewport);
        Controller.Correct(
            atEnd ? maximum : Math.Clamp(offset, 0, maximum),
            shift,
            pinned: atEnd && measurement
        );
    }

    // A native list knows whether its user is at the end; the estimate covers the time before
    // its first report and desktop lists.
    private bool AtEnd(float offset, float viewport) =>
        Controller.Following
        ?? offset
            >= Math.Max(0, _source.Starts[^1] - viewport) - (KeepEndVisible ? EndTolerance : 1);

    private void Measure(Row row, string key, float height, float width)
    {
        if (!float.IsFinite(height) || height < 0 || width <= 0)
            return;
        // The row left the window, or its item was replaced after this measurement.
        if (!_rows.TryGetValue(key, out var current) || !ReferenceEquals(current, row))
            return;
        int index = _source.Find(key);
        if (index < 0 || !EqualityComparer<T>.Default.Equals(_source.Item(index), row.Value))
            return;
        height = Math.Max(1, height);
        // A new available width changes wrapping even for rows outside the window.
        bool widthChanged = _measuredWidth > 0 && Math.Abs(width - _measuredWidth) > 0.5f;
        if (widthChanged)
            Change(() => _source.Remeasure(index, height), true);
        else if (_source.Measured(index) is { } known && Math.Abs(known - height) < 0.1f)
            return;
        else
            Change(() => _source.Measure(index, height), true);
        _measuredWidth = width;
    }

    public void ScrollToIndex(int index)
    {
        if ((uint)index >= (uint)_source.Count)
            throw new ArgumentOutOfRangeException(nameof(index));
        var starts = _source.Starts;
        Controller.JumpTo(Math.Min(starts[index], Math.Max(0, starts[^1] - Viewport)));
    }

    public void ScrollToEnd() => Controller.JumpToEnd(Math.Max(0, _source.Starts[^1] - Viewport));

    private float Viewport => Controller.ViewportExtent > 0 ? Controller.ViewportExtent : Height;

    // The first screen must not wait for rows that nobody sees yet. They follow as soon as the
    // native list has reported its size. The quarter covers rows shorter than the estimate.
    private float PreparedExtent(float viewport)
    {
        var cache = CacheExtent ?? viewport;
        return Controller.ViewportExtent > 0 ? cache : Math.Min(cache, viewport / 4);
    }

    public override Element Build(BuildContext context)
    {
        if (!float.IsFinite(Height) || Height <= 0 || Overscan < 0 || Overscan > 100)
            throw new ArgumentOutOfRangeException(nameof(Height));
        if (
            CacheExtent is { } requestedCache
            && (!float.IsFinite(requestedCache) || requestedCache < 0)
        )
            throw new ArgumentOutOfRangeException(nameof(CacheExtent));
        if (!float.IsFinite(EndTolerance) || EndTolerance < 0)
            throw new ArgumentOutOfRangeException(nameof(EndTolerance));
        Controller.EndTolerance = KeepEndVisible ? EndTolerance : -1;
        var version = _version.Value;
        var starts = _source.Starts;
        var viewport = Viewport;
        var cache = PreparedExtent(viewport);
        var offset = Math.Clamp(Controller.Offset, 0, Math.Max(0, starts[^1] - viewport));
        int first = Math.Max(0, starts.IndexAt(Math.Max(0, offset - cache)) - Overscan);
        int end = Math.Min(_source.Count, starts.IndexAt(offset + viewport + cache) + 1 + Overscan);
        // Controller reads above remain tracked. Returning the same description
        // lets the resolver retain every clean row while still visiting dirty
        // reactive descendants and the controller's current native request.
        if (
            ReferenceEquals(version, _rendered)
            && first == _first
            && end == _end
            && _window is not null
        )
            return _window;
        var children = new List<Element> { new VStack().Height(starts[first]).WithKey("before") };
        var rows = _spareRows;
        rows.Clear();
        for (int i = first; i < end; i++)
        {
            var key = _source.Key(i);
            var item = _source.Item(i);
            var row =
                _rows.TryGetValue(key, out var previous)
                && EqualityComparer<T>.Default.Equals(item, previous.Value)
                    ? previous
                    : new Row(item, _builder, checked(++_lastRevision));
            rows.Add(key, row);
            var extent = starts[i + 1] - starts[i];
            if (row.Container is null || (!_automatic && row.Extent != extent))
            {
                row.Container = _automatic
                    ? new MeasuredItem(
                        row,
                        row.Revision,
                        (height, width) => Measure(row, key, height, width)
                    )
                        .MinHeight(1)
                        .WithKey("row:" + key)
                    : new VStack(row).Height(extent).ClipToBounds(true).WithKey("row:" + key);
                row.Extent = extent;
            }
            children.Add(row.Container);
        }
        _spareRows = _rows;
        _rows = rows;
        // Do not keep departed row descriptions (or their captured models)
        // alive in the spare dictionary between frames.
        _spareRows.Clear();
        _rendered = version;
        _first = first;
        _end = end;
        children.Add(new VStack().Height(starts[^1] - starts[end]).WithKey("after"));
        var scroll = new ScrollView(new VStack(children.ToArray()))
        {
            Virtualized = true,
            Controller = Controller,
            NestedScrolling = NestedScrolling,
            OnRefresh = OnRefresh,
        };
        return _window = FillAvailableHeight
            ? scroll.Grow().Shrink().FlexBasis(0).MinHeight(0)
            : scroll.Height(Height);
    }
}
