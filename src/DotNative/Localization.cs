using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace DotNative;

/// <summary>CLDR plural categories.</summary>
public enum PluralCategory : byte
{
    Zero,
    One,
    Two,
    Few,
    Many,
    Other,
}

/// <summary>
/// CLDR cardinal plural rules, independent of ICU so they also work with
/// <c>InvariantGlobalization</c>. Covered: Arabic, Serbian/Croatian/Bosnian (Latin and
/// Cyrillic), Russian/Ukrainian/Belarusian, Polish, Czech/Slovak, Hebrew, French,
/// Portuguese, Spanish/Italian/German/English/Dutch/Nordic, and languages without
/// plural forms (Chinese, Japanese, Korean, Thai, Vietnamese, Indonesian, Malay, Turkish
/// is "one/other"). Unknown languages use the English rule.
/// </summary>
public static class PluralRules
{
    /// <summary>Category for <paramref name="number"/>; the decimal scale is significant (1.0 is not "one" in English).</summary>
    public static PluralCategory Select(string languageTag, decimal number)
    {
        ArgumentNullException.ThrowIfNull(languageTag);
        var n = Math.Abs(number);
        // CLDR operands: i integer digits, v visible fraction digit count, f visible fraction digits.
        var i = decimal.Truncate(n);
        int v = Scale(n);
        var f = v == 0 ? 0m : (n - i) * Pow10(v);
        long i10 = (long)(i % 10),
            i100 = (long)(i % 100),
            f10 = (long)(f % 10),
            f100 = (long)(f % 100);
        bool integer = n == i;
        switch (Language(languageTag))
        {
            case "ar":
                if (n == 0)
                    return PluralCategory.Zero;
                if (n == 1)
                    return PluralCategory.One;
                if (n == 2)
                    return PluralCategory.Two;
                long n100 = integer ? (long)(n % 100) : -1;
                if (n100 is >= 3 and <= 10)
                    return PluralCategory.Few;
                if (n100 is >= 11 and <= 99)
                    return PluralCategory.Many;
                return PluralCategory.Other;
            case "sr" or "hr" or "bs" or "sh":
                if ((v == 0 && i10 == 1 && i100 != 11) || (f10 == 1 && f100 != 11))
                    return PluralCategory.One;
                if (
                    (v == 0 && i10 is >= 2 and <= 4 && i100 is < 12 or > 14)
                    || (f10 is >= 2 and <= 4 && f100 is < 12 or > 14)
                )
                    return PluralCategory.Few;
                return PluralCategory.Other;
            case "ru" or "uk" or "be":
                if (v != 0)
                    return PluralCategory.Other;
                if (i10 == 1 && i100 != 11)
                    return PluralCategory.One;
                if (i10 is >= 2 and <= 4 && i100 is < 12 or > 14)
                    return PluralCategory.Few;
                return PluralCategory.Many;
            case "pl":
                if (v != 0)
                    return PluralCategory.Other;
                if (i == 1)
                    return PluralCategory.One;
                if (i10 is >= 2 and <= 4 && i100 is < 12 or > 14)
                    return PluralCategory.Few;
                return PluralCategory.Many;
            case "cs" or "sk":
                if (v != 0)
                    return PluralCategory.Many;
                if (i == 1)
                    return PluralCategory.One;
                return i is >= 2 and <= 4 ? PluralCategory.Few : PluralCategory.Other;
            case "he" or "iw":
                if ((i == 1 && v == 0) || (i == 0 && v != 0))
                    return PluralCategory.One;
                return i == 2 && v == 0 ? PluralCategory.Two : PluralCategory.Other;
            case "fr":
                if (i is 0 or 1)
                    return PluralCategory.One;
                return v == 0 && i != 0 && i % 1_000_000 == 0
                    ? PluralCategory.Many
                    : PluralCategory.Other;
            case "pt":
                if (i is 0 or 1)
                    return PluralCategory.One;
                return v == 0 && i != 0 && i % 1_000_000 == 0
                    ? PluralCategory.Many
                    : PluralCategory.Other;
            case "es" or "it" or "ca":
                if (n == 1 && v == 0)
                    return PluralCategory.One;
                return v == 0 && i != 0 && i % 1_000_000 == 0
                    ? PluralCategory.Many
                    : PluralCategory.Other;
            case "zh" or "ja" or "ko" or "th" or "vi" or "id" or "ms" or "lo" or "my" or "km":
                return PluralCategory.Other;
            case "tr" or "hu" or "el" or "bg" or "ka" or "kk" or "az":
                return n == 1 ? PluralCategory.One : PluralCategory.Other;
            default: // en, de, nl, sv, da, nb, fi, et and other "one: i = 1 and v = 0" languages.
                return i == 1 && v == 0 ? PluralCategory.One : PluralCategory.Other;
        }
    }

