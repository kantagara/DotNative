using System.Runtime.InteropServices;

namespace DotNative;

/// <summary>
/// The items, keys and heights of a <see cref="ListView{T}"/>. Replacing the items finds the one
/// range that changed, so appending to a list of any length allocates only for the new rows.
/// Owned by the list on the UI thread and changed only outside Build.
/// </summary>
internal sealed class ListRows<T>
{
    private static readonly EqualityComparer<T> Same = EqualityComparer<T>.Default;
    private readonly Func<T, string> _key;
    private readonly Func<T, float> _extent;
    private readonly bool _automatic;
    private readonly List<T> _items = [];
    private readonly List<string> _keys = [];
    private readonly List<bool> _measured = [];

    // Position = index + _origin. Moving the origin lets rows be added at the front without
    // visiting the rows behind them.
    private readonly Dictionary<string, int> _positions = new(StringComparer.Ordinal);
    private int _origin;

    public RowExtentIndex Starts { get; } = new([]);
    public int Count => _items.Count;

    /// <param name="automatic">Heights are measured; <paramref name="extent"/> is an estimate.</param>
    public ListRows(
        IReadOnlyList<T> items,
        Func<T, string> key,
        Func<T, float> extent,
        bool automatic
    )
    {
        _key = key;
        _extent = extent;
        _automatic = automatic;
        Replace(items);
    }

    public T Item(int index) => _items[index];

    public string Key(int index) => _keys[index];

    public int Find(string key) =>
        _positions.TryGetValue(key, out int position) ? position - _origin : -1;

    /// <summary>The measured height, or null while the row has only an estimate.</summary>
    public float? Measured(int index) => _measured[index] ? Starts.Height(index) : null;

    public void Measure(int index, float height)
    {
        Starts.Update(index, height);
        _measured[index] = true;
    }

    /// <summary>Forgets every height but one; a new width wraps all rows differently.</summary>
    public void Remeasure(int index, float height)
    {
        var heights = new float[Count];
        for (int i = 0; i < heights.Length; i++)
            heights[i] = i == index ? height : _extent(_items[i]);
        Starts.Splice(0, heights.Length, heights);
        CollectionsMarshal.AsSpan(_measured).Clear();
        _measured[index] = true;
    }

    /// <summary>Takes a snapshot of the items. An invalid key or height leaves the rows unchanged.</summary>
    public void Replace(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var change = FindChange(items);
        var rows = ReadRows(items, change);
        var resized = _automatic ? [] : ReadResizedRows(items, change);
        // Nothing has changed until here, and nothing after this line can fail.
        Starts.Splice(
            change.Head,
            change.Removed,
            rows.Heights,
            CollectionsMarshal.AsSpan(resized)
        );
        MovePositions(change, rows.Keys);
        Splice(_items, change, rows.Items);
        Splice(_keys, change, rows.Keys);
        Splice(_measured, change, rows.Measured);
        if (!typeof(T).IsValueType)
            AdoptEqualItems(items);
    }

    /// <summary>The rows [Head, Head + Removed) make way for Added new ones.</summary>
    private readonly record struct Change(int Head, int Removed, int Added);

    private readonly record struct NewRows(
        T[] Items,
        string[] Keys,
        float[] Heights,
        bool[] Measured
    );

    private Change FindChange(IReadOnlyList<T> items)
    {
        int shorter = Math.Min(items.Count, Count);
        int head = SameAtStart(items);
        int tail = 0;
        while (tail < shorter - head && Unchanged(Count - 1 - tail, items[items.Count - 1 - tail]))
            tail++;
        return new(head, Count - head - tail, items.Count - head - tail);
    }

    private int SameAtStart(IReadOnlyList<T> items)
    {
        var rows = CollectionsMarshal.AsSpan(_items);
        var added = Contents(items);
        int same = 0;
        if (!typeof(T).IsValueType)
        {
            // Nearly every row of a long list is the same object as before.
            int known = Math.Min(rows.Length, added.Length);
            while (same < known && ReferenceEquals(rows[same], added[same]))
                same++;
        }
        int shorter = Math.Min(items.Count, Count);
        while (same < shorter && Unchanged(same, items[same]))
            same++;
        return same;
    }

