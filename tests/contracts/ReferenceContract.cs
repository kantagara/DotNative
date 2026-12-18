// The reference contract of docs/plugin-channels.md.
// Shared by the generator snapshots, the native goldens and the DotNative.ContractSample plugin.
// It is not part of any project by itself: test projects link or embed it.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DotNative.Plugins;

namespace DotNative.ContractSample;

public enum Shade
{
    Light = 0,
    Dark = 1,
}

public enum Priority : byte
{
    Low = 0,
    High = 200,
}

public readonly record struct Point(double X, double Y);

public sealed record Scalars(
    bool Flag,
    sbyte I8,
    short I16,
    int I32,
    long I64,
    byte U8,
    ushort U16,
    uint U32,
    ulong U64,
    float F32,
    double F64,
    decimal Money,
    string Text,
    byte[] Blob,
    ReadOnlyMemory<byte> Memory,
    DateTimeOffset When,
    TimeSpan Elapsed,
    Guid Id,
    Uri Link,
    Shade Shade,
    Priority Priority
);

public sealed record Nullables(
    bool? Flag,
    int? I32,
    ulong? U64,
    double? F64,
    decimal? Money,
    string? Text,
    byte[]? Blob,
    DateTimeOffset? When,
    TimeSpan? Elapsed,
    Guid? Id,
    Uri? Link,
    Shade? Shade,
    Point? Point,
    Scalars? Scalars
);

public sealed record Tree(string Name, IReadOnlyList<Tree> Children);

public sealed record Collections(
    IReadOnlyList<int> Numbers,
    string[] Names,
    List<Point> Points,
    IReadOnlyList<string?> Optional,
    IReadOnlyDictionary<string, long> Counts,
    Dictionary<int, string> Labels,
    IReadOnlyDictionary<string, IReadOnlyList<Point>> Nested,
    Tree? Tree
);

public sealed record Progress(
    int Step,
    int Total,
    [property: NativeName("msg")] string Message = ""
);

[NativeError("sample.not_found")]
public sealed partial class SampleNotFoundException : NativeChannelException;

[NativeError("sample.rejected")]
public sealed partial class SampleRejectedException : NativeChannelException;

[NativeChannel("dotnative.contract-sample", Version = 1)]
[NativeThrows(typeof(SampleNotFoundException))]
public interface ISampleApi
{
    int Add(int a, int b);
    void Reset();
    string Describe(
        Point point,
        Shade shade = Shade.Dark,
        int? precision = null,
        string prefix = "p"
    );
    Scalars EchoScalars(Scalars value);
    Nullables EchoNullables(Nullables value);
    Collections EchoCollections(Collections value);
    string ThreadName(); // "main" when on the platform UI thread

    [NativeThrows(typeof(SampleRejectedException))]
    int FailSync(string code);
    int CallbackSum(int a, int b); // native calls ISampleHost.Add inline and returns it
    Task PingAsync();
    Task<Scalars> RoundTripScalarsAsync(
        Scalars value,
        CancellationToken cancellationToken = default
    );
    ValueTask<Collections?> RoundTripCollectionsAsync(Collections? value);
    Task<int> DelayAsync(int milliseconds, CancellationToken cancellationToken);
    Task<bool> WasCancelledAsync(); // true once the native cancellation hook of the last delay ran

    [Background]
    Task<string> BackgroundThreadNameAsync(); // "background" when off the UI thread

    [NativeMethod("fail")]
    Task FailAsync(string code, string message);
    Task<string> CallbackRoundTripAsync(string text); // native awaits ISampleHost.DecorateAsync
    Task<string> CallbackErrorAsync(string code); // native calls ISampleHost.FailAsync, returns the error code it saw
    Task<string> CallbackThreadKindAsync(); // native calls ISampleHost.ThreadKind from a background thread
    IAsyncEnumerable<Progress> CountAsync(
        int total,
        int intervalMilliseconds,
        CancellationToken cancellationToken = default
    );
    IAsyncEnumerable<int> FailingStreamAsync(
        int failAfter,
        CancellationToken cancellationToken = default
    );
}

[NativeCallback("dotnative.contract-sample.host", Version = 1)]
public interface ISampleHost
{
    int Add(int a, int b);

    [Background]
    string ThreadKind();
    Task<string> DecorateAsync(string text, CancellationToken cancellationToken = default);
    Task FailAsync(string code);
    ValueTask<Point> MidpointAsync(Point a, Point b);
}
