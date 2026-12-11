namespace DotNative;

public enum PickerStyle : byte
{
    /// <summary>Drop-down menu (NSPopUpButton, UIButton menu, Spinner dropdown).</summary>
    Menu = 0,

    /// <summary>Spinning wheel on iOS (UIPickerView) and a dialog Spinner on Android; menu elsewhere.</summary>
    Wheel = 1,
}

/// <summary>
/// A controlled single-selection native picker. The native control shows
/// <see cref="SelectedIndex"/>; a user choice calls <see cref="OnChanged"/>.
/// </summary>
public sealed record Picker : Node, IStateStyled, ILayoutable
{
    public const int MaximumOptions = 10_000;

    public IReadOnlyList<string> Options { get; }

    /// <summary>Selected option index, or -1 to show <see cref="Placeholder"/>.</summary>
    public int SelectedIndex { get; }
    public Action<int> OnChanged { get; }
    public string Placeholder { get; init; } = "";
    public PickerStyle Presentation { get; init; } = PickerStyle.Menu;

    public Picker(IEnumerable<string> options, int selectedIndex, Action<int> onChanged)
    {
        ArgumentNullException.ThrowIfNull(options);
        var items = options.ToArray();
        if (items.Length > MaximumOptions)
            throw new ArgumentOutOfRangeException(nameof(options));
        foreach (var item in items)
            ArgumentNullException.ThrowIfNull(item, nameof(options));
        if (selectedIndex < -1 || selectedIndex >= items.Length)
            throw new ArgumentOutOfRangeException(nameof(selectedIndex));
        (Options, SelectedIndex, OnChanged) = (
            items,
            selectedIndex,
            onChanged ?? throw new ArgumentNullException(nameof(onChanged))
        );
    }

    internal bool SameOptions(Picker other) =>
        SelectedIndex == other.SelectedIndex
        && Presentation == other.Presentation
        && Placeholder == other.Placeholder
        && (ReferenceEquals(Options, other.Options) || Options.SequenceEqual(other.Options));
}

public enum DatePickerMode : byte
{
    Date = 0,
    Time = 1,
    DateTime = 2,
}

public enum DatePickerStyle : byte
{
    /// <summary>Compact field (iOS), text field and stepper (macOS), field + dialog (Android).</summary>
    Automatic = 0,

    /// <summary>Inline calendar/clock where the platform has one.</summary>
    Inline = 1,

    /// <summary>Spinning wheels where the platform has them.</summary>
    Wheels = 2,
}

/// <summary>
/// A controlled native date/time picker. Create it with <see cref="ForDate"/>,
/// <see cref="ForTime"/> or <see cref="ForDateTime"/>. Dates are calendar dates
/// (no time-zone shift), times have minute precision, and date-times are instants
/// reported in UTC.
/// </summary>
public sealed record DatePicker : Node, IStateStyled, ILayoutable
{
    private const long TicksPerMinute = TimeSpan.TicksPerMinute;

    public DatePickerMode Mode { get; }
    public DatePickerStyle Presentation { get; init; } = DatePickerStyle.Automatic;

    // Wire units: UTC ticks (date: whole UTC days) or minutes after midnight (time).
    internal long Value { get; }
    internal long? Minimum { get; }
    internal long? Maximum { get; }
    internal Action<long> Changed { get; }

    private DatePicker(
        DatePickerMode mode,
        long value,
        long? minimum,
        long? maximum,
        Action<long> changed
    )
    {
        if (minimum > maximum)
            throw new ArgumentOutOfRangeException(nameof(minimum));
        // Values outside the range are clamped, matching what native controls show.
        if (minimum is { } low && value < low)
            value = low;
        if (maximum is { } high && value > high)
            value = high;
        (Mode, Value, Minimum, Maximum, Changed) = (mode, value, minimum, maximum, changed);
    }

