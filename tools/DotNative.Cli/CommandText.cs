using System.Text;
using System.Text.RegularExpressions;

/// <summary>Formats a subprocess invocation for diagnostics: complete, copyable, secrets redacted.</summary>
internal static partial class CommandText
{
    internal const string Redacted = "***";

    // Property/option names whose values are credentials. Identity names such as
    // CodesignKey or AndroidSigningKeyAlias are not secrets and stay visible.
    [GeneratedRegex(
        @"(pass(word|phrase)?|secret|token|api[-_]?key|private[-_]?key|credential|auth)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex SecretName();

    // -p:Name=value, /p:Name=value, -property:Name=value, --name=value
    [GeneratedRegex(
        @"^(?<prefix>(?:[-/](?:p|property):)|--)(?<name>[A-Za-z0-9_.-]+)=(?<value>.*)$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline
    )]
    private static partial Regex Assignment();

    [GeneratedRegex(@"(?<scheme>[a-z][a-z0-9+.-]*://)[^/@\s:]+:[^/@\s]+@", RegexOptions.IgnoreCase)]
    private static partial Regex UrlCredentials();

    internal static string Format(string file, IEnumerable<string> args)
    {
        var text = new StringBuilder(Quote(file));
        var redactNext = false;
        foreach (var arg in args)
        {
            text.Append(' ');
            if (redactNext)
            {
                text.Append(Redacted);
                redactNext = false;
                continue;
            }
            text.Append(Quote(RedactArgument(arg)));
            // "--token value" / "-password value"
            redactNext =
                arg.StartsWith('-')
                && !arg.Contains('=')
                && !arg.Contains(':')
                && SecretName().IsMatch(arg);
        }
        return text.ToString();
    }

    internal static string RedactArgument(string arg)
    {
        var match = Assignment().Match(arg);
        if (match.Success && SecretName().IsMatch(match.Groups["name"].Value))
            return match.Groups["prefix"].Value + match.Groups["name"].Value + "=" + Redacted;
        return UrlCredentials().Replace(arg, m => m.Groups["scheme"].Value + Redacted + "@");
    }

    internal static string Quote(string value)
    {
        if (value.Length == 0)
            return "\"\"";
        if (value.All(c => char.IsLetterOrDigit(c) || "-_./:=+,@%^~".Contains(c)))
            return value;
        return OperatingSystem.IsWindows()
            ? "\"" + value.Replace("\"", "\\\"") + "\""
            : "'" + value.Replace("'", "'\\''") + "'";
    }
}