    // The memory behind a list or an array, read without an interface call for each item.
    // Empty for any other collection.
    private static ReadOnlySpan<T> Contents(IReadOnlyList<T> items) =>
        items switch
        {
            List<T> list => CollectionsMarshal.AsSpan(list),
            T[] array => array,
            _ => [],
        };

    private NewRows ReadRows(IReadOnlyList<T> items, Change change)
    {
        int added = change.Added;
        var rows = new NewRows(new T[added], new string[added], new float[added], new bool[added]);
        var unique = added > 1 ? new HashSet<string>(added, StringComparer.Ordinal) : null;
        for (int i = 0; i < added; i++)
        {
            var item = items[change.Head + i];
            var key = _key(item);
            if (string.IsNullOrEmpty(key) || unique?.Add(key) == false || IsKept(key, change))
                throw new ArgumentException("ListView keys must be nonempty and unique.");
            int previous = Find(key);
            // Keep measurements only for unchanged items. Updated content is measured again.
            bool measured =
                _automatic
                && previous >= 0
                && _measured[previous]
                && Same.Equals(_items[previous], item);
            rows.Items[i] = item;
            rows.Keys[i] = key;
            rows.Measured[i] = measured;
            rows.Heights[i] = measured ? Starts.Height(previous) : _extent(item);
        }
        return rows;
    }

    // The rows outside the changed range that have another height now, by their new index.
    // A height function may depend on more than the item, such as an expanded state.
    private List<(int Index, float Height)> ReadResizedRows(IReadOnlyList<T> items, Change change)
    {
        var resized = new List<(int, float)>();
        for (int i = 0; i < items.Count; i++)
        {
            if (i == change.Head)
                i += change.Added;
            if (i == items.Count)
                break;
            int previous = i < change.Head ? i : i - change.Added + change.Removed;
            float height = _extent(items[i]);
            if (height != Starts.Height(previous))
                resized.Add((i, height));
        }
        return resized;
    }

    // Whether a row outside the changed range already has this key.
    private bool IsKept(string key, Change change)
    {
        int index = Find(key);
        return index >= 0 && (index < change.Head || index >= change.Head + change.Removed);
    }

    private void MovePositions(Change change, string[] added)
    {
        int behind = change.Head + change.Removed;
        for (int i = change.Head; i < behind; i++)
            _positions.Remove(_keys[i]);
        // Rows behind the change moved. Renumber whichever side of it is shorter.
        int moved = change.Added - change.Removed;
        if (change.Head < Count - behind)
        {
            _origin -= moved;
            for (int i = 0; i < change.Head; i++)
                _positions[_keys[i]] = i + _origin;
        }
        else if (moved != 0)
            for (int i = behind; i < Count; i++)
                _positions[_keys[i]] = i + moved + _origin;
        // The first page or a new snapshot at once, with room so that the next append does not
        // copy it. Appends grow the dictionary themselves.
        if (added.Length > _positions.Count)
            _positions.EnsureCapacity(_positions.Count + added.Length + added.Length / 4);
        for (int i = 0; i < added.Length; i++)
            _positions.Add(added[i], change.Head + i + _origin);
    }

    // Equal items can be new objects. Do not keep the previous snapshot alive.
    private void AdoptEqualItems(IReadOnlyList<T> items)
    {
        var rows = CollectionsMarshal.AsSpan(_items);
        var added = Contents(items);
        for (int i = 0; i < rows.Length; i++)
        {
            var item = added.IsEmpty ? items[i] : added[i];
            if (!ReferenceEquals(rows[i], item))
                rows[i] = item;
        }
    }

    private bool Unchanged(int index, T item)
    {
        if (!typeof(T).IsValueType && ReferenceEquals(_items[index], item))
            return true;
        // Equality may ignore the identity that the key describes.
        return Same.Equals(_items[index], item)
            && string.Equals(_keys[index], _key(item), StringComparison.Ordinal);
    }

    private static void Splice<TValue>(List<TValue> list, Change change, TValue[] added)
    {
        int replaced = Math.Min(change.Removed, added.Length);
        int next = change.Head + replaced;
        for (int i = 0; i < replaced; i++)
            list[change.Head + i] = added[i];
        if (change.Removed > replaced)
            list.RemoveRange(next, change.Removed - replaced);
        else if (added.Length > replaced)
            CollectionExtensions.InsertRange(list, next, added.AsSpan(replaced));
    }
}
