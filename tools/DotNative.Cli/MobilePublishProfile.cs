using System.Xml.Linq;

// A deliberately bounded MSBuild publish profile: signing belongs to local/CI
// configuration, while the CLI owns runtime, packaging and release safety flags.
internal sealed record MobilePublishProfile(
    string Platform,
    IReadOnlyDictionary<string, string> Properties
)
{
    internal static MobilePublishProfile Load(string path, string platform)
    {
        if (platform is not ("ios" or "android"))
            throw new ArgumentException("Mobile publishing supports ios and android.");
        path = Path.GetFullPath(path);
        var root =
            XDocument.Load(path).Root ?? throw new InvalidDataException("Empty publish profile.");
        var allowed =
            platform == "ios"
                ? new[]
                {
                    "CodesignKey",
                    "CodesignProvision",
                    "CodesignEntitlements",
                    "ApplicationVersion",
                    "ApplicationDisplayVersion",
                }
                : new[]
                {
                    "AndroidSigningKeyStore",
                    "AndroidSigningKeyAlias",
                    "AndroidSigningStorePass",
                    "AndroidSigningKeyPass",
                    "ApplicationVersion",
                    "ApplicationDisplayVersion",
                };
        var values = new Dictionary<string, string>();
        if (
            root.Name != "Project"
            || root.HasAttributes
            || root.Elements().Any(e => e.Name != "PropertyGroup" || e.HasAttributes)
        )
            throw new InvalidDataException(
                "Use an unconditional Project/PropertyGroup publish profile without imports."
            );
        foreach (var property in root.Elements().SelectMany(e => e.Elements()))
        {
            var key = property.Name.LocalName;
            var value = property.Value.Trim();
            if (
                !allowed.Contains(key)
                || property.HasAttributes
                || property.HasElements
                || value.Length == 0
                || value.Contains("$(")
                || !values.TryAdd(key, value)
            )
                throw new InvalidDataException(
                    "Unsupported, empty or duplicate publish property: " + key
                );
        }
        string Required(string key) =>
            values.TryGetValue(key, out var value)
                ? value
                : throw new InvalidDataException("Publish profile requires " + key);
        void FilePath(string key, bool password = false)
        {
            var value = Required(key);
            if (password)
            {
                if (!value.StartsWith("file:", StringComparison.Ordinal))
                    throw new InvalidDataException(
                        key
                            + " must use file: so signing passwords are not exposed in arguments or logs."
                    );
                value = value[5..];
            }
            value = Path.GetFullPath(value, Path.GetDirectoryName(path)!);
            if (!File.Exists(value))
                throw new FileNotFoundException("Publish input not found: " + key, value);
            values[key] = (password ? "file:" : "") + value;
        }
        if (platform == "ios")
        {
            var key = Required("CodesignKey");
            if (
                !key.StartsWith("Apple Distribution:", StringComparison.Ordinal)
                && !key.StartsWith("iPhone Distribution:", StringComparison.Ordinal)
            )
                throw new InvalidDataException(
                    "Release publishing requires an explicit Apple Distribution signing identity; use run for development installs."
                );
            if (
                Required("CodesignProvision")
                    .Equals("Automatic", StringComparison.OrdinalIgnoreCase)
            )
                throw new InvalidDataException(
                    "Release publishing requires an explicit distribution provisioning profile."
                );
            if (values.ContainsKey("CodesignEntitlements"))
                FilePath("CodesignEntitlements");
        }
        else
        {
            FilePath("AndroidSigningKeyStore");
            if (
                Path.GetFileName(values["AndroidSigningKeyStore"])
                    .Equals("debug.keystore", StringComparison.OrdinalIgnoreCase)
            )
                throw new InvalidDataException("A debug keystore cannot sign a release package.");
            if (
                Required("AndroidSigningKeyAlias")
                    .Equals("androiddebugkey", StringComparison.OrdinalIgnoreCase)
            )
                throw new InvalidDataException(
                    "A debug signing alias cannot sign a release package."
                );
            FilePath("AndroidSigningStorePass", true);
            FilePath("AndroidSigningKeyPass", true);
        }
        return new(platform, values);
    }

    internal string[] BuildArguments() =>
        [
            .. Properties.Select(p => "-p:" + p.Key + "=" + p.Value),
            "-p:DebugSymbols=false",
            "-p:DebugType=None",
            .. Platform == "ios"
                ? new[]
                {
                    "-p:EnableCodeSigning=true",
                    "-p:BuildIpa=true",
                    "-p:ArchiveOnBuild=true",
                    "-p:ValidateXcodeVersion=true",
                    "-p:CodesignEntitlementsValidation=error",
                }
                : new[]
                {
                    "-p:AndroidKeyStore=true",
                    "-p:AndroidPackageFormats=aab",
                    "-p:AndroidPackageFormat=aab",
                },
        ];
}