    public static PluralCategory Select(CultureInfo culture, decimal number) =>
        Select((culture ?? throw new ArgumentNullException(nameof(culture))).Name, number);

    private static int Scale(decimal value) => (decimal.GetBits(value)[3] >> 16) & 0xFF;

    private static decimal Pow10(int exponent)
    {
        decimal result = 1;
        for (int k = 0; k < exponent; k++)
            result *= 10;
        return result;
    }

    internal static string Language(string tag)
    {
        int dash = tag.IndexOfAny(['-', '_']);
        return (dash < 0 ? tag : tag[..dash]).ToLowerInvariant();
    }
}

/// <summary>One catalog value: a plain string or a set of CLDR plural forms.</summary>
public sealed class LocalizedString
{
    private readonly string?[] _forms;

    public LocalizedString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _forms = new string?[6];
        _forms[(int)PluralCategory.Other] = value;
    }

    public LocalizedString(IReadOnlyDictionary<PluralCategory, string> forms)
    {
        ArgumentNullException.ThrowIfNull(forms);
        if (!forms.ContainsKey(PluralCategory.Other))
            throw new ArgumentException("Plural forms require an \"other\" form.", nameof(forms));
        _forms = new string?[6];
        foreach (var (category, value) in forms)
        {
            if (!Enum.IsDefined(category))
                throw new ArgumentOutOfRangeException(nameof(forms));
            _forms[(int)category] = value ?? throw new ArgumentNullException(nameof(forms));
        }
        IsPlural = true;
    }

    public bool IsPlural { get; }

    /// <summary>The form for <paramref name="category"/>, falling back to "other".</summary>
    public string this[PluralCategory category] =>
        _forms[(int)category] ?? _forms[(int)PluralCategory.Other]!;

    public override string ToString() => this[PluralCategory.Other];
}

/// <summary>
/// Immutable string tables keyed by BCP-47 language tag. JSON input is parsed with
/// <see cref="Utf8JsonReader"/> (no reflection, trim and NativeAOT safe):
/// <code>{ "greeting": "Hello, {0}!", "items": { "one": "{0} item", "other": "{0} items" },
///   "settings": { "title": "Settings" } }</code>
/// An object whose keys are all CLDR categories (zero/one/two/few/many/other) and that
/// contains "other" is a plural entry; any other object is a group flattened with dots
/// ("settings.title").
/// </summary>
public sealed class StringCatalog
{
    private readonly FrozenDictionary<string, FrozenDictionary<string, LocalizedString>> _tables;

    public static StringCatalog Empty { get; } = new("en", []);

    /// <summary>Language used when no preferred language has a table.</summary>
    public string DefaultLanguage { get; }

    public IReadOnlyCollection<string> Languages => _tables.Keys;

    private StringCatalog(
        string defaultLanguage,
        Dictionary<string, Dictionary<string, LocalizedString>> tables
    )
    {
        DefaultLanguage = defaultLanguage;
        _tables = tables.ToFrozenDictionary(
            pair => pair.Key,
            pair => pair.Value.ToFrozenDictionary(StringComparer.Ordinal),
            StringComparer.OrdinalIgnoreCase
        );
    }

