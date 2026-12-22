using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DotNative.Tooling;

// A single plan feeds inspection, preview and both SDK hosts. The application
// owns user-facing purpose strings, even for transitive plugin requirements.
internal sealed record NativeDeclaration(
    string Kind,
    string Value,
    string Source,
    bool IsApp = false
);

internal sealed class NativeRequirements
{
    private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";
    private static readonly Dictionary<string, string[]> AndroidNames = new(StringComparer.Ordinal)
    {
        ["camera"] = ["CAMERA"],
        ["microphone"] = ["RECORD_AUDIO"],
        ["location"] = ["ACCESS_COARSE_LOCATION", "ACCESS_FINE_LOCATION"],
        ["approximateLocation"] = ["ACCESS_COARSE_LOCATION"],
        ["notifications"] = ["POST_NOTIFICATIONS"],
        ["internet"] = ["INTERNET"],
        ["biometrics"] = ["USE_BIOMETRIC"],
        ["vibration"] = ["VIBRATE"],
    };
    private static readonly Dictionary<string, string> UsageKeys = new(StringComparer.Ordinal)
    {
        ["camera"] = "NSCameraUsageDescription",
        ["microphone"] = "NSMicrophoneUsageDescription",
        ["location"] = "NSLocationWhenInUseUsageDescription",
        ["faceId"] = "NSFaceIDUsageDescription",
        ["tracking"] = "NSUserTrackingUsageDescription",
        ["photos"] = "NSPhotoLibraryUsageDescription",
        ["addPhotos"] = "NSPhotoLibraryAddUsageDescription",
        ["localNetwork"] = "NSLocalNetworkUsageDescription",
        ["bluetooth"] = "NSBluetoothAlwaysUsageDescription",
        ["motion"] = "NSMotionUsageDescription",
        ["contacts"] = "NSContactsUsageDescription",
    };

    private readonly SortedDictionary<string, string> purposes = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, string> required = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, string> versions = new(StringComparer.Ordinal);
    private readonly SortedSet<string> permissions = new(StringComparer.Ordinal);
    private readonly SortedSet<string> frameworks = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, SortedSet<string>> sources = new(
        StringComparer.Ordinal
    );
    private readonly string platform;

    private NativeRequirements(string platform) => this.platform = platform;

    internal string[] AppleManifests { get; private set; } = [];
    internal IEnumerable<string> Frameworks => frameworks;
    internal IEnumerable<string> Maven => versions.Select(kv => kv.Key + ":" + kv.Value);
    internal string Gradle =>
        versions.Count == 0
            ? ""
            : "dependencies {\n"
                + string.Concat(
                    versions.Select(kv =>
                        $"    implementation('{kv.Key}:{kv.Value}') {{ version {{ strictly '{kv.Value}' }} }}\n"
                    )
                )
                + "}\n";

    internal static NativeRequirements Resolve(
        string app,
        IEnumerable<string> plugins,
        string platform,
        IEnumerable<NativeDeclaration> declarations
    )
    {
        var plan = new NativeRequirements(platform);
        if (platform is not ("android" or "ios"))
            return plan;
        foreach (var declaration in declarations.OrderBy(d => d.Source, StringComparer.Ordinal))
            plan.Add(declaration);
        if (platform == "ios")
        {
            plan.AppleManifests = plugins
                .Append(app)
                .Select(d => Path.Combine(d, "Platform/iOS/apple-dependencies.json"))
                .Where(File.Exists)
                .Distinct()
                .ToArray();
            var overlay = Path.Combine(app, "Platform/iOS/Info.plist");
            if (File.Exists(overlay) && (plan.required.Count != 0 || plan.purposes.Count != 0))
                plan.ReadOverlay(overlay);
            foreach (var (name, owner) in plan.required)
                if (!plan.purposes.ContainsKey(UsageKeys[name]))
                    throw new InvalidDataException(
                        $"DNNATIVE002: {owner} requires {name}. Missing {UsageKeys[name]}. Add [assembly: DotNative.Plugins.{UsageName(name)}(\"Explain why this app needs {name}.\")] to a compiled C# file in {app}."
                    );
        }
        return plan;
    }

    private static string UsageName(string name) =>
        char.ToUpperInvariant(name[0]) + name[1..] + "Usage";

