// Runs the end-to-end tests of the typed channel contracts. Every wait has a timeout, so no test can
// hang. Usage: dotnet run [-- --filter <text>]  (skip the slow dotnet-build tests with
// DOTNATIVE_SKIP_BUILD_TESTS=1).
var failures = new List<string>();
var passed = 0;
var filter = args.Length > 1 && args[0] == "--filter" ? args[1] : null;

void Run(string name, Action test)
{
    if (filter is not null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
        return;
    try
    {
        test();
        passed++;
        Console.WriteLine("PASS " + name);
    }
    catch (Exception error)
    {
        failures.Add(name);
        Console.WriteLine("FAIL " + name + "\n" + error);
    }
}

Scenarios.Register(Run);
BuildTests.Register(Run);

Console.WriteLine($"{passed} passed, {failures.Count} failed");
return failures.Count == 0 ? 0 : 1;