    public static Builder CreateBuilder(string defaultLanguage = "en") => new(defaultLanguage);

    /// <summary>
    /// Loads every embedded resource named <c>{prefix}{language}.json</c>. The DotNative
    /// build adds <c>Strings/*.json</c> as <c>DotNative.Strings.{language}.json</c>.
    /// </summary>
    public static StringCatalog FromEmbeddedResources(
        Assembly assembly,
        string defaultLanguage = "en",
        string prefix = "DotNative.Strings."
    )
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(prefix);
        var builder = CreateBuilder(defaultLanguage);
        foreach (var name in assembly.GetManifestResourceNames().Order(StringComparer.Ordinal))
        {
            if (
                !name.StartsWith(prefix, StringComparison.Ordinal)
                || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            )
                continue;
            var language = name[prefix.Length..^5];
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            builder.AddJson(language, memory.GetBuffer().AsSpan(0, (int)memory.Length));
        }
        return builder.Build();
    }

    /// <summary>Exact table lookup for one language tag (no fallback).</summary>
    public bool TryGet(string language, string key, out LocalizedString value)
    {
        value = null!;
        return _tables.TryGetValue(language, out var table) && table.TryGetValue(key, out value!);
    }

    internal bool HasLanguage(string language) => _tables.ContainsKey(language);

    /// <summary>Fallback chain: sr-Cyrl-RS, sr-Cyrl, sr; then the default language.</summary>
    internal IEnumerable<string> Chain(string language)
    {
        for (string? tag = language; tag is not null; tag = Parent(tag))
            if (_tables.ContainsKey(tag))
                yield return tag;
        if (!string.Equals(language, DefaultLanguage, StringComparison.OrdinalIgnoreCase))
            for (string? tag = DefaultLanguage; tag is not null; tag = Parent(tag))
                if (_tables.ContainsKey(tag))
                    yield return tag;
    }

    /// <summary>First preferred language with a table (or a parent with one).</summary>
    public string Match(IEnumerable<string> preferred)
    {
        ArgumentNullException.ThrowIfNull(preferred);
        foreach (var language in preferred)
            for (string? tag = language; tag is not null; tag = Parent(tag))
                if (_tables.ContainsKey(tag))
                    return language;
        return DefaultLanguage;
    }

    internal static string? Parent(string tag)
    {
        int dash = tag.LastIndexOf('-');
        return dash <= 0 ? null : tag[..dash];
    }

    public sealed class Builder
    {
        private readonly string _default;
        private readonly Dictionary<string, Dictionary<string, LocalizedString>> _tables = new(
            StringComparer.OrdinalIgnoreCase
        );
        private bool _built;

        internal Builder(string defaultLanguage) =>
            _default =
                LanguageTag.Normalize(defaultLanguage)
                ?? throw new ArgumentException("Invalid language tag.", nameof(defaultLanguage));

        public Builder Add(string language, string key, string value) =>
            Add(language, key, new LocalizedString(value));

        public Builder Add(string language, string key, LocalizedString value)
        {
            ObjectDisposedException.ThrowIf(_built, this);
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(value);
            Table(language)[key] = value;
            return this;
        }

        public Builder Add(string language, IEnumerable<KeyValuePair<string, string>> strings)
        {
            ArgumentNullException.ThrowIfNull(strings);
            foreach (var (key, value) in strings)
                Add(language, key, value);
            return this;
        }

        /// <summary>Parses one UTF-8 JSON table. Malformed input throws <see cref="FormatException"/>.</summary>
        public Builder AddJson(string language, ReadOnlySpan<byte> utf8)
        {
            ObjectDisposedException.ThrowIf(_built, this);
            var table = Table(language);
            var reader = new Utf8JsonReader(
                utf8,
                new JsonReaderOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                }
            );
            try
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                    throw new FormatException("A string table must be a JSON object.");
                ReadGroup(ref reader, "", table);
                if (reader.Read())
                    throw new FormatException("Trailing JSON content.");
            }
            catch (JsonException error)
            {
                throw new FormatException($"Invalid string table for {language}.", error);
            }
            return this;
        }

        public Builder AddJson(string language, string json) =>
            AddJson(
                language,
                Encoding.UTF8.GetBytes(json ?? throw new ArgumentNullException(nameof(json)))
            );

        public StringCatalog Build()
        {
            ObjectDisposedException.ThrowIf(_built, this);
            _built = true;
            return new(_default, _tables);
        }

        private Dictionary<string, LocalizedString> Table(string language)
        {
            var tag =
                LanguageTag.Normalize(language)
                ?? throw new ArgumentException("Invalid language tag.", nameof(language));
            if (!_tables.TryGetValue(tag, out var table))
                _tables.Add(tag, table = new(StringComparer.Ordinal));
            return table;
        }

        // Reader is positioned on StartObject; consumes through the matching EndObject.
        private static void ReadGroup(
            ref Utf8JsonReader reader,
            string prefix,
            Dictionary<string, LocalizedString> table
        )
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                string name = reader.GetString()!;
                if (name.Length == 0)
                    throw new FormatException("Empty string table key.");
                string key = prefix + name;
                reader.Read();
                switch (reader.TokenType)
                {
                    case JsonTokenType.String:
                        table[key] = new LocalizedString(reader.GetString()!);
                        break;
                    case JsonTokenType.StartObject:
                        var probe = reader;
                        if (TryReadPlural(ref probe, out var plural))
                        {
                            reader = probe;
                            table[key] = plural;
                        }
                        else
                            ReadGroup(ref reader, key + ".", table);
                        break;
                    default:
                        throw new FormatException(
                            $"String table value '{key}' must be a string or object."
                        );
                }
            }
        }

        private static bool TryReadPlural(ref Utf8JsonReader reader, out LocalizedString value)
        {
            value = null!;
            var forms = new Dictionary<PluralCategory, string>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var category = reader.GetString() switch
                {
                    "zero" => PluralCategory.Zero,
                    "one" => PluralCategory.One,
                    "two" => PluralCategory.Two,
                    "few" => PluralCategory.Few,
                    "many" => PluralCategory.Many,
                    "other" => PluralCategory.Other,
                    _ => (PluralCategory?)null,
                };
                if (category is null || !reader.Read() || reader.TokenType != JsonTokenType.String)
                    return false;
                forms[category.Value] = reader.GetString()!;
            }
            if (!forms.ContainsKey(PluralCategory.Other))
                return false;
            value = new LocalizedString(forms);
            return true;
        }
    }
}

