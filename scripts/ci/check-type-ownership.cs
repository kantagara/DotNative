// Fail when two DotNative assemblies declare the same public type. The compiler reports
// CS0433 only for the names an application happens to use.
//
//   dotnet run --file scripts/ci/check-type-ownership.cs -- <assembly.dll>...
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

var owners = new Dictionary<string, string>(StringComparer.Ordinal);
var conflicts = 0;
foreach (var path in args)
{
    using var pe = new PEReader(File.OpenRead(path));
    var metadata = pe.GetMetadataReader();
    var assembly = metadata.GetString(metadata.GetAssemblyDefinition().Name);
    foreach (var handle in metadata.TypeDefinitions)
    {
        var type = metadata.GetTypeDefinition(handle);
        if ((type.Attributes & TypeAttributes.VisibilityMask) != TypeAttributes.Public)
            continue;
        var name = metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name);
        if (owners.TryAdd(name, assembly) || owners[name] == assembly)
            continue;
        Console.Error.WriteLine($"{name} exists in both {owners[name]} and {assembly}");
        conflicts++;
    }
}
if (args.Length < 2 || conflicts != 0)
    return 1;
Console.WriteLine($"PASS {owners.Count} public types in {args.Length} assemblies have one owner");
return 0;
