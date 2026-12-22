using System.Text.Json;
using System.Xml.Linq;

namespace DotNative.Tooling;

internal sealed record MobileCore(string Header, string Library, string Target, bool Managed)
{
    private bool Android => Target == "aarch64-linux-android";
    internal bool Shared => Managed && Android;
    internal string Manifest => Path.Combine(Path.GetDirectoryName(Header)!, "Cargo.toml");
    internal string Name => Library.Replace('-', '_');
    internal string FileName => "lib" + Name + (Shared ? ".so" : ".a");

    internal string? Prebuilt()
    {
        if (File.Exists(Manifest))
            return null;
        var path = Path.Combine(Path.GetDirectoryName(Header)!, Target, FileName);
        if (File.Exists(path))
            return path;
        throw new InvalidOperationException(
            $"DNCORE001: Missing {Manifest} next to {Header}. Add a Rust library crate or provide a compiled library at {path}. For custom packaging, remove the automatic registration and use 'dotnative core generate'."
        );
    }

    internal string Artifact(string messages)
    {
        foreach (var line in messages.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using var doc = JsonDocument.Parse(line);
            var item = doc.RootElement;
            if (
                item.GetProperty("reason").GetString() != "compiler-artifact"
                || item.GetProperty("target").GetProperty("name").GetString() != Name
                || Path.GetFullPath(item.GetProperty("manifest_path").GetString()!)
                    != Path.GetFullPath(Manifest)
            )
                continue;
            foreach (var f in item.GetProperty("filenames").EnumerateArray())
            {
                var path = f.GetString()!;
                if (Path.GetFileName(path) == FileName && File.Exists(path))
                    return path;
            }
        }
        throw new InvalidOperationException(
            $"DNCORE002: Cargo did not produce {FileName} for {Target} from {Manifest}. Set the crate's [lib] name to '{Name}' or register the matching --library."
        );
    }

    internal IEnumerable<XElement> Items(string path)
    {
        if (Shared)
            yield return new XElement(
                "AndroidNativeLibrary",
                new XAttribute("Include", path),
                new XElement("Abi", "arm64-v8a")
            );
        else if (Managed)
            yield return new XElement(
                "NativeReference",
                new XAttribute("Include", path),
                new XElement("Kind", "Static"),
                new XElement("SmartLink", "false")
            );
        else
        {
            yield return new XElement("NativeLibrary", new XAttribute("Include", path));
            yield return new XElement("DirectPInvoke", new XAttribute("Include", Name));
        }
    }
}