/// <summary>BCP-47 helpers that do not depend on ICU culture data.</summary>
public static class LanguageTag
{
    /// <summary>Normalizes <c>sr_latn_rs</c> or <c>sr-Latn-RS.UTF-8</c> to <c>sr-Latn-RS</c>; null when invalid.</summary>
    public static string? Normalize(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return null;
        tag = tag.Trim();
        int cut = tag.IndexOfAny(['@', '.']);
        if (cut >= 0)
            tag = tag[..cut];
        var parts = tag.Replace('_', '-').Split('-');
        if (
            tag.Length > 85
            || parts.Any(p => p.Length is < 1 or > 8 || !p.All(char.IsAsciiLetterOrDigit))
            || parts[0].Length is < 2 or > 8
        )
            return null;
        for (int k = 0; k < parts.Length; k++)
            parts[k] =
                k == 0 ? parts[k].ToLowerInvariant()
                : parts[k].Length == 4 && parts[k].All(char.IsAsciiLetter)
                    ? char.ToUpperInvariant(parts[k][0]) + parts[k][1..].ToLowerInvariant()
                : parts[k].Length == 2 && parts[k].All(char.IsAsciiLetter)
                    ? parts[k].ToUpperInvariant()
                : parts[k];
        return string.Join('-', parts);
    }

