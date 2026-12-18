namespace DotNative.Studio;

internal sealed class ThemePreference(string directory)
{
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

    public bool Save(bool dark)
    {
        if (!Path.IsPathFullyQualified(directory))
            return false;
        var temp = FileName + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temp, dark ? "dark" : "light");
            File.Move(temp, FileName, true);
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
