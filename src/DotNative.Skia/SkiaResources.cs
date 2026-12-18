using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SkiaSharp;

namespace DotNative.Skia;

// Session-owned decoded resources. Content keys survive protocol-buffer lifetimes.
// Every flush re-reads the whole scene, so each resource the committed scene uses is
// touched once per generation. Entries not touched by the current or the previous
// generation (the scene still on screen if this flush fails) are evicted LRU-first
// when the budget is reached, so long-running image feeds never fault the renderer.
internal sealed unsafe class SkiaResources : IDisposable
{
    private sealed class Entry(IDisposable value, long size, long used)
    {
        internal IDisposable Value { get; } = value;
        internal long Size { get; } = size;
        internal long Used { get; set; } = used;
    }

    private const long DefaultBudget = 128 * 1024 * 1024;
    private const int DefaultMaxEntries = 1024;
    private readonly Dictionary<string, Entry> _entries = [];

    // Resources referenced by scene nodes reused from an earlier flush are
    // touched through their value instead of re-hashing their encoded bytes.
    private readonly Dictionary<IDisposable, Entry> _byValue = new(
        ReferenceEqualityComparer.Instance
    );

    // SHA-256 content keys memoized by buffer address and length. A full CRC32C
    // (hardware accelerated, ~10x cheaper than SHA-256) guards against a freed
    // native buffer's address being reused for different bytes.
    private const int MaxDigests = 4096;
    private readonly Dictionary<(nint Address, int Length), (uint Crc, string Key)> _digests = [];
    private readonly long _budget;
    private readonly int _maxEntries;

    // Preserve a small warm cache for back navigation even when the next screen
    // loads no resources. Visible images still have the full session budget.
    private const long WarmImageBudget = 16 * 1024 * 1024;
    private long _imageBytes,
        _liveImageBytes;
    private long _bytes,
        _generation;

    internal SkiaResources(long budget = DefaultBudget, int maxEntries = DefaultMaxEntries)
    {
        _budget = budget;
        _maxEntries = maxEntries;
    }

    internal long Bytes => _bytes;
    internal int Count => _entries.Count;

    /// <summary>Called once at the start of every scene flush.</summary>
    internal void BeginGeneration()
    {
        _generation++;
        _liveImageBytes = 0;
    }

    // Only the renderer can retire the previous scene, after successful replacement.
    internal void CommitGeneration()
    {
        long limit = Math.Min(WarmImageBudget, _budget / 8);
        if (_imageBytes - _liveImageBytes <= limit)
            return;
        var stale = _entries
            .Where(pair => pair.Value.Value is SKImage && pair.Value.Used != _generation)
            .OrderBy(pair => pair.Value.Used)
            .ToArray();
        foreach (var (key, entry) in stale)
        {
            Remove(key, entry);
            if (_imageBytes - _liveImageBytes <= limit)
                break;
        }
    }

    internal SKTypeface Font(string family, int weight, bool italic, ReadOnlySpan<byte> data)
    {
        var key = data.IsEmpty ? $"family:{family}:{weight}:{italic}" : ContentKey("font:", data);
        if (Lookup(key) is SKTypeface cached)
            return cached;
        SKTypeface? face;
        if (data.IsEmpty)
            face = SKTypeface.FromFamilyName(
                string.IsNullOrEmpty(family) ? "Arial" : family,
                new SKFontStyle(
                    weight,
                    5,
                    italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright
                )
            );
        else
        {
            using var encoded = SKData.CreateCopy(data);
            face = SKTypeface.FromData(encoded);
        }
        if (face is null)
            throw new InvalidDataException("Unable to decode font.");
        Add(key, face, data.Length);
        return face;
    }

