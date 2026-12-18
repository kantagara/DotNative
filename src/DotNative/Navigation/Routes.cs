using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace DotNative;

/// <summary>A named route: a path pattern such as <c>/product/{id:int}</c> mapped to a
/// screen type. Parameter constraints: <c>int</c>, <c>long</c>, <c>double</c>, <c>bool</c>,
/// <c>guid</c>, <c>alpha</c>; untyped parameters are strings. A final <c>{*rest}</c>
/// captures the remaining path.</summary>
public sealed class RouteDefinition
{
    private enum SegmentKind
    {
        Literal,
        Parameter,
        CatchAll,
    }

    private readonly record struct Segment(SegmentKind Kind, string Text, string? Constraint);

    private static readonly string[] Constraints =
    [
        "int",
        "long",
        "double",
        "bool",
        "guid",
        "alpha",
    ];

    private readonly Segment[] _segments;

    internal RouteDefinition(
        string pattern,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
            Type screenType,
        string? title,
        Func<RouteMatch, object?>? arguments
    )
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(screenType);
        if (!typeof(Component).IsAssignableFrom(screenType) || screenType.IsAbstract)
            throw new ArgumentException(
                "Routes must map to a concrete Component.",
                nameof(screenType)
            );
        Pattern = pattern;
        ScreenType = screenType;
        Title = title;
        Arguments = arguments;
        _segments = Parse(pattern);
        // More literal and typed segments win over looser patterns.
        Specificity = _segments.Sum(segment =>
            segment.Kind switch
            {
                SegmentKind.Literal => 4,
                SegmentKind.Parameter when segment.Constraint is not null => 3,
                SegmentKind.Parameter => 2,
                _ => 0,
            }
        );
    }

    public string Pattern { get; }

    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
    public Type ScreenType { get; }

    public string? Title { get; }

    /// <summary>Builds screen arguments from a matched location (deep links and
    /// <see cref="Navigator.PushRouteAsync(string, object?)"/> without explicit arguments).</summary>
    public Func<RouteMatch, object?>? Arguments { get; }

    internal int Specificity { get; }

    private static Segment[] Parse(string pattern)
    {
        if (!pattern.StartsWith('/') || pattern.IndexOfAny(['?', '#', '\\']) >= 0)
            throw new ArgumentException($"Invalid route pattern '{pattern}'.", nameof(pattern));
        if (pattern == "/")
            return [];
        var parts = pattern[1..].TrimEnd('/').Split('/');
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var segments = new Segment[parts.Length];
        for (int i = 0; i < parts.Length; ++i)
        {
            var part = parts[i];
            if (part.Length == 0)
                throw new ArgumentException(
                    $"Empty segment in route '{pattern}'.",
                    nameof(pattern)
                );
            if (part.StartsWith('{') && part.EndsWith('}'))
            {
                var body = part[1..^1];
                bool catchAll = body.StartsWith('*');
                if (catchAll)
                {
                    body = body[1..];
                    if (i != parts.Length - 1)
                        throw new ArgumentException("A catch-all must be last.", nameof(pattern));
                }
                var colon = body.IndexOf(':');
                var name = colon < 0 ? body : body[..colon];
                var constraint = colon < 0 ? null : body[(colon + 1)..].ToLowerInvariant();
                if (
                    !IsIdentifier(name)
                    || !names.Add(name)
                    || (constraint is not null && (catchAll || !Constraints.Contains(constraint)))
                )
                    throw new ArgumentException($"Invalid parameter '{part}'.", nameof(pattern));
                segments[i] = new(
                    catchAll ? SegmentKind.CatchAll : SegmentKind.Parameter,
                    name,
                    constraint
                );
            }
            else if (part.IndexOfAny(['{', '}']) >= 0)
                throw new ArgumentException($"Invalid segment '{part}'.", nameof(pattern));
            else
                segments[i] = new(SegmentKind.Literal, Uri.UnescapeDataString(part), null);
        }
        return segments;
    }

    private static bool IsIdentifier(string name) =>
        name.Length is > 0 and <= 64
        && (char.IsAsciiLetter(name[0]) || name[0] == '_')
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    internal bool TryMatch(
        string[] path,
        string location,
        IReadOnlyDictionary<string, string> query,
        [NotNullWhen(true)] out RouteMatch? match
    )
    {
        match = null;
        bool catchAll = _segments.Length > 0 && _segments[^1].Kind == SegmentKind.CatchAll;
        if (catchAll ? path.Length < _segments.Length : path.Length != _segments.Length)
            return false;
        var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _segments.Length; ++i)
        {
            var segment = _segments[i];
            if (segment.Kind == SegmentKind.CatchAll)
            {
                values[segment.Text] = string.Join('/', path[i..]);
                break;
            }
            var value = path[i];
            if (segment.Kind == SegmentKind.Literal)
            {
                if (!string.Equals(segment.Text, value, StringComparison.OrdinalIgnoreCase))
                    return false;
                continue;
            }
            if (!TryConvert(value, segment.Constraint, out var converted))
                return false;
            values[segment.Text] = converted;
        }
        match = new RouteMatch(this, location, values, query);
        return true;
    }

    private static bool TryConvert(string value, string? constraint, out object converted)
    {
        var culture = CultureInfo.InvariantCulture;
        bool ok;
        switch (constraint)
        {
            case null:
                converted = value;
                return value.Length > 0;
            case "int":
                ok = int.TryParse(value, NumberStyles.AllowLeadingSign, culture, out var i);
                converted = i;
                return ok;
            case "long":
                ok = long.TryParse(value, NumberStyles.AllowLeadingSign, culture, out var l);
                converted = l;
                return ok;
            case "double":
                ok =
                    double.TryParse(value, NumberStyles.Float, culture, out var d)
                    && double.IsFinite(d);
                converted = d;
                return ok;
            case "bool":
                ok = bool.TryParse(value, out var b);
                converted = b;
                return ok;
            case "guid":
                ok = Guid.TryParse(value, out var g);
                converted = g;
                return ok;
            case "alpha":
                converted = value;
                return value.Length > 0 && value.All(char.IsAsciiLetter);
            default:
                converted = value;
                return false;
        }
    }
}

