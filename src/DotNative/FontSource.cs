using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace DotNative;

/// <summary>A single-face TTF/OTF font with its declared internal family name. Registered for the process lifetime.</summary>
public sealed class FontSource
{
    private static readonly ConditionalWeakTable<
        Assembly,
        ConcurrentDictionary<(string Family, string Resource), Lazy<FontSource>>
    > resources = new();

    public string Family { get; }

    /// <summary>
    /// Declares and caches a font named like an application asset (an embedded resource;
    /// <see cref="AppAssets"/> serves it from the APK on Android). Only the name is checked
    /// here: the bytes are read, and on Android inflated, the first time a node that uses the
    /// font is mounted, so a theme can declare every face while the first screen pays only for
    /// the ones it draws. Native registration is owned by the render session.
    /// </summary>
    public static FontSource FromResource(Assembly assembly, string family, string resourceName)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        return resources
            .GetOrCreateValue(assembly)
            .GetOrAdd(
                (family, resourceName),
                key => new Lazy<FontSource>(() =>
                {
                    new TypographyStyle(FontFamily: key.Family).Validate();
                    if (!AppAssets.Exists(assembly, key.Resource))
                        throw new FileNotFoundException($"Missing embedded font: {key.Resource}");
                    return new FontSource(key.Family, assembly, key.Resource);
                })
            )
            .Value;
    }

    /// <summary>Returns a copy for native plugin APIs that accept encoded font data.</summary>
    public byte[] ToArray() => Data.ToArray();

    /// <summary>True once the font bytes are in memory (always, except for a resource font not yet used).</summary>
    internal bool IsLoaded => ready;

    /// <summary>Reads a deferred resource font now; a no-op for any other source.</summary>
    internal void Load()
    {
        if (!ready)
            ReadResourceFont();
    }

    // Declared resource fonts that no node has used yet, in declaration order.
    private static readonly ConcurrentQueue<FontSource> declared = new();
    private static int prefetching;
    private const int PrefetchDelayMilliseconds = 2000;

    /// <summary>
    /// Reads the declared resource fonts that are still unread on one background thread. The
    /// render session calls it after a frame that needed a font, so the first screen never
    /// waits for a face it does not draw, while a later screen finds its font ready. A face
    /// a node needs sooner is read by that node instead; both wait on the same lock, so
    /// nothing is read twice.
    /// </summary>
    internal static void PrefetchDeclared()
    {
        if (declared.IsEmpty || Interlocked.Exchange(ref prefetching, 1) == 1)
            return;
        new Thread(() =>
        {
            // Let the first frames settle: the prefetch is for later screens.
            Thread.Sleep(PrefetchDelayMilliseconds);
            do
            {
                while (declared.TryDequeue(out var font))
                {
                    try
                    {
                        font.Load();
                    }
                    catch (Exception)
                    {
                        // Reported again, with its cause, when a node actually uses the font.
                    }
                }
                Volatile.Write(ref prefetching, 0);
                // A font declared after the last dequeue and before the flag was cleared.
            } while (!declared.IsEmpty && Interlocked.Exchange(ref prefetching, 1) == 0);
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "DotNative font prefetch",
        }.Start();
    }

    // Either an owned copy, or an embedded resource read in place (see ReadResourceFont).
    // The retained stream keeps the resource's assembly, and so the memory, alive.
    // A resource font has neither until first use; `ready` publishes them.
    private byte[]? owned;
    private UnmanagedMemoryStream? mapped;
    private unsafe byte* mappedBytes;
    private int mappedLength;
    private volatile bool ready;
    private readonly Assembly? resourceAssembly;
    private readonly string? resourceName;

    internal unsafe ReadOnlySpan<byte> Data
    {
        get
        {
            if (!ready)
                ReadResourceFont();
            if (owned is not null)
                return owned;
            var bytes = new ReadOnlySpan<byte>(mappedBytes, mappedLength);
            GC.KeepAlive(mapped);
            return bytes;
        }
    }

    // Content identity for registration reuse. Hashed on first use: a theme may
    // declare faces that no mounted node references. A resource font is identified by
    // its resource, which spares reading it just to hash it.
    internal (string Family, string Hash) CacheKey =>
        (
            cacheFamily,
            hash ??= resourceAssembly is not null
                ? $"resource:{resourceAssembly.FullName}/{resourceName}"
                : Convert.ToHexString(SHA256.HashData(Data))
        );

    private readonly string cacheFamily;
    private string? hash;

    private const int MaximumBytes = 8 * 1024 * 1024;

    private FontSource(string family, byte[] data)
    {
        Family = family;
        owned = data;
        cacheFamily = family.ToUpperInvariant();
        ready = true;
    }

    private FontSource(string family, Assembly assembly, string resource)
    {
        Family = family;
        resourceAssembly = assembly;
        resourceName = resource;
        cacheFamily = family.ToUpperInvariant();
        declared.Enqueue(this);
    }

    private unsafe void ReadResourceFont()
    {
        lock (this)
        {
            if (ready)
                return;
            var stream =
                AppAssets.TryOpen(resourceAssembly!, resourceName!)
                ?? throw new FileNotFoundException($"Missing embedded font: {resourceName}");
            // The runtime serves embedded resources (and Android the APK asset)
            // straight from native memory. Reading the font in place keeps
            // megabytes per face out of the managed heap; the stream is
            // retained, never disposed.
            if (
                stream is UnmanagedMemoryStream { CanSeek: true, Position: 0 } view
                && view.Length <= MaximumBytes
            )
            {
                Validated(Family, (int)view.Length);
                mapped = view;
                mappedBytes = view.PositionPointer;
                mappedLength = (int)view.Length;
            }
            else
                using (stream)
                    owned = ReadResource(stream, nameof(resourceName));
            if (owned is not null)
                Validated(Family, owned.Length);
            ready = true;
        }
    }

    public static FontSource FromBytes(string family, ReadOnlySpan<byte> encoded) =>
        new(Validated(family, encoded.Length), encoded.ToArray());

    /// <summary><see cref="FromBytes"/> for a buffer this class read itself: no second copy.</summary>
    private static FontSource Own(string family, byte[] encoded) =>
        new(Validated(family, encoded.Length), encoded);

    private static string Validated(string family, int length, string encoded = "encoded")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        new TypographyStyle(FontFamily: family).Validate();
        if (length < 12 || length > MaximumBytes)
            throw new ArgumentOutOfRangeException(encoded);
        return family;
    }

    // Embedded resources report their length, so the font is read once into an array
    // of exactly that size (a growing MemoryStream allocates about three times as much).
    private static byte[] ReadResource(Stream stream, string parameterName)
    {
        using var output = new MemoryStream();
        if (stream.CanSeek)
        {
            long remaining = stream.Length - stream.Position;
            if (remaining > MaximumBytes)
                throw new ArgumentOutOfRangeException(parameterName);
            var exact = new byte[remaining];
            int filled = stream.ReadAtLeast(exact, exact.Length, throwOnEndOfStream: false);
            int next = filled == exact.Length ? stream.ReadByte() : -1;
            if (filled == exact.Length && next < 0)
                return exact;
            // The stream misreported its length: keep what was read and continue in chunks.
            output.Write(exact, 0, filled);
            if (next >= 0)
                output.WriteByte((byte)next);
        }
        var chunk = new byte[8192];
        int read;
        while ((read = stream.Read(chunk)) != 0)
        {
            if (output.Length + read > MaximumBytes)
                throw new ArgumentOutOfRangeException(parameterName);
            output.Write(chunk, 0, read);
        }
        return output.ToArray();
    }

    /// <summary>Extracts a zero-based face from a TTC/OTC collection (up to 32 MiB).</summary>
    public static FontSource FromCollectionBytes(
        string family,
        ReadOnlySpan<byte> encoded,
        int faceIndex
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        new TypographyStyle(FontFamily: family).Validate();
        return new(family, FontCollections.Extract(encoded, faceIndex));
    }

    public static async Task<FontSource> FromCollectionFileAsync(
        string family,
        string path,
        int faceIndex,
        CancellationToken cancellation = default
    )
    {
        await using var stream = File.OpenRead(path);
        return await FromCollectionStreamAsync(family, stream, faceIndex, cancellation);
    }

    /// <summary>Extracts one face without closing the caller's stream.</summary>
    public static async Task<FontSource> FromCollectionStreamAsync(
        string family,
        Stream stream,
        int faceIndex,
        CancellationToken cancellation = default
    )
    {
        if (faceIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(faceIndex));
        var encoded = await ReadAsync(stream, FontCollections.MaximumCollectionBytes, cancellation);
        return FromCollectionBytes(family, encoded, faceIndex);
    }

    public static async Task<FontSource> FromFileAsync(
        string family,
        string path,
        CancellationToken cancellation = default
    )
    {
        await using var stream = File.OpenRead(path);
        return await FromStreamAsync(family, stream, cancellation);
    }

    /// <summary>Reads an embedded resource or other stream without closing it.</summary>
    public static async Task<FontSource> FromStreamAsync(
        string family,
        Stream stream,
        CancellationToken cancellation = default
    )
    {
        return Own(family, await ReadAsync(stream, 8 * 1024 * 1024, cancellation));
    }

    private static async Task<byte[]> ReadAsync(
        Stream stream,
        int maximumBytes,
        CancellationToken cancellation
    )
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var result = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellation)) != 0)
        {
            if (result.Length + read > maximumBytes)
                throw new ArgumentOutOfRangeException(nameof(stream));
            result.Write(chunk, 0, read);
        }
        return result.ToArray();
    }
}

public static class AssetTypography
{
    public static T FontSource<T>(this T node, FontSource? source)
        where T : Node, ITextual =>
        (T)(
            node with
            {
                FontAsset = source,
                Typography = node.Typography with { FontFamily = source?.Family ?? "" },
            }
        );
}