    public static DatePicker ForDate(
        DateOnly value,
        Action<DateOnly> onChanged,
        DateOnly? minimum = null,
        DateOnly? maximum = null
    )
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        return new(
            DatePickerMode.Date,
            DateTicks(value),
            minimum is { } min ? DateTicks(min) : null,
            maximum is { } max ? DateTicks(max) : null,
            ticks => onChanged(DateOnly.FromDateTime(new DateTime(ticks, DateTimeKind.Utc)))
        );
    }

    public static DatePicker ForTime(
        TimeOnly value,
        Action<TimeOnly> onChanged,
        TimeOnly? minimum = null,
        TimeOnly? maximum = null
    )
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        return new(
            DatePickerMode.Time,
            Minutes(value),
            minimum is { } min ? Minutes(min) : null,
            maximum is { } max ? Minutes(max) : null,
            minutes => onChanged(new TimeOnly(minutes * TicksPerMinute))
        );
    }

    public static DatePicker ForDateTime(
        DateTimeOffset value,
        Action<DateTimeOffset> onChanged,
        DateTimeOffset? minimum = null,
        DateTimeOffset? maximum = null
    )
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        return new(
            DatePickerMode.DateTime,
            value.UtcTicks,
            minimum?.UtcTicks,
            maximum?.UtcTicks,
            ticks => onChanged(new DateTimeOffset(ticks, TimeSpan.Zero))
        );
    }

    public DateOnly? DateValue =>
        Mode == DatePickerMode.Date
            ? DateOnly.FromDateTime(new DateTime(Value, DateTimeKind.Utc))
            : null;
    public TimeOnly? TimeValue =>
        Mode == DatePickerMode.Time ? new TimeOnly(Value * TicksPerMinute) : null;
    public DateTimeOffset? DateTimeValue =>
        Mode == DatePickerMode.DateTime ? new DateTimeOffset(Value, TimeSpan.Zero) : null;

    private static long DateTicks(DateOnly date) =>
        date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).Ticks;

    private static long Minutes(TimeOnly time) => time.Ticks / TicksPerMinute;

    internal long MaximumWireValue => Mode == DatePickerMode.Time ? 1439 : DateTime.MaxValue.Ticks;

    /// <summary>Validates and normalizes a native report; null rejects it.</summary>
    internal long? Accept(string text)
    {
        if (
            !long.TryParse(
                text,
                System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture,
                out long value
            )
            || value < 0
            || value > MaximumWireValue
        )
            return null;
        if (Mode == DatePickerMode.Date)
            value -= value % TimeSpan.TicksPerDay;
        return Math.Clamp(value, Minimum ?? 0, Maximum ?? MaximumWireValue);
    }

    internal bool SameOptions(DatePicker other) =>
        Mode == other.Mode
        && Presentation == other.Presentation
        && Value == other.Value
        && Minimum == other.Minimum
        && Maximum == other.Maximum;
}

/// <summary>A failed main-frame navigation.</summary>
public sealed record WebNavigationError(string Url, long Code, string Message);

/// <summary>
/// A native web view (WKWebView, android.webkit.WebView). Load a URL with the
/// constructor or an HTML string with <see cref="FromHtml"/>; the page reloads
/// only when the source changes. Not available on GTK, WinUI or Skia.
/// </summary>
public sealed record WebView : Node, ILayoutable, IVisualBox
{
    public Uri? Url { get; }
    public string? Html { get; }
    public Uri? BaseUrl { get; }
    public WebViewController? Controller { get; init; }

    /// <summary>
    /// Host allow-list for main-frame navigation (<c>example.com</c>,
    /// <c>*.example.com</c> or <c>*</c>). Null allows every navigation.
    /// </summary>
    public IReadOnlyList<string>? AllowedHosts { get; init; }

    /// <summary>Called for a navigation the allow-list denied; return true to load it once.</summary>
    public Func<Uri, bool>? OnNavigationBlocked { get; init; }
    public bool JavaScriptEnabled { get; init; } = true;

    /// <summary>Global name of the page's message bridge: <c>window.&lt;name&gt;.postMessage(string)</c>.</summary>
    public string BridgeName { get; init; } = "dotnative";

    /// <summary>
    /// Receives bridge messages. The bridge exists only while this is set. A web view
    /// from <see cref="FromHtml"/> needs an http(s) base URL to use it: pages without
    /// one load as <c>about:blank</c> and never get the bridge, so mounting such a view
    /// throws <see cref="ArgumentException"/>. If <see cref="AllowedHosts"/> is set,
    /// the page's host must also be allowed or the native side denies the bridge.
    /// </summary>
    public Action<string>? OnMessage { get; init; }
    public Action<Uri>? OnNavigationStarted { get; init; }
    public Action<Uri>? OnNavigationFinished { get; init; }
    public Action<WebNavigationError>? OnNavigationFailed { get; init; }
    public Action<Uri>? OnUrlChanged { get; init; }