/// <summary>A concrete location matched against a <see cref="RouteDefinition"/>.</summary>
public sealed class RouteMatch
{
    internal RouteMatch(
        RouteDefinition route,
        string location,
        IReadOnlyDictionary<string, object> values,
        IReadOnlyDictionary<string, string> query
    )
    {
        Route = route;
        Location = location;
        Values = values;
        Query = query;
    }

    public RouteDefinition Route { get; }

    /// <summary>Normalized path and query, suitable for state restoration.</summary>
    public string Location { get; }

    /// <summary>Typed path parameters (int, long, double, bool, Guid or string).</summary>
    public IReadOnlyDictionary<string, object> Values { get; }

    public IReadOnlyDictionary<string, string> Query { get; }

    public T Get<T>(string name) => (T)Values[name];

    public bool TryGet<T>(string name, [MaybeNullWhen(false)] out T value)
    {
        if (Values.TryGetValue(name, out var raw) && raw is T typed)
        {
            value = typed;
            return true;
        }
        value = default;
        return false;
    }
}

/// <summary>Route table for named navigation, deep links and stack restoration.
/// Configure it during startup; it is read on the UI thread afterwards.</summary>
public sealed class RouteTable
{
    private const int MaximumSegments = 64;
    private const int MaximumDepth = 16;
    private const int MaximumQuery = 64;
    private readonly List<RouteDefinition> _routes = [];

    public IReadOnlyList<RouteDefinition> Routes => _routes;