    /// <summary>True for right-to-left scripts and languages whose default script is right-to-left.</summary>
    public static bool IsRightToLeft(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var parts = tag.Replace('_', '-').Split('-');
        foreach (var part in parts.Skip(1))
            if (part.Length == 4 && part.All(char.IsAsciiLetter))
                return part.ToLowerInvariant()
                    is "arab"
                        or "hebr"
                        or "thaa"
                        or "syrc"
                        or "nkoo"
                        or "adlm"
                        or "rohg";
        return parts[0].ToLowerInvariant()
            is "ar"
                or "he"
                or "iw"
                or "fa"
                or "ur"
                or "ps"
                or "yi"
                or "dv"
                or "ckb"
                or "sd"
                or "ug"
                or "syr";
    }

    /// <summary>
    /// Culture data for a tag. Returns the invariant culture when globalization is
    /// invariant or the culture is unknown, so formatting never throws.
    /// </summary>
    public static CultureInfo Culture(string tag)
    {
        for (
            string? candidate = tag;
            candidate is not null;
            candidate = StringCatalog.Parent(candidate)
        )
        {
            try
            {
                var culture = CultureInfo.GetCultureInfo(candidate);
                if (culture.Name.Length > 0 || candidate.Length == 0)
                    return culture;
            }
            catch (CultureNotFoundException) { }
        }
        return CultureInfo.InvariantCulture;
    }
}

/// <summary>
/// Platform locale report: the formatting locale, the user's preferred UI languages
/// and the OS layout direction.
/// </summary>
public sealed record SystemLocale(
    string Locale,
    IReadOnlyList<string> PreferredLanguages,
    FlowDirection Direction
)
{
    /// <summary>The .NET process culture, used until a platform reports its locale.</summary>
    public static SystemLocale FromCurrentCulture()
    {
        var name = LanguageTag.Normalize(CultureInfo.CurrentUICulture.Name) ?? "en";
        var format = LanguageTag.Normalize(CultureInfo.CurrentCulture.Name) ?? name;
        return new(
            format,
            [name],
            LanguageTag.IsRightToLeft(name) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
        );
    }

    /// <summary>Parses event 56: newline-separated tags (formatting locale first), direction 1/2.</summary>
    internal static SystemLocale? Parse(string text, float direction)
    {
        var tags = text.Split('\n')
            .Select(LanguageTag.Normalize)
            .OfType<string>()
            .Take(17)
            .ToArray();
        if (tags.Length == 0 || direction is not (1 or 2))
            return null;
        string[] preferred = tags.Length > 1 ? tags[1..] : [tags[0]];
        return new(
            tags[0],
            preferred,
            direction == 2 ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
        );
    }

    public bool Equals(SystemLocale? other) =>
        other is not null
        && Locale == other.Locale
        && Direction == other.Direction
        && PreferredLanguages.SequenceEqual(other.PreferredLanguages);

    public override int GetHashCode() =>
        HashCode.Combine(Locale, Direction, PreferredLanguages.Count);
}

/// <summary>
/// Immutable localization snapshot for one build: resolved UI language, formatting
/// culture, layout direction and strings. Read it with <see cref="Of"/>.
/// </summary>
public sealed class Localizer : IEquatable<Localizer>
{
    internal Localizer(
        StringCatalog strings,
        string language,
        CultureInfo culture,
        FlowDirection direction
    ) => (Strings, Language, Culture, Direction) = (strings, language, culture, direction);

    public static Localizer Default { get; } =
        new(StringCatalog.Empty, "en", CultureInfo.InvariantCulture, FlowDirection.LeftToRight);

    public StringCatalog Strings { get; }

    /// <summary>BCP-47 tag of the language strings and plural rules are resolved for.</summary>
    public string Language { get; }

    /// <summary>Number, date and currency formatting culture.</summary>
    public CultureInfo Culture { get; }

    /// <summary>Application layout direction (LeftToRight or RightToLeft).</summary>
    public FlowDirection Direction { get; }