    private void Add(NativeDeclaration declaration)
    {
        var (kind, value, file, isApp) = declaration;
        InvalidDataException Invalid(string reason) => new($"DNNATIVE001: {file}: {reason}");
        if (string.IsNullOrWhiteSpace(value))
            throw Invalid($"{kind} requires a nonempty value.");
        switch (kind)
        {
            case "AndroidPermission":
                if (!AndroidNames.TryGetValue(value, out var names))
                    throw Invalid($"Unknown Android permission '{value}'.");
                if (platform == "android")
                    foreach (var name in names)
                    {
                        var permission = "android.permission." + name;
                        permissions.Add(permission);
                        Source(permission, file);
                    }
                break;
            case "MavenDependency":
                if (
                    !Regex.IsMatch(
                        value,
                        @"\A[A-Za-z0-9_]+(?:[.-][A-Za-z0-9_]+)*:[A-Za-z0-9_]+(?:[.-][A-Za-z0-9_]+)*:[0-9][A-Za-z0-9]*(?:[._-][A-Za-z0-9]+)*\z"
                    ) || value.EndsWith("SNAPSHOT", StringComparison.OrdinalIgnoreCase)
                )
                    throw Invalid(
                        $"Expected a pinned Maven group:artifact:version, got '{value}'."
                    );
                if (platform != "android")
                    break;
                int colon = value.LastIndexOf(':');
                var module = value[..colon];
                var pin = value[(colon + 1)..];
                if (versions.TryGetValue(module, out var other) && other != pin)
                    throw Invalid(
                        $"Conflicting Maven versions for {module}: {other} from {sources[module + ":" + other].Min} and {pin}."
                    );
                versions[module] = pin;
                Source(value, file);
                break;
            case "IosPermission":
                if (!UsageKeys.ContainsKey(value))
                    throw Invalid($"Unknown iOS permission '{value}'.");
                if (platform == "ios")
                {
                    required.TryAdd(value, file);
                    Source(UsageKeys[value], file);
                }
                break;
            case "IosFramework":
                if (!Regex.IsMatch(value, @"\A[A-Za-z][A-Za-z0-9_]*\z"))
                    throw Invalid($"Invalid iOS framework name '{value}'.");
                if (platform == "ios")
                {
                    frameworks.Add(value);
                    Source(value, file);
                }
                break;
            default:
                string? permissionName = UsageKeys.Keys.FirstOrDefault(k => UsageName(k) == kind);
                if (permissionName is null)
                    throw Invalid($"Unknown declaration '{kind}'.");
                if (!isApp)
                    throw Invalid($"Only the application can supply {kind}.");
                if (platform != "ios")
                    break;
                try
                {
                    System.Xml.XmlConvert.VerifyXmlChars(value);
                }
                catch (System.Xml.XmlException e)
                {
                    throw Invalid(e.Message);
                }
                string key = UsageKeys[permissionName];
                if (!purposes.TryAdd(key, value))
                    throw Invalid($"Duplicate {kind}.");
                Source(key, file);
                break;
        }
    }

    private void Source(string key, string path)
    {
        if (!sources.TryGetValue(key, out var owners))
            sources[key] = owners = new(StringComparer.Ordinal);
        owners.Add(path);
    }

    private void ReadOverlay(string path)
    {
        var dict =
            XDocument.Load(path).Root?.Element("dict")
            ?? throw new InvalidDataException($"Expected a plist dictionary in {path}.");
        foreach (var key in dict.Elements("key"))
        {
            var name = key.Value;
            if (!purposes.ContainsKey(name) && !required.Keys.Any(k => UsageKeys[k] == name))
                continue;
            var value = key.ElementsAfterSelf().FirstOrDefault();
            if (
                value?.Name != "string"
                || string.IsNullOrWhiteSpace(value.Value)
                || (purposes.TryGetValue(name, out var existing) && existing != value.Value)
            )
                throw new InvalidDataException(
                    $"DNNATIVE003: Missing or conflicting {name} in {path} or its C# usage attribute."
                );
            purposes[name] = value.Value;
            Source(name, path);
        }
    }

    internal void MergeAndroid(XDocument document, bool preview = false)
    {
        var root = document.Root ?? throw new InvalidDataException("Expected Android manifest.");
        var names = preview
            ? permissions.Append("android.permission.INTERNET").Distinct()
            : permissions;
        foreach (var name in names.Reverse())
        {
            var existing = root.Elements("uses-permission")
                .Where(e => (string?)e.Attribute(Android + "name") == name)
                .ToList();
            if (existing.Count == 0)
                root.AddFirst(
                    new XElement("uses-permission", new XAttribute(Android + "name", name))
                );
            else if (
                existing.All(e =>
                    e.Attribute(Android + "maxSdkVersion") != null
                    || (string?)e.Attribute(XName.Get("node", "http://schemas.android.com/tools"))
                        == "remove"
                )
            )
                throw new InvalidDataException(
                    $"DNNATIVE003: {name} is limited or removed by the manifest."
                );
        }
    }

    internal void MergeIos(XElement dict)
    {
        foreach (var (key, value) in purposes)
        {
            var existing = dict.Elements("key").FirstOrDefault(k => k.Value == key);
            if (existing is null)
                dict.Add(new XElement("key", key), new XElement("string", value));
            else if (existing.ElementsAfterSelf().FirstOrDefault()?.Value != value)
                throw new InvalidDataException($"DNNATIVE003: Conflicting {key}.");
        }
    }

    internal string? PartialPlist(string directory)
    {
        if (purposes.Count == 0)
            return null;
        var dict = new XElement("dict");
        MergeIos(dict);
        var path = Path.Combine(directory, "DotNative.Permissions.plist");
        var text = new XElement("plist", new XAttribute("version", "1.0"), dict).ToString();
        if (!File.Exists(path) || File.ReadAllText(path) != text)
            File.WriteAllText(path, text);
        return path;
    }

    internal string Describe() =>
        JsonSerializer.Serialize(
            new
            {
                platform,
                permissions,
                usage = purposes,
                maven = Maven,
                frameworks,
                appleManifests = AppleManifests,
                sources,
            },
            new JsonSerializerOptions { WriteIndented = true }
        );
}
