using System.Text.RegularExpressions;

internal static class AndroidLibraryGradle
{
    internal static string Rewrite(string source)
    {
        source = source.Replace("com.android.application", "com.android.library");
        // Apps can also apply these plugins conditionally when google-services.json exists.
        // Remove only the plugin statement, preserving the guard and any other work inside it.
        source = Regex.Replace(
            source,
            """^[ \t]*(?:id[ \t]+|apply[ \t]+plugin[ \t]*:[ \t]*)['"]com\.google\.(?:firebase\.crashlytics|gms\.google-services)['"][^\r\n;}]*""",
            "",
            RegexOptions.Multiline
        );
        return Regex.Replace(source, @"^\s*applicationId\s+[^\r\n]+", "", RegexOptions.Multiline);
    }
}
