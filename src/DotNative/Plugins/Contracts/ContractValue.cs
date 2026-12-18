using System;
using System.Collections.Generic;
using System.Globalization;

namespace DotNative.Plugins;

/// <summary>
/// Typed conversions between <see cref="PluginCodec"/> object trees and CLR values. Generated
/// contract code calls these helpers; they use no reflection and no JSON, so they are AOT-safe.
/// </summary>
/// <remarks>
/// Trees contain <c>null</c>, <c>bool</c>, <c>long</c>, <c>double</c>, <c>string</c>, <c>byte[]</c>,
/// <c>IReadOnlyDictionary&lt;string, object?&gt;</c> and <c>IReadOnlyList&lt;object?&gt;</c>. Every read failure
/// throws an <c>invalid_data</c> error whose message starts with the value path.
/// </remarks>
public static class ContractValue
{
    private const long UnixEpochTicks = 621355968000000000L;
    private const long MaximumOffsetMinutes = 14 * 60;

    // The only place that creates read failures.
    private static NativeChannelException Invalid(string path, string message) =>
        new("invalid_data", path + ": " + message);

    // ---- paths -------------------------------------------------------------------------------

    /// <summary>Appends a member or parameter name to a value path.</summary>
    public static string Child(string path, string name) =>
        path.Length == 0 ? name : path + "." + name;

    /// <summary>Appends a list index to a value path.</summary>
    public static string Index(string path, int index) =>
        path + "[" + index.ToString(CultureInfo.InvariantCulture) + "]";

    private static string Entry(string path, string key) => path + "[\"" + key + "\"]";

    private static string Describe(object? value) =>
        value switch
        {
            null => "null",
            bool => "a boolean",
            long or int or short or sbyte or byte or ushort or uint or ulong => "an integer",
            double or float => "a floating-point number",
            string => "a string",
            byte[] => "bytes",
            IReadOnlyDictionary<string, object?> => "a map",
            IReadOnlyList<object?> => "a list",
            _ => value.GetType().Name,
        };

    private static NativeChannelException Expected(string path, string expected, object? actual) =>
        Invalid(path, "expected " + expected + " but found " + Describe(actual));

    // ---- records -----------------------------------------------------------------------------

    /// <summary>Requires a map (a record on the wire).</summary>
    public static IReadOnlyDictionary<string, object?> ReadRecord(object? value, string path) =>
        value as IReadOnlyDictionary<string, object?> ?? throw Expected(path, "a map", value);

    /// <summary>Returns a record member that must be present.</summary>
    public static object? RequiredMember(
        IReadOnlyDictionary<string, object?> map,
        string name,
        string path
    ) =>
        map.TryGetValue(name, out var value)
            ? value
            : throw Invalid(path, "missing required member '" + name + "'");

    /// <summary>Returns a call argument that must be present.</summary>
    public static object? RequiredArgument(
        IReadOnlyDictionary<string, object?> arguments,
        string name,
        string path
    ) =>
        arguments.TryGetValue(name, out var value)
            ? value
            : throw Invalid(path, "missing required argument '" + name + "'");

    // ---- integers ----------------------------------------------------------------------------

    private static long ReadInteger(object? value, string path, string type) =>
        value switch
        {
            long n => n,
            int n => n,
            short n => n,
            sbyte n => n,
            byte n => n,
            ushort n => n,
            uint n => n,
            ulong n when n <= long.MaxValue => (long)n,
            _ => throw Expected(path, type, value),
        };

    private static NativeChannelException OutOfRange(string path, long value, string type) =>
        Invalid(
            path,
            value.ToString(CultureInfo.InvariantCulture) + " is out of range for " + type
        );

    public static bool ReadBool(object? value, string path) =>
        value is bool flag ? flag : throw Expected(path, "a boolean", value);

    public static sbyte ReadI8(object? value, string path)
    {
        var n = ReadInteger(value, path, "Int8");
        return n is >= sbyte.MinValue and <= sbyte.MaxValue
            ? (sbyte)n
            : throw OutOfRange(path, n, "Int8");
    }

