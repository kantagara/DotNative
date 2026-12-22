var failures = new List<string>();
var passed = 0;

void Run(string name, Action test)
{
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

SnapshotTests.Register(Run);
ComponentStateTests.Register(Run);
DiagnosticTests.Register(Run);
HashTests.Register(Run);
CompileTests.Register(Run);
ContractValueTests.Register(Run);
StubTests.Register(Run);
SwiftEmitterTests.Register(Run);
KotlinEmitterTests.Register(Run);
CppEmitterTests.Register(Run);
MultiPluginTests.Register(Run);

Console.WriteLine($"{passed} passed, {failures.Count} failed");
return failures.Count == 0 ? 0 : 1;
