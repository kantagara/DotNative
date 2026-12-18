// Contracts that exist only for the integration tests: optional parameters and optional record
// members on a native-to-C# interface, which the reference contract does not exercise.
#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DotNative.ContractSample;
using DotNative.Plugins;

namespace DotNative.ContractTests;

public sealed record Settings(int Size = 3, string Mode = "auto", bool? Flag = null);

[NativeCallback("dotnative.contract-tests.optional-host", Version = 1)]
public interface IOptionalHost
{
    string Greet(
        string name,
        string greeting = "hello",
        int? times = null,
        Shade shade = Shade.Dark
    );

    [NativeMethod("greetLater")]
    Task<string> GreetAsync(
        string name,
        string greeting = "hi",
        CancellationToken cancellationToken = default
    );
    string Configure(Settings settings);
}

// No [NativeThrows]: the generated stream method takes the plain 'await foreach' path.
[NativeChannel("dotnative.contract-tests.plain", Version = 1)]
public interface IPlainApi
{
    int Twice(int value);
    IAsyncEnumerable<int> TicksAsync(int count, CancellationToken cancellationToken = default);
}