    public static short ReadI16(object? value, string path)
    {
        var n = ReadInteger(value, path, "Int16");
        return n is >= short.MinValue and <= short.MaxValue
            ? (short)n
            : throw OutOfRange(path, n, "Int16");
    }

    public static int ReadI32(object? value, string path)
    {
        var n = ReadInteger(value, path, "Int32");
        return n is >= int.MinValue and <= int.MaxValue
            ? (int)n
            : throw OutOfRange(path, n, "Int32");
    }

    public static long ReadI64(object? value, string path) => ReadInteger(value, path, "Int64");

    public static byte ReadU8(object? value, string path)
    {
        var n = ReadInteger(value, path, "UInt8");
        return n is >= byte.MinValue and <= byte.MaxValue
            ? (byte)n
            : throw OutOfRange(path, n, "UInt8");
    }

    public static ushort ReadU16(object? value, string path)
    {
        var n = ReadInteger(value, path, "UInt16");
        return n is >= ushort.MinValue and <= ushort.MaxValue
            ? (ushort)n
            : throw OutOfRange(path, n, "UInt16");
    }

    public static uint ReadU32(object? value, string path)
    {
        var n = ReadInteger(value, path, "UInt32");
        return n is >= uint.MinValue and <= uint.MaxValue
            ? (uint)n
            : throw OutOfRange(path, n, "UInt32");
    }

    /// <summary>The wire value is the two's-complement bit pattern of the unsigned value.</summary>
    public static ulong ReadU64(object? value, string path) =>
        value is ulong exact ? exact : unchecked((ulong)ReadInteger(value, path, "UInt64"));

    // ---- floating point, decimal -------------------------------------------------------------

    private static double ReadNumber(object? value, string path, string type) =>
        value switch
        {
            double number => number,
            float number => number,
            _ => value is null || value is bool || value is string
                ? throw Expected(path, type, value)
                : ReadInteger(value, path, type),
        };

    /// <summary>Accepts tag 8 and tag 3; narrows to single precision.</summary>
    public static float ReadF32(object? value, string path) =>
        (float)ReadNumber(value, path, "Float");

    /// <summary>Accepts tag 8 and tag 3.</summary>
    public static double ReadF64(object? value, string path) => ReadNumber(value, path, "Double");

    public static decimal ReadDecimal(object? value, string path)
    {
        var text = value as string ?? throw Expected(path, "a decimal string", value);
        return decimal.TryParse(
            text,
            NumberStyles.AllowLeadingSign
                | NumberStyles.AllowDecimalPoint
                | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture,
            out var number
        )
            ? number
            : throw Invalid(path, "'" + text + "' is not a valid decimal");
    }

    // ---- text and binary ---------------------------------------------------------------------

    public static string ReadString(object? value, string path) =>
        value as string ?? throw Expected(path, "a string", value);

    public static byte[] ReadBytes(object? value, string path) =>
        value as byte[] ?? throw Expected(path, "bytes", value);

    public static ReadOnlyMemory<byte> ReadMemory(object? value, string path) =>
        new(ReadBytes(value, path));

    public static Guid ReadGuid(object? value, string path)
    {
        var text = value as string ?? throw Expected(path, "a GUID string", value);
        return Guid.TryParseExact(text, "D", out var guid)
            ? guid
            : throw Invalid(path, "'" + text + "' is not a valid GUID");
    }

