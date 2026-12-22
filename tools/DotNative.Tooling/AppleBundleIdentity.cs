using System.IO.Compression;

namespace DotNative.Tooling;

internal static class AppleBundleIdentity
{
    internal static string Override(string id) => "-p:ApplicationId=" + id;

    internal static void Check(string path, string expected, string actual)
    {
        if (!string.Equals(expected, actual.TrimEnd('\r', '\n'), StringComparison.Ordinal))
            throw new InvalidDataException(
                $"DNAPPLE001: Expected iOS bundle identifier '{expected}', found '{actual.TrimEnd('\r', '\n')}' in {path}. Check --application-id, ApplicationId and CFBundleIdentifier before installing or publishing."
            );
    }

    internal static async Task CheckArchive(
        string package,
        string expected,
        Func<string, Task<string>> readId
    )
    {
        using var ipa = ZipFile.OpenRead(package);
        var manifests = ipa
            .Entries.Where(entry =>
                entry.FullName.Split('/') is ["Payload", var app, "Info.plist"]
                && app.EndsWith(".app", StringComparison.Ordinal)
            )
            .Take(2)
            .ToArray();
        if (manifests.Length != 1)
            throw new InvalidDataException(
                $"DNAPPLE001: Expected one Payload/*.app/Info.plist in {package}."
            );
        // plutil reads both binary and XML plists. Never unpack the rest of the IPA.
        var temporary = Path.GetTempFileName();
        try
        {
            manifests[0].ExtractToFile(temporary, overwrite: true);
            Check(package, expected, await readId(temporary));
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