    public WebView(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || url.Scheme is not ("http" or "https"))
            throw new ArgumentException("WebView URLs must be absolute http(s) URLs.", nameof(url));
        Url = url;
    }

    private WebView(string html, Uri? baseUrl)
    {
        if (
            baseUrl is not null
            && (!baseUrl.IsAbsoluteUri || baseUrl.Scheme is not ("http" or "https"))
        )
            throw new ArgumentException(
                "Base URLs must be absolute http(s) URLs.",
                nameof(baseUrl)
            );
        (Html, BaseUrl) = (html, baseUrl);
    }

    /// <summary>
    /// A web view that shows an HTML string. Pass an http(s) <paramref name="baseUrl"/>
    /// if the page needs the <see cref="OnMessage"/> bridge; without one the page is
    /// <c>about:blank</c> and the bridge is never provided.
    /// </summary>
    public static WebView FromHtml(string html, Uri? baseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        return new(html, baseUrl);
    }

    internal bool SameSource(WebView other) =>
        Url == other.Url && Html == other.Html && BaseUrl == other.BaseUrl;

    internal bool SamePolicy(WebView other) =>
        JavaScriptEnabled == other.JavaScriptEnabled
        && (
            ReferenceEquals(AllowedHosts, other.AllowedHosts)
            || (
                AllowedHosts is not null
                && other.AllowedHosts is not null
                && AllowedHosts.SequenceEqual(other.AllowedHosts)
            )
        );

    internal string Bridge => OnMessage is null ? "" : BridgeName;

    internal static bool ValidHostPattern(string pattern)
    {
        if (pattern == "*")
            return true;
        var name = pattern.StartsWith("*.", StringComparison.Ordinal) ? pattern[2..] : pattern;
        return name.Length is > 0 and <= 253
            && name.Split('.')
                .All(label =>
                    label.Length is > 0 and <= 63
                    && label.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')
                );
    }

    internal static bool ValidBridgeName(string name) =>
        name.Length is > 0 and <= 64
        && (char.IsAsciiLetter(name[0]) || name[0] is '_' or '$')
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '$');

    internal void Validate()
    {
        if (AllowedHosts is { } hosts)
        {
            if (hosts.Count > 256)
                throw new ArgumentOutOfRangeException(nameof(AllowedHosts));
            foreach (var host in hosts)
                if (host is null || !ValidHostPattern(host))
                    throw new ArgumentException(
                        $"Invalid allowed host '{host}'. Use lowercase names, '*.name' or '*'.",
                        nameof(AllowedHosts)
                    );
        }
        if (OnMessage is not null && Html is not null && BaseUrl is null)
            throw new ArgumentException(
                "WebView.FromHtml with OnMessage requires an http(s) base URL: pages without one load as about:blank and never get the message bridge. Pass one, e.g. WebView.FromHtml(html, new Uri(\"https://app.local/\")).",
                nameof(OnMessage)
            );
        if (!ValidBridgeName(BridgeName ?? ""))
            throw new ArgumentException(
                "BridgeName must be a JavaScript identifier.",
                nameof(BridgeName)
            );
    }
}

/// <summary>
/// Imperative access to one mounted <see cref="WebView"/>: script evaluation and
/// history commands. A controller can belong to only one mounted web view.
/// </summary>
public sealed class WebViewController
{
    private RenderHost? _host;
    private uint _id;

    /// <summary>How long <see cref="EvaluateJavaScriptAsync"/> waits for the page.</summary>
    public TimeSpan ScriptTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public bool IsAttached => _host is not null;

    internal void Attach(RenderHost host, uint id)
    {
        if (_host is not null && (!ReferenceEquals(_host, host) || _id != id))
            throw new InvalidOperationException(
                "A WebViewController can belong to only one mounted WebView."
            );
        (_host, _id) = (host, id);
    }

    internal void Detach(RenderHost host, uint id)
    {
        if (ReferenceEquals(_host, host) && _id == id)
            (_host, _id) = (null, 0);
    }

    private (RenderHost Host, uint Id) Target() =>
        _host is { } host
            ? (host, _id)
            : throw new InvalidOperationException("The WebView is not mounted.");

    /// <summary>
    /// Evaluates a script in the page's main frame and returns the JSON form of its
    /// result (<c>null</c> for undefined). Promises are not awaited.
    /// </summary>
    public Task<string> EvaluateJavaScriptAsync(
        string script,
        CancellationToken cancellation = default
    )
    {
        ArgumentNullException.ThrowIfNull(script);
        var (host, id) = Target();
        return host.EvaluateScript(id, script, ScriptTimeout, cancellation);
    }

    public void GoBack() => Send(0, "");

    public void GoForward() => Send(1, "");

    public void Reload() => Send(2, "");

    public void Stop() => Send(3, "");

    internal void LoadApproved(Uri url) => Send(4, url.AbsoluteUri);

    private void Send(byte command, string argument)
    {
        var (host, id) = Target();
        host.SendWebCommand(id, command, argument);
    }
}
