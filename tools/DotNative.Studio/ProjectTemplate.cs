using Microsoft.CodeAnalysis.CSharp;

namespace DotNative.Studio;

internal static class ProjectTemplate
{
    private const string Prefix = "Starter/";

    private static bool Identifier(string part) =>
        part.Length > 0
        && char.IsAsciiLetter(part[0])
        && part.All(char.IsAsciiLetterOrDigit)
        && SyntaxFacts.GetKeywordKind(part) == SyntaxKind.None;

    internal static string Destination(string parent, string name, string appId)
    {
        if (!Path.IsPathFullyQualified(parent) || !Directory.Exists(parent))
            throw new InvalidDataException("Choose an existing parent folder.");
        if (
            name.Length is 0 or > 64
            || !name.Split('.').All(Identifier)
            || name.Split('.')[0].ToUpperInvariant() is "CON" or "AUX" or "PRN" or "NUL"
            || System.Text.RegularExpressions.Regex.IsMatch(
                name,
                @"^(COM|LPT)[0-9](\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase
            )
        )
            throw new InvalidDataException("Use a project name like MyApp or Team.MyApp.");
        if (appId.Length > 160 || !appId.Contains('.') || !appId.Split('.').All(Identifier))
            throw new InvalidDataException("Use an application ID like com.company.myapp.");
        var dest = Path.GetFullPath(Path.Combine(parent, name));
        if (Directory.Exists(dest) || File.Exists(dest))
            throw new InvalidDataException(
                "This destination already exists. Choose another name or folder."
            );
        return dest;
    }

    internal static string Create(string parent, string name, string appId)
    {
        var dest = Destination(parent, name, appId);
        var assembly = typeof(ProjectTemplate).Assembly;
        var temp = Path.Combine(parent, ".studio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            foreach (
                var resource in assembly
                    .GetManifestResourceNames()
                    .Where(r => r.StartsWith(Prefix, StringComparison.Ordinal))
            )
            {
                string file = Path.Combine(
                    temp,
                    resource[Prefix.Length..]
                        .Replace("AppName", name)
                        .Replace('/', Path.DirectorySeparatorChar)
                );
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using var source = assembly.GetManifestResourceStream(resource)!;
                if (file.EndsWith(".jar", StringComparison.Ordinal))
                {
                    using var output = File.Create(file);
                    source.CopyTo(output);
                }
                else
                {
                    using var input = new StreamReader(source);
                    File.WriteAllText(
                        file,
                        input
                            .ReadToEnd()
                            .Replace("DOTNATIVE_RENDERER_CHOICE", "native")
                            .Replace("AppName", name)
                            .Replace("com.example.dotnativeapp", appId)
                    );
                    if (
                        !OperatingSystem.IsWindows()
                        && (
                            file.EndsWith(".sh", StringComparison.Ordinal)
                            || Path.GetFileName(file) == "gradlew"
                        )
                    )
                        File.SetUnixFileMode(
                            file,
                            File.GetUnixFileMode(file) | UnixFileMode.UserExecute
                        );
                }
            }
            if (!File.Exists(Path.Combine(temp, name + ".csproj")))
                throw new InvalidDataException("Starter project is missing.");
            _ = new SourceProject(temp).Open("App.cs");
            Directory.Move(temp, dest);
            return Path.Combine(dest, name + ".csproj");
        }
        finally
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, true);
        }
    }
}