    public static Uri ReadUri(object? value, string path)
    {
        var text = value as string ?? throw Expected(path, "a URI string", value);
        return Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out var uri)
            ? uri
            : throw Invalid(path, "'" + text + "' is not a valid URI");
    }

    // ---- date and time -----------------------------------------------------------------------

    /// <summary>The wire value is <c>[utcTicksSinceUnixEpoch, offsetMinutes]</c> (100 ns ticks).</summary>
    public static DateTimeOffset ReadDateTime(object? value, string path)
    {
        if (value is not IReadOnlyList<object?> { Count: 2 } pair)
            throw Expected(path, "a [ticks, offsetMinutes] list", value);
        var epochTicks = ReadInteger(pair[0], Index(path, 0), "Int64");
        var minutes = ReadInteger(pair[1], Index(path, 1), "Int64");
        if (minutes is < -MaximumOffsetMinutes or > MaximumOffsetMinutes)
            throw Invalid(
                Index(path, 1),
                minutes.ToString(CultureInfo.InvariantCulture)
                    + " is not a valid UTC offset in minutes"
            );
        if (epochTicks < -UnixEpochTicks || epochTicks > DateTime.MaxValue.Ticks - UnixEpochTicks)
            throw Invalid(
                Index(path, 0),
                epochTicks.ToString(CultureInfo.InvariantCulture)
                    + " is outside the supported date range"
            );
        var utc = epochTicks + UnixEpochTicks;
        var local = utc + minutes * TimeSpan.TicksPerMinute;
        if (local < 0 || local > DateTime.MaxValue.Ticks)
            throw Invalid(path, "the local time is outside the supported date range");
        return new DateTimeOffset(local, new TimeSpan(minutes * TimeSpan.TicksPerMinute));
    }

    /// <summary>The wire value is a tag 3 count of 100 ns ticks.</summary>
    public static TimeSpan ReadDuration(object? value, string path) =>
        new(ReadInteger(value, path, "Int64"));

    // ---- collections -------------------------------------------------------------------------

    public static List<T> ReadList<T>(object? value, string path, Func<object?, string, T> element)
    {
        var source = value as IReadOnlyList<object?> ?? throw Expected(path, "a list", value);
        var result = new List<T>(source.Count);
        for (var i = 0; i < source.Count; i++)
            result.Add(element(source[i], Index(path, i)));
        return result;
    }

    public static T[] ReadArray<T>(object? value, string path, Func<object?, string, T> element)
    {
        var source = value as IReadOnlyList<object?> ?? throw Expected(path, "a list", value);
        var result = new T[source.Count];
        for (var i = 0; i < result.Length; i++)
            result[i] = element(source[i], Index(path, i));
        return result;
    }

    public static Dictionary<string, T> ReadStringMap<T>(
        object? value,
        string path,
        Func<object?, string, T> element
    )
    {
        var source = ReadRecord(value, path);
        var result = new Dictionary<string, T>(source.Count, StringComparer.Ordinal);
        foreach (var entry in source)
            result.Add(entry.Key, element(entry.Value, Entry(path, entry.Key)));
        return result;
    }

    /// <summary>Reads a map whose integer keys are invariant decimal strings.</summary>
    public static Dictionary<TKey, TValue> ReadMap<TKey, TValue>(
        object? value,
        string path,
        Func<string, string, TKey> key,
        Func<object?, string, TValue> element
    )
        where TKey : notnull
    {
        var source = ReadRecord(value, path);
        var result = new Dictionary<TKey, TValue>(source.Count);
        foreach (var entry in source)
        {
            var entryPath = Entry(path, entry.Key);
            result.Add(key(entry.Key, entryPath), element(entry.Value, entryPath));
        }
        return result;
    }

    private static long ReadKey(string key, string path, string type)
    {
        if (
            !long.TryParse(
                key,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var n
            )
        )
            throw Invalid(path, "map key '" + key + "' is not a valid " + type);
        return n;
    }

    public static sbyte ReadKeyI8(string key, string path)
    {
        var n = ReadKey(key, path, "Int8");
        return n is >= sbyte.MinValue and <= sbyte.MaxValue
            ? (sbyte)n
            : throw OutOfRange(path, n, "Int8");
    }

    public static short ReadKeyI16(string key, string path)
    {
        var n = ReadKey(key, path, "Int16");
        return n is >= short.MinValue and <= short.MaxValue
            ? (short)n
            : throw OutOfRange(path, n, "Int16");
    }

    public static int ReadKeyI32(string key, string path)
    {
        var n = ReadKey(key, path, "Int32");
        return n is >= int.MinValue and <= int.MaxValue
            ? (int)n
            : throw OutOfRange(path, n, "Int32");
    }

    public static long ReadKeyI64(string key, string path) => ReadKey(key, path, "Int64");

    public static byte ReadKeyU8(string key, string path)
    {
        var n = ReadKey(key, path, "UInt8");
        return n is >= byte.MinValue and <= byte.MaxValue
            ? (byte)n
            : throw OutOfRange(path, n, "UInt8");
    }

    public static ushort ReadKeyU16(string key, string path)
    {
        var n = ReadKey(key, path, "UInt16");
        return n is >= ushort.MinValue and <= ushort.MaxValue
            ? (ushort)n
            : throw OutOfRange(path, n, "UInt16");
    }

    public static uint ReadKeyU32(string key, string path)
    {
        var n = ReadKey(key, path, "UInt32");
        return n is >= uint.MinValue and <= uint.MaxValue
            ? (uint)n
            : throw OutOfRange(path, n, "UInt32");
    }

    /// <summary>Unsigned 64-bit keys are plain unsigned decimal strings, not bit patterns.</summary>
    public static ulong ReadKeyU64(string key, string path) =>
        ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? n
            : throw Invalid(path, "map key '" + key + "' is not a valid UInt64");

    // ---- writes ------------------------------------------------------------------------------

    public static object WriteBool(bool value) => value;

    public static object WriteI8(sbyte value) => (long)value;

    public static object WriteI16(short value) => (long)value;

    public static object WriteI32(int value) => (long)value;

    public static object WriteI64(long value) => value;

    public static object WriteU8(byte value) => (long)value;

    public static object WriteU16(ushort value) => (long)value;

    public static object WriteU32(uint value) => (long)value;

    public static object WriteU64(ulong value) => unchecked((long)value);

    public static object WriteF32(float value) => (double)value;

    public static object WriteF64(double value) => value;

    public static object WriteDecimal(decimal value) =>
        value.ToString(CultureInfo.InvariantCulture);

    public static object WriteString(string value) => value;

    public static object WriteBytes(byte[] value) => value;

    public static object WriteMemory(ReadOnlyMemory<byte> value) => value.ToArray();

    public static object WriteGuid(Guid value) => value.ToString("D", CultureInfo.InvariantCulture);

    public static object WriteUri(Uri value) => value.OriginalString;

    public static object WriteDateTime(DateTimeOffset value) =>
        new object?[]
        {
            value.UtcTicks - UnixEpochTicks,
            value.Offset.Ticks / TimeSpan.TicksPerMinute,
        };

    public static object WriteDuration(TimeSpan value) => value.Ticks;

    public static object WriteList<T>(IEnumerable<T> source, Func<T, object?> element)
    {
        if (source is IReadOnlyCollection<T> collection)
        {
            var result = new object?[collection.Count];
            var i = 0;
            foreach (var item in source)
                result[i++] = element(item);
            return result;
        }
        var items = new List<object?>();
        foreach (var item in source)
            items.Add(element(item));
        return items.ToArray();
    }

    public static object WriteStringMap<T>(
        IEnumerable<KeyValuePair<string, T>> source,
        Func<T, object?> element
    )
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var entry in source)
            result.Add(entry.Key, element(entry.Value));
        return result;
    }

    /// <summary>Writes a map whose integer keys become invariant decimal strings.</summary>
    public static object WriteMap<TKey, TValue>(
        IEnumerable<KeyValuePair<TKey, TValue>> source,
        Func<TKey, string> key,
        Func<TValue, object?> element
    )
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var entry in source)
            result.Add(key(entry.Key), element(entry.Value));
        return result;
    }

    public static string WriteKeyI8(sbyte key) => key.ToString(CultureInfo.InvariantCulture);

    public static string WriteKeyI16(short key) => key.ToString(CultureInfo.InvariantCulture);

    public static string WriteKeyI32(int key) => key.ToString(CultureInfo.InvariantCulture);

    public static string WriteKeyI64(long key) => key.ToString(CultureInfo.InvariantCulture);

    public static string WriteKeyU8(byte key) => key.ToString(CultureInfo.InvariantCulture);

    public static string WriteKeyU16(ushort key) => key.ToString(CultureInfo.InvariantCulture);

    public static string WriteKeyU32(uint key) => key.ToString(CultureInfo.InvariantCulture);

    public static string WriteKeyU64(ulong key) => key.ToString(CultureInfo.InvariantCulture);
}
