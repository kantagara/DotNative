namespace DotNative.Studio;

internal sealed class ThemePreference(string directory)
{
    internal string? RecoveryDirectory =>
        Path.IsPathFullyQualified(directory) ? Path.Combine(directory, "Recovery") : null;
    internal string TempoPath =>
        Path.IsPathFullyQualified(directory)
            ? Path.Combine(directory, "Tempo", "App.cs")
            : throw new IOException("Missing Studio profile.");
    private string FileName => Path.Combine(directory, "theme.txt");

    internal static ThemePreference Current()
    {
        if (
            Environment.GetEnvironmentVariable("DOTNATIVE_STUDIO_PROFILE") is { } profile
            && Path.IsPathFullyQualified(profile)
        )
            return new(profile);
        var root = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify
        );
        return new(string.IsNullOrEmpty(root) ? "" : Path.Combine(root, "DotNative", "Studio"));
    }

    public bool? Load()
    {
        if (!Path.IsPathFullyQualified(directory))
            return null;
        try
        {
            if (new FileInfo(FileName).Length > 32)
                return null;
            return File.ReadAllText(FileName).Trim() switch
            {
                "dark" => true,
                "light" => false,
                _ => null,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string RecentFile => Path.Combine(directory, "recent.txt");

    internal string[] LoadRecent()
    {
        if (!Path.IsPathFullyQualified(directory))
            return [];
        try
        {
            if (new FileInfo(RecentFile).Length > 128 * 1024)
                return [];
            return File.ReadLines(RecentFile)
                .Where(p => Path.IsPathFullyQualified(p) && !p.Contains('\0'))
                .Distinct()
                .Take(20)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal bool SaveRecent(string[] paths) =>
        Write(RecentFile, string.Join("\n", paths.Where(p => p.IndexOfAny(['\r', '\n']) < 0)));

    private string OptionsPath => Path.Combine(directory, "editor.txt");

    public EditorOptions LoadOptions()
    {
        if (!Path.IsPathFullyQualified(directory))
            return default;
        try
        {
            if (
                new FileInfo(OptionsPath).Length <= 32
                && int.TryParse(File.ReadAllText(OptionsPath), out int bits)
                && bits is >= 0 and <= 7
            )
                return new((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return default;
    }

    public bool SaveOptions(EditorOptions options) =>
        Write(
            OptionsPath,
            (
                (options.Contrast ? 1 : 0)
                | (options.LargeText ? 2 : 0)
                | (options.HideGrid ? 4 : 0)
            ).ToString(System.Globalization.CultureInfo.InvariantCulture)
        );

    public bool Save(bool dark) => Write(FileName, dark ? "dark" : "light");

    private bool Write(string path, string value)
    {
        if (!Path.IsPathFullyQualified(directory))
            return false;
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temp, value);
            File.Move(temp, path, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            { }
            return false;
        }
    }
}