    public bool IsRightToLeft => Direction == FlowDirection.RightToLeft;

    /// <summary>The nearest <see cref="LocaleScope"/> or the application localizer.</summary>
    public static Localizer Of(BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.TryGet<Localizer>(out var localizer) ? localizer : Default;
    }

    /// <summary>The string for <paramref name="key"/>, or the key itself when missing.</summary>
    public string this[string key] => Lookup(key)?.ToString() ?? key;

    /// <summary>Composite format of the template with this localizer's culture.</summary>
    public string Format(string key, params object?[] args) =>
        string.Format(Culture, this[key], args);

    /// <summary>
    /// Plural form for <paramref name="count"/> by the CLDR rules of <see cref="Language"/>.
    /// The count is argument {0}; <paramref name="args"/> follow as {1}, {2}, ...
    /// </summary>
    public string Plural(string key, decimal count, params object?[] args)
    {
        var value = Lookup(key);
        if (value is null)
            return key;
        var template = value[PluralRules.Select(Language, count)];
        return string.Format(Culture, template, [count, .. args]);
    }

    public string Plural(string key, int count, params object?[] args) =>
        Plural(key, (decimal)count, args);

    public bool Contains(string key) => Lookup(key) is not null;

    /// <summary>A copy for another language with the same catalog (for <see cref="LocaleScope"/>).</summary>
    public Localizer WithLanguage(string languageTag)
    {
        var tag =
            LanguageTag.Normalize(languageTag)
            ?? throw new ArgumentException("Invalid language tag.", nameof(languageTag));
        return new(
            Strings,
            tag,
            LanguageTag.Culture(tag),
            LanguageTag.IsRightToLeft(tag) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
        );
    }

    private LocalizedString? Lookup(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        foreach (var language in Strings.Chain(Language))
            if (Strings.TryGet(language, key, out var value))
                return value;
        return null;
    }

    public bool Equals(Localizer? other) =>
        other is not null
        && ReferenceEquals(Strings, other.Strings)
        && Language == other.Language
        && Culture.Name == other.Culture.Name
        && Direction == other.Direction;

    public override bool Equals(object? obj) => Equals(obj as Localizer);

    public override int GetHashCode() => HashCode.Combine(Language, Culture.Name, Direction);
}

/// <summary>Overrides the localizer (language, plural rules, formatting) for a subtree.</summary>
public sealed class LocaleScope(string languageTag, Element child) : Component
{
    private readonly string _language =
        LanguageTag.Normalize(languageTag)
        ?? throw new ArgumentException("Invalid language tag.", nameof(languageTag));
    private readonly Element _child = child ?? throw new ArgumentNullException(nameof(child));

    public override Element Build(BuildContext context) =>
        new ContextScope<Localizer>(Localizer.Of(context).WithLanguage(_language), _child);
}

/// <summary>
/// Application localization state. Follows the platform locale until
/// <see cref="SetLanguage"/> selects a language. Mutate on the UI thread; every change
/// re-renders the application and updates the global layout direction.
/// </summary>
public sealed class LocalizationService
{
    private StringCatalog _strings = StringCatalog.Empty;
    private SystemLocale _system = SystemLocale.FromCurrentCulture();
    private bool _systemReported;
    private string? _language;
    private FlowDirection _direction = FlowDirection.Inherit;

    public LocalizationService() => Current = Resolve();

    /// <summary>Raised after <see cref="Current"/> changed.</summary>
    public event Action<Localizer>? Changed;

    public Localizer Current { get; private set; }

    /// <summary>Sets CultureInfo.CurrentCulture/CurrentUICulture (and thread defaults) on change. Default true.</summary>
    public bool ApplyToCurrentThread { get; set; } = true;

    public StringCatalog Strings
    {
        get => _strings;
        set
        {
            _strings = value ?? throw new ArgumentNullException(nameof(value));
            Update();
        }
    }

