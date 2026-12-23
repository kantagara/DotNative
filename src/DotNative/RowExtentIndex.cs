namespace DotNative;

// Fenwick sums use doubles so distant fractional rows do not lose their extent.
// Mutation is owned by ListView on the UI thread, outside Build.
internal sealed class RowExtentIndex
{
    private const double MaximumExtent = 16_000_000;

    // Both arrays keep spare capacity, so appending a row does not copy the collection.
    private float[] _heights;
    private double[] _tree;
    private int _count;
    public int Length => _count + 1;
    public float this[Index index] => Prefix(index.GetOffset(Length));
    public float this[int index] => Prefix(index);

    public RowExtentIndex(float[] heights)
    {
        _heights = [];
        _tree = new double[1];
        Splice(0, 0, heights);
    }

    public float Height(int index) =>
        (uint)index < (uint)_count
            ? _heights[index]
            : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>
    /// Replaces a range of rows and gives other rows a new height, by their index after the
    /// replacement. Invalid heights or a too long result leave the index unchanged.
    /// </summary>
    public void Splice(
        int index,
        int removed,
        ReadOnlySpan<float> added,
        ReadOnlySpan<(int Index, float Height)> resized = default
    )
    {
        if (index < 0 || removed < 0 || index > _count - removed)
            throw new ArgumentOutOfRangeException(nameof(index));
        RequireExtent(ExtentAfter(index, removed, added, resized), nameof(added));
        MoveRows(index, removed, added);
        foreach (var (row, height) in resized)
            Resize(row, height);
        // Entries before the change cover only rows before it.
        for (int i = index + 1; i <= _count; i++)
        {
            double sum = _heights[i - 1];
            for (int child = i - 1; child > i - (i & -i); child -= child & -child)
                sum += _tree[child];
            _tree[i] = sum;
        }
    }

    // Validates every new height. Only the final sum counts: rows may grow while others shrink.
    private double ExtentAfter(
        int index,
        int removed,
        ReadOnlySpan<float> added,
        ReadOnlySpan<(int Index, float Height)> resized
    )
    {
        double total = Sum(_count);
        for (int i = index; i < index + removed; i++)
            total -= _heights[i];
        foreach (float height in added)
        {
            Validate(height);
            total += height;
        }
        foreach (var (row, height) in resized)
        {
            Validate(height);
            total += (double)height - _heights[row < index ? row : row - added.Length + removed];
        }
        return total;
    }

    private void MoveRows(int index, int removed, ReadOnlySpan<float> added)
    {
        int count = _count - removed + added.Length,
            tail = _count - index - removed;
        if (count > _heights.Length)
        {
            int capacity = Math.Max(count, _count + _count / 4);
            Array.Resize(ref _heights, capacity);
            Array.Resize(ref _tree, capacity + 1);
        }
        Array.Copy(_heights, index + removed, _heights, index + added.Length, tail);
        added.CopyTo(_heights.AsSpan(index));
        _count = count;
    }

    private void Resize(int index, float height)
    {
        double delta = (double)height - _heights[index];
        _heights[index] = height;
        for (int i = index + 1; i <= _count; i += i & -i)
            _tree[i] += delta;
    }

    private static void RequireExtent(double total, string argument)
    {
        if (total > MaximumExtent)
            throw new ArgumentOutOfRangeException(
                argument,
                "List exceeds the supported scroll extent."
            );
    }

    private static void Validate(float height)
    {
        if (!float.IsFinite(height) || height < 1)
            throw new ArgumentOutOfRangeException(
                nameof(height),
                "Row extent must be finite and at least one logical pixel."
            );
    }

    private double Sum(int count)
    {
        double result = 0;
        for (int i = count; i > 0; i -= i & -i)
            result += _tree[i];
        return result;
    }

    private float Prefix(int count)
    {
        if ((uint)count > (uint)_count)
            throw new ArgumentOutOfRangeException(nameof(count));
        return (float)Sum(count);
    }

    public void Update(int index, float height)
    {
        if ((uint)index >= (uint)_count)
            throw new ArgumentOutOfRangeException(nameof(index));
        Validate(height);
        RequireExtent(Sum(_count) - _heights[index] + height, nameof(height));
        Resize(index, height);
    }

    public int IndexAt(float offset)
    {
        int index = 0;
        double sum = 0;
        // Binary lifting finds the last prefix at or before offset in O(log n).
        int bit = 1;
        while (bit <= _count / 2)
            bit <<= 1;
        for (; bit > 0; bit >>= 1)
        {
            int next = index + bit;
            if (next <= _count && (float)(sum + _tree[next]) <= offset)
            {
                index = next;
                sum += _tree[next];
            }
        }
        return Math.Clamp(index, 0, Math.Max(0, _count - 1));
    }
}
