using System.Diagnostics;
using System.Globalization;

// Single runner for every FaliNamIgrac feature suite. Each suite keeps its
// original assertions and runs on a dedicated thread so culture and
// SynchronizationContext changes cannot leak into the next suite.
//
//   dotnet run --project tests/FniFeatures.Tests                 # all suites
//   dotnet run --project tests/FniFeatures.Tests -- 04 chat      # name filters
//   dotnet run --project tests/FniFeatures.Tests -- --list

// Always use a synthetic endpoint; HTTP/socket suites supply in-memory transports.
Environment.SetEnvironmentVariable(
    "FNI_CHAT_URL",
    "https://fixture.appsync-api.example.invalid/graphql"
);

var suites = new (string Name, Func<Task> Run)[]
{
    ("Feature01 game editor", FniFeatures.Feature01.Suite.RunAsync),
    ("Feature02 appointments", FniFeatures.Feature02.Suite.RunAsync),
    ("Feature03 catalog search", FniFeatures.Feature03.Suite.RunAsync),
    ("Feature04 account", FniFeatures.Feature04.Suite.RunAsync),
    ("Feature05 chat", FniFeatures.Feature05.Suite.RunAsync),
    ("Feature06 notifications", FniFeatures.Feature06.Suite.RunAsync),
    ("Feature07 authentication", FniFeatures.Feature07.Suite.RunAsync),
    ("Feature08 reporting", FniFeatures.Feature08.Suite.RunAsync),
    ("Feature09 maps, sharing and sponsors", FniFeatures.Feature09.Suite.RunAsync),
    ("Feature10 presentation and localization", FniFeatures.Feature10.Suite.RunAsync),
};

if (args.Contains("--list"))
{
    foreach (var suite in suites)
        Console.WriteLine(suite.Name);
    return 0;
}

var filters = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
var selected = suites
    .Where(s =>
        filters.Length == 0
        || filters.Any(f => s.Name.Contains(f, StringComparison.OrdinalIgnoreCase))
    )
    .ToArray();
if (selected.Length == 0)
{
    Console.Error.WriteLine($"No feature suite matches: {string.Join(", ", filters)}");
    return 2;
}

var culture = CultureInfo.CurrentCulture;
var uiCulture = CultureInfo.CurrentUICulture;
var failed = new List<string>();
foreach (var (name, run) in selected)
{
    Console.WriteLine($"=== {name}");
    var clock = Stopwatch.StartNew();
    Exception? error = null;
    var thread = new Thread(
        () =>
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                run().GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                error = exception;
            }
        },
        maxStackSize: 16 * 1024 * 1024
    )
    {
        Name = name,
    };
    thread.Start();
    thread.Join();
    if (error is null)
    {
        Console.WriteLine($"SUITE PASS {name} ({clock.ElapsedMilliseconds} ms)");
    }
    else
    {
        failed.Add(name);
        Console.WriteLine($"SUITE FAIL {name}: {error}");
    }
}

Console.WriteLine($"{selected.Length - failed.Count}/{selected.Length} feature suites passed.");
foreach (var name in failed)
    Console.WriteLine($"FAILED: {name}");
return failed.Count == 0 ? 0 : 1;