    /// <summary>Custom URI schemes accepted for deep links (for example <c>myapp</c>).
    /// <c>myapp://product/42</c> and <c>myapp:///product/42</c> both open <c>/product/42</c>.</summary>
    public ISet<string> Schemes { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Hosts accepted for http/https universal links and Android App Links.</summary>
    public ISet<string> Hosts { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public RouteTable Map<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TScreen
    >(string pattern, string? title = null, Func<RouteMatch, object?>? arguments = null)
        where TScreen : Component => Map(pattern, typeof(TScreen), title, arguments);

    public RouteTable Map(
        string pattern,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
            Type screenType,
        string? title = null,
        Func<RouteMatch, object?>? arguments = null
    )
    {
        var route = new RouteDefinition(pattern, screenType, title, arguments);
        if (
            _routes.Any(x =>
                string.Equals(x.Pattern, route.Pattern, StringComparison.OrdinalIgnoreCase)
            )
        )
            throw new ArgumentException($"Route '{pattern}' is already mapped.", nameof(pattern));
        _routes.Add(route);
        return this;
    }

    /// <summary>Matches an in-app location such as <c>/product/42?tab=reviews</c>.</summary>
    public bool TryMatch(string location, [NotNullWhen(true)] out RouteMatch? match)
    {
        match = null;
        if (string.IsNullOrEmpty(location) || location.Length > 16384 || !location.StartsWith('/'))
            return false;
        var fragment = location.IndexOf('#');
        if (fragment >= 0)
            location = location[..fragment];
        var question = location.IndexOf('?');
        var path = question < 0 ? location : location[..question];
        var query = question < 0 ? "" : location[(question + 1)..];
        if (!TrySplit(path, out var segments) || !TryParseQuery(query, out var values))
            return false;
        return TryMatch(segments, values, out match);
    }

    /// <summary>Parses an untrusted deep link into the stack it opens: every mapped
    /// ancestor path (including <c>/</c>) below the full path. Returns false for foreign
    /// schemes/hosts, malformed input or a path whose last segment is not mapped.</summary>
    public bool TryResolveStack(
        string uri,
        [NotNullWhen(true)] out IReadOnlyList<RouteMatch>? stack
    )
    {
        stack = null;
        if (
            string.IsNullOrWhiteSpace(uri)
            || uri.Length > 16384
            || !TryExtractPath(uri, out var path, out var query)
        )
            return false;
        if (!TrySplit(path, out var segments) || !TryParseQuery(query, out var values))
            return false;
        var result = new List<RouteMatch>();
        var empty = new Dictionary<string, string>();
        for (int count = 0; count <= segments.Length; ++count)
        {
            bool last = count == segments.Length;
            if (TryMatch(segments[..count], last ? values : empty, out var match))
                result.Add(match);
            else if (last)
                return false;
        }
        if (result.Count > MaximumDepth)
            result.RemoveRange(0, result.Count - MaximumDepth);
        stack = result;
        return true;
    }

    private bool TryMatch(
        string[] segments,
        IReadOnlyDictionary<string, string> query,
        [NotNullWhen(true)] out RouteMatch? match
    )
    {
        match = null;
        var location = new StringBuilder("/");
        location.AppendJoin('/', segments.Select(Uri.EscapeDataString));
        if (query.Count != 0)
        {
            location.Append('?');
            location.AppendJoin(
                '&',
                query.Select(pair =>
                    Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)
                )
            );
        }
        var text = location.ToString();
        foreach (var route in _routes)
            if (
                route.TryMatch(segments, text, query, out var candidate)
                && (match is null || route.Specificity > match.Route.Specificity)
            )
                match = candidate;
        return match is not null;
    }

    private bool TryExtractPath(string uri, out string path, out string query)
    {
        path = query = "";
        if (uri.StartsWith('/') && !uri.StartsWith("//", StringComparison.Ordinal))
        {
            var fragment = uri.IndexOf('#');
            if (fragment >= 0)
                uri = uri[..fragment];
            var question = uri.IndexOf('?');
            path = question < 0 ? uri : uri[..question];
            query = question < 0 ? "" : uri[(question + 1)..];
            return true;
        }
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
            return false;
        query = parsed.Query.TrimStart('?');
        if (parsed.Scheme is "http" or "https")
        {
            if (!Hosts.Contains(parsed.Host))
                return false;
            path = parsed.AbsolutePath;
            return true;
        }
        if (!Schemes.Contains(parsed.Scheme))
            return false;
        // myapp://product/42 → /product/42; myapp:///product/42 → /product/42.
        path = string.IsNullOrEmpty(parsed.Host)
            ? parsed.AbsolutePath
            : "/" + parsed.Host + parsed.AbsolutePath;
        return true;
    }

    private static bool TrySplit(string path, out string[] segments)
    {
        segments = [];
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > MaximumSegments)
            return false;
        try
        {
            segments = parts.Select(Uri.UnescapeDataString).ToArray();
        }
        catch (UriFormatException)
        {
            return false;
        }
        // Decoded separators or control characters cannot address a route.
        return !segments.Any(segment =>
            segment.Length == 0 || segment.Contains('/') || segment.Any(char.IsControl)
        );
    }

    private static bool TryParseQuery(string query, out IReadOnlyDictionary<string, string> values)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        values = result;
        if (query.Length == 0)
            return true;
        var pairs = query.Split('&', StringSplitOptions.RemoveEmptyEntries);
        if (pairs.Length > MaximumQuery)
            return false;
        foreach (var pair in pairs)
        {
            var equals = pair.IndexOf('=');
            var key = equals < 0 ? pair : pair[..equals];
            var value = equals < 0 ? "" : pair[(equals + 1)..];
            try
            {
                key = Uri.UnescapeDataString(key.Replace('+', ' '));
                value = Uri.UnescapeDataString(value.Replace('+', ' '));
            }
            catch (UriFormatException)
            {
                return false;
            }
            if (key.Length == 0)
                return false;
            result[key] = value;
        }
        return true;
    }
}

/// <summary>Per-screen navigation context, injectable into screen constructors and
/// their scoped services. Arguments are the object passed to a push/present call, or
/// built by the route's argument binder.</summary>
public sealed class RouteContext
{
    internal static readonly RouteContext Empty = new(null, null);

    internal RouteContext(RouteMatch? match, object? arguments)
    {
        Match = match;
        Arguments = arguments;
    }

    public RouteMatch? Match { get; }
    public string? Location => Match?.Location;
    public object? Arguments { get; }

    public T GetArguments<T>() =>
        Arguments is T typed
            ? typed
            : throw new InvalidCastException(
                $"Route arguments are {Arguments?.GetType().Name ?? "null"}, not {typeof(T).Name}."
            );
}

internal sealed class RouteContextHolder
{
    public RouteContext Context { get; set; } = RouteContext.Empty;
}
