using System.Text;

/// <summary>A named option. <see cref="ValueName"/> is null for boolean flags.</summary>
internal sealed record CliOption(
    string Name,
    string? ValueName,
    string Help,
    string[]? Allowed = null,
    bool Hidden = false
)
{
    internal bool IsFlag => ValueName is null;
}

internal sealed record CliPositional(
    string Name,
    string Help,
    bool Required = true,
    string[]? Allowed = null
);

/// <summary>Declarative command shape used for parsing, validation and help.</summary>
internal sealed record CliCommand(
    string Name,
    string Summary,
    CliPositional[] Positionals,
    CliOption[] Options,
    string[]? Examples = null,
    string? Details = null,
    bool Hidden = false
)
{
    internal string Usage
    {
        get
        {
            var text = new StringBuilder("dotnative ").Append(Name);
            foreach (var positional in Positionals)
            {
                var name = positional.Allowed is { Length: > 0 }
                    ? string.Join('|', positional.Allowed)
                    : $"<{positional.Name}>";
                text.Append(positional.Required ? $" {name}" : $" [{name}]");
            }
            if (Options.Any(option => !option.Hidden))
                text.Append(" [options]");
            return text.ToString();
        }
    }
}

/// <summary>Invalid invocation: reported with a pointer to the command's help (exit code 2).</summary>
internal sealed class CliUsageException(string message, string? command = null)
    : ArgumentException(message)
{
    internal string? Command { get; } = command;
}

internal sealed class CliArguments
{
    private readonly Dictionary<string, string?> _options;

    internal CliArguments(
        CliCommand command,
        IReadOnlyList<string> positionals,
        Dictionary<string, string?> options,
        bool help
    )
    {
        Command = command;
        Positionals = positionals;
        _options = options;
        HelpRequested = help;
    }

    internal CliCommand Command { get; }
    internal IReadOnlyList<string> Positionals { get; }
    internal bool HelpRequested { get; }

    internal string? Positional(int index) => index < Positionals.Count ? Positionals[index] : null;

    internal bool Has(string option) => _options.ContainsKey(option);

    internal string? Value(string option) => _options.GetValueOrDefault(option);

    internal IEnumerable<string> Present => _options.Keys;

    /// <summary>Rejects options that are valid for the command but not for the selected mode.</summary>
    internal void RejectAll(IEnumerable<string> options, string reason)
    {
        var present = options.Where(Has).ToArray();
        if (present.Length > 0)
            throw new CliUsageException(
                $"{string.Join(", ", present)} cannot be used {reason}.",
                Command.Name
            );
    }
}

internal static class CommandLine
{
    internal static readonly string[] HelpFlags = ["--help", "-h", "-?"];