    internal SKImage? Image(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return null;
        var key = ContentKey("image:", data);
        if (Lookup(key) is SKImage cached)
            return cached;
        using var encoded = SKData.CreateCopy(data);
        using var codec =
            SKCodec.Create(encoded) ?? throw new InvalidDataException("Invalid encoded image.");
        var info = codec.Info;
        var size = checked((long)info.Width * info.Height * 4);
        if (info.Width <= 0 || info.Height <= 0 || size > _budget)
            throw new InvalidDataException("Image exceeds the decoded resource budget.");
        // Decode now: malformed resources fail during scene construction, not halfway through drawing.
        using var bitmap =
            SKBitmap.Decode(data) ?? throw new InvalidDataException("Image decode failed.");
        // This decoder owns the pixels exclusively. Skia can share immutable pixels.
        bitmap.SetImmutable();
        var image = SKImage.FromBitmap(bitmap);
        Add(key, image, size);
        return image;
    }

    /// <summary>Marks a resource held by a reused scene node as used by this generation.</summary>
    internal void Touch(IDisposable? value)
    {
        if (value is not null && _byValue.TryGetValue(value, out var entry))
            MarkUsed(entry);
    }

    private void MarkUsed(Entry entry)
    {
        if (entry.Used == _generation)
            return;
        entry.Used = _generation;
        if (entry.Value is SKImage)
            _liveImageBytes += entry.Size;
    }

    private string ContentKey(string prefix, ReadOnlySpan<byte> data)
    {
        nint address = (nint)Unsafe.AsPointer(ref MemoryMarshal.GetReference(data));
        uint crc = Crc32C(data);
        if (
            _digests.TryGetValue((address, data.Length), out var known)
            && known.Crc == crc
            && known.Key.StartsWith(prefix, StringComparison.Ordinal)
        )
            return known.Key;
        var key = prefix + Convert.ToHexString(SHA256.HashData(data));
        if (_digests.Count >= MaxDigests)
            _digests.Clear();
        _digests[(address, data.Length)] = (crc, key);
        return key;
    }

    private static uint Crc32C(ReadOnlySpan<byte> data)
    {
        uint crc = ~0u;
        var words = MemoryMarshal.Cast<byte, ulong>(data);
        foreach (var word in words)
            crc = BitOperations.Crc32C(crc, word);
        foreach (var value in data[(words.Length * sizeof(ulong))..])
            crc = BitOperations.Crc32C(crc, value);
        return ~crc;
    }

    private IDisposable? Lookup(string key)
    {
        if (!_entries.TryGetValue(key, out var entry))
            return null;
        MarkUsed(entry);
        return entry.Value;
    }

    private void Add(string key, IDisposable value, long size)
    {
        try
        {
            MakeRoom(size);
        }
        catch
        {
            value.Dispose();
            throw;
        }
        var entry = new Entry(value, size, _generation);
        _entries.Add(key, entry);
        _byValue[value] = entry;
        _bytes += size;
        if (value is SKImage)
        {
            _imageBytes += size;
            _liveImageBytes += size;
        }
    }

    private void MakeRoom(long size)
    {
        if (_entries.Count < _maxEntries && _bytes + size <= _budget)
            return;
        // Only resources unused by the current and previous scenes may be released.
        var candidates = _entries
            .Where(e => e.Value.Used < _generation - 1)
            .OrderBy(e => e.Value.Used)
            .ToList();
        foreach (var (key, entry) in candidates)
        {
            if (_entries.Count < _maxEntries && _bytes + size <= _budget)
                return;
            Remove(key, entry);
        }
        // The live scenes alone exceed the budget. Allow a bounded overrun instead of
        // faulting; it is reclaimed as soon as those scenes stop using the resources.
        if (_entries.Count >= _maxEntries * 2 || _bytes + size > _budget * 2)
            throw new InvalidOperationException(
                "Skia resources in use by the visible scene exceed twice the session budget."
            );
    }

    private void Remove(string key, Entry entry)
    {
        _entries.Remove(key);
        _byValue.Remove(entry.Value);
        _bytes -= entry.Size;
        if (entry.Value is SKImage)
            _imageBytes -= entry.Size;
        entry.Value.Dispose();
    }

    public void Dispose()
    {
        foreach (var entry in _entries.Values)
            entry.Value.Dispose();
        _entries.Clear();
        _byValue.Clear();
        _digests.Clear();
        _bytes = _imageBytes = _liveImageBytes = 0;
    }
}