    /// <summary>The latest platform locale report (or the process culture before one arrives).</summary>
    public SystemLocale System => _system;

    /// <summary>The application-selected language, or null when following the system.</summary>
    public string? SelectedLanguage => _language;

    /// <summary>Runtime language switch; null follows the system preferred languages again.</summary>
    public void SetLanguage(string? languageTag)
    {
        _language = languageTag is null
            ? null
            : LanguageTag.Normalize(languageTag)
                ?? throw new ArgumentException("Invalid language tag.", nameof(languageTag));
        Update();
    }

    /// <summary>Forces the application direction; Inherit derives it from the resolved language.</summary>
    public void SetDirection(FlowDirection direction)
    {
        if (!Enum.IsDefined(direction))
            throw new ArgumentOutOfRangeException(nameof(direction));
        _direction = direction;
        Update();
    }

    /// <summary>Applies a platform report (also used by custom hosts and tests).</summary>
    public void ReportSystemLocale(SystemLocale locale)
    {
        ArgumentNullException.ThrowIfNull(locale);
        _systemReported = true;
        if (locale.Equals(_system))
            return;
        _system = locale;
        Update();
    }

    internal bool HasSystemReport => _systemReported;

    private void Update()
    {
        var next = Resolve();
        if (next.Equals(Current))
            return;
        Current = next;
        if (ApplyToCurrentThread)
        {
            CultureInfo.CurrentCulture = next.Culture;
            CultureInfo.CurrentUICulture = LanguageTag.Culture(next.Language);
            CultureInfo.DefaultThreadCurrentCulture = next.Culture;
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture;
        }
        Changed?.Invoke(next);
    }

    private Localizer Resolve()
    {
        string language = _language ?? _strings.Match(_system.PreferredLanguages);
        // An explicit language also formats in that language; otherwise numbers and
        // dates follow the user's regional format locale.
        var culture = LanguageTag.Culture(_language ?? _system.Locale);
        var direction =
            _direction != FlowDirection.Inherit ? _direction
            : LanguageTag.IsRightToLeft(language) ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        return new(_strings, language, culture, direction);
    }
}

public static class LocalizationExtensions
{
    /// <summary>Opts an Image into horizontal mirroring when its resolved direction is RTL.</summary>
    public static Image MirrorInRtl(this Image image, bool value = true) =>
        image with
        {
            MirrorsInRtl = value,
        };

    /// <summary>Opts an Icon (for example a back arrow) into mirroring in RTL layouts.</summary>
    public static Icon MirrorInRtl(this Icon icon, bool value = true) =>
        icon with
        {
            MirrorsInRtl = value,
        };

    /// <summary>Uses <paramref name="strings"/> as the application's catalog.</summary>
    public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddStringCatalog(
        this Microsoft.Extensions.DependencyInjection.IServiceCollection services,
        StringCatalog strings
    )
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(strings);
        var localization = services
            .Where(d => d.ServiceType == typeof(LocalizationService))
            .Select(d => d.ImplementationInstance)
            .OfType<LocalizationService>()
            .LastOrDefault();
        if (localization is null)
            throw new InvalidOperationException(
                "AddStringCatalog requires the Localization service registered by DotNativeApplicationBuilder."
            );
        localization.Strings = strings;
        return services;
    }
}

internal static partial class NativeLocale
{
    [LibraryImport("core", EntryPoint = "dotnative_current_locale")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe partial nuint CurrentLocale(byte* buffer, nuint capacity);

    /// <summary>The platform report recorded before the first render, if any.</summary>
    internal static unsafe SystemLocale? TryRead()
    {
        try
        {
            Span<byte> buffer = stackalloc byte[1024];
            nuint length;
            fixed (byte* pointer = buffer)
                length = CurrentLocale(pointer, (nuint)buffer.Length);
            if (length is 0 or > 1024)
                return null;
            return SystemLocale.Parse(Encoding.UTF8.GetString(buffer[1..(int)length]), buffer[0]);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }
}