    internal static CliArguments Parse(CliCommand command, IReadOnlyList<string> args)
    {
        var positionals = new List<string>();
        var options = new Dictionary<string, string?>(StringComparer.Ordinal);
        var help = false;
        var literal = false;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (literal || !arg.StartsWith('-') || arg == "-")
            {
                positionals.Add(arg);
                continue;
            }
            if (arg == "--")
            {
                literal = true;
                continue;
            }
            if (HelpFlags.Contains(arg))
            {
                help = true;
                continue;
            }
            var name = arg;
            string? inline = null;
            var equals = arg.IndexOf('=');
            if (arg.StartsWith("--", StringComparison.Ordinal) && equals > 2)
            {
                name = arg[..equals];
                inline = arg[(equals + 1)..];
            }
            var option =
                command.Options.FirstOrDefault(o => o.Name == name)
                ?? throw new CliUsageException(UnknownOption(command, name), command.Name);
            if (options.ContainsKey(option.Name))
                throw new CliUsageException(
                    $"Option {option.Name} was specified more than once.",
                    command.Name
                );
            string? value = null;
            if (option.IsFlag)
            {
                if (inline is not null)
                    throw new CliUsageException(
                        $"Option {option.Name} is a flag and does not take a value.",
                        command.Name
                    );
            }
            else if (inline is not null)
                value = inline;
            else if (i + 1 < args.Count && !IsOptionLike(args[i + 1]))
                value = args[++i];
            else
                throw new CliUsageException(
                    $"Option {option.Name} requires a value: {option.Name} <{option.ValueName}>.",
                    command.Name
                );
            if (value is not null)
            {
                if (value.Length == 0)
                    throw new CliUsageException(
                        $"Option {option.Name} requires a non-empty value.",
                        command.Name
                    );
                if (
                    option.Allowed is { Length: > 0 } allowed
                    && !allowed.Contains(value, StringComparer.OrdinalIgnoreCase)
                )
                    throw new CliUsageException(
                        $"Invalid value '{value}' for {option.Name}. Expected one of: {string.Join(", ", allowed)}.",
                        command.Name
                    );
            }
            options[option.Name] = value;
        }
        if (!help)
            ValidatePositionals(command, positionals);
        return new CliArguments(command, positionals, options, help);
    }

    private static void ValidatePositionals(CliCommand command, List<string> positionals)
    {
        if (positionals.Count > command.Positionals.Length)
            throw new CliUsageException(
                $"Unexpected argument '{positionals[command.Positionals.Length]}'.",
                command.Name
            );
        for (var i = 0; i < command.Positionals.Length; i++)
        {
            var spec = command.Positionals[i];
            if (i >= positionals.Count)
            {
                if (spec.Required)
                    throw new CliUsageException(
                        $"Missing {spec.Name}"
                            + (
                                spec.Allowed is { Length: > 0 }
                                    ? $" ({string.Join("|", spec.Allowed)})."
                                    : "."
                            ),
                        command.Name
                    );
                continue;
            }
            if (
                spec.Allowed is { Length: > 0 } allowed
                && !allowed.Contains(positionals[i], StringComparer.Ordinal)
            )
                throw new CliUsageException(
                    $"Invalid {spec.Name} '{positionals[i]}'. Expected one of: {string.Join(", ", allowed)}.",
                    command.Name
                );
        }
    }

    // Negative numbers are values; only "-x"/"--name" shaped tokens are options.
    private static bool IsOptionLike(string value) =>
        value.Length > 1 && value[0] == '-' && !char.IsDigit(value[1]);

    private static string UnknownOption(CliCommand command, string name)
    {
        var suggestion = command
            .Options.Where(o => !o.Hidden)
            .Select(o => (o.Name, Distance: Distance(o.Name, name)))
            .Where(pair => pair.Distance <= Math.Max(2, name.Length / 4))
            .OrderBy(pair => pair.Distance)
            .Select(pair => pair.Name)
            .FirstOrDefault();
        return $"Unknown option '{name}' for '{command.Name}'."
            + (suggestion is null ? "" : $" Did you mean {suggestion}?");
    }

    internal static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
            previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1)
                );
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }

    internal static string FormatHelp(CliCommand command)
    {
        var text = new StringBuilder();
        text.AppendLine(command.Summary).AppendLine();
        text.AppendLine("Usage:").AppendLine("  " + command.Usage);
        if (command.Positionals.Length > 0)
        {
            text.AppendLine().AppendLine("Arguments:");
            var width = command.Positionals.Max(p => p.Name.Length) + 2;
            foreach (var positional in command.Positionals)
                text.AppendLine(
                    "  "
                        + $"<{positional.Name}>".PadRight(width + 2)
                        + positional.Help
                        + (
                            positional.Required || positional.Help.Contains("optional")
                                ? ""
                                : " (optional)"
                        )
                );
        }
        var visible = command.Options.Where(o => !o.Hidden).ToArray();
        text.AppendLine().AppendLine("Options:");
        var labels = visible
            .Select(o => (Label: o.IsFlag ? o.Name : $"{o.Name} <{o.ValueName}>", Option: o))
            .Append(
                (
                    Label: "-h, --help",
                    Option: new CliOption("--help", null, "Show help for this command.")
                )
            )
            .ToArray();
        var column = labels.Max(l => l.Label.Length) + 2;
        foreach (var (label, option) in labels)
        {
            var help = option.Help;
            if (option.Allowed is { Length: > 0 } allowed && !help.Contains('|'))
                help += $" [{string.Join("|", allowed)}]";
            text.AppendLine("  " + label.PadRight(column) + help);
        }
        if (command.Details is { Length: > 0 } details)
            text.AppendLine().AppendLine(details.TrimEnd());
        if (command.Examples is { Length: > 0 } examples)
        {
            text.AppendLine().AppendLine("Examples:");
            foreach (var example in examples)
                text.AppendLine("  " + example);
        }
        return text.ToString().TrimEnd() + Environment.NewLine;
    }

    internal static string FormatOverview(IEnumerable<CliCommand> commands, string? footer = null)
    {
        var visible = commands.Where(c => !c.Hidden).ToArray();
        var text = new StringBuilder();
        text.AppendLine("dotnative - build, preview and diagnose DotNative applications")
            .AppendLine()
            .AppendLine("Usage:")
            .AppendLine("  dotnative <command> [arguments] [options]")
            .AppendLine()
            .AppendLine("Commands:");
        var column = visible.Max(c => c.Name.Length) + 2;
        foreach (var command in visible)
            text.AppendLine("  " + command.Name.PadRight(column) + command.Summary);
        text.AppendLine()
            .AppendLine("Run 'dotnative <command> --help' for the options of a command.");
        if (footer is { Length: > 0 })
            text.AppendLine().AppendLine(footer.TrimEnd());
        return text.ToString().TrimEnd() + Environment.NewLine;
    }
}
