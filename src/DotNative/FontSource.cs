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
    /// Loads and caches a font named like an embedded resource; <see cref="AppAssets"/>
    /// serves it from the APK on Android. Native registration is owned by the render session.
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
                    var stream =
                        AppAssets.TryOpen(assembly, key.Resource)
                        ?? throw new FileNotFoundException(
                            $"Missing embedded font: {key.Resource}"
                        );
                    // The runtime serves embedded resources (and Android the APK asset)
                    // straight from native memory. Reading the font in place keeps
                    // megabytes per face out of the managed heap; the stream is
                    // retained, never disposed.
                    if (
                        stream is UnmanagedMemoryStream { CanSeek: true, Position: 0 } mapped
                        && mapped.Length <= MaximumBytes
                    )
                        return new(Validated(key.Family, (int)mapped.Length), mapped);
                    using (stream)
                        return Own(key.Family, ReadResource(stream, nameof(resourceName)));
                })
            )
            .Value;
    }

    /// <summary>Returns a copy for native plugin APIs that accept encoded font data.</summary>
    public byte[] ToArray() => Data.ToArray();

    // Either an owned copy, or an embedded resource read in place (see FromResource).
    // The retained stream keeps the resource's assembly, and so the memory, alive.
    private readonly byte[]? owned;
    private readonly UnmanagedMemoryStream? mapped;
    private readonly unsafe byte* mappedBytes;
    private readonly int mappedLength;

    internal unsafe ReadOnlySpan<byte> Data
    {
        get
        {
            if (owned is not null)
                return owned;
            var bytes = new ReadOnlySpan<byte>(mappedBytes, mappedLength);
            GC.KeepAlive(mapped);
            return bytes;
        }
    }

    // Content identity for registration reuse. Hashed on first use: a theme may
    // declare faces that no mounted node references.
    internal (string Family, string Hash) CacheKey =>
        (cacheFamily, hash ??= Convert.ToHexString(SHA256.HashData(Data)));

    private readonly string cacheFamily;
    private string? hash;

    private const int MaximumBytes = 8 * 1024 * 1024;

    private FontSource(string family, byte[] data)
    {
        Family = family;
        owned = data;
        cacheFamily = family.ToUpperInvariant();
    }

    private unsafe FontSource(string family, UnmanagedMemoryStream resource)
    {
        Family = family;
        mapped = resource;
        mappedBytes = resource.PositionPointer;
        mappedLength = checked((int)resource.Length);
        cacheFamily = family.ToUpperInvariant();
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
