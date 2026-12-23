namespace DotNative;

public sealed class FocusNode : ReactiveSource
{
    private uint _revision;
    private bool _requested;
    private (int Start, int End)? _selection;

    /// <summary>Focus a desktop text field and place the caret at a UTF-16 offset.</summary>
    public void RequestCaret(int offset) => RequestSelection(offset, 0);

    /// <summary>Focus a desktop text field and select a UTF-16 range once. Offsets
    /// past the current text are clamped. Mobile hosts receive only the focus request.</summary>
    public void RequestSelection(int start, int length)
    {
        // SetControl stores these offsets in binary32, exact through 2^24.
        const int limit = 1 << 24;
        if (start < 0 || start > limit)
            throw new ArgumentOutOfRangeException(nameof(start));
        if (length < 0 || length > limit - start)
            throw new ArgumentOutOfRangeException(nameof(length));
        Request(true, (start, start + length));
    }

    public void RequestFocus() => Request(true);

    public void Unfocus() => Request(false);

    private void Request(bool value, (int Start, int End)? selection = null)
    {
        VerifyCanWrite();
        _selection = selection;
        _requested = value;
        _revision = checked(_revision + 1);
        PublishChange();
    }

    internal (uint Revision, bool Requested, (int Start, int End)? Selection) Read()
    {
        TrackRead();
        return (_revision, _requested, _selection);
    }
}

public sealed record TextField : Node, IStateStyled, ILayoutable, IVisualBox, IPaddable, ITextual
{
    public string Value { get; }
    public Action<string> OnChanged { get; }
    public string Placeholder { get; init; } = "";
    public FocusNode? Focus { get; init; }
    public Action<bool>? OnFocusChanged { get; init; }
    public TextInputOptions Input { get; init; } = TextInputOptions.Default;

    /// <summary>Called on a native keyboard action. Next/focus traversal is controlled by the app.</summary>
    public Action<string>? OnSubmitted { get; init; }

    /// <summary>Reads the current value during Build and writes edits to the same state.</summary>
    public TextField(State<string> value)
        : this(
            (value ?? throw new ArgumentNullException(nameof(value))).Value,
            text => value.Value = text
        ) { }

    public TextField(string value, Action<string> onChanged) =>
        (Value, OnChanged) = (
            value ?? throw new ArgumentNullException(nameof(value)),
            onChanged ?? throw new ArgumentNullException(nameof(onChanged))
        );
}

public sealed record Switch : Node, IStateStyled, ILayoutable
{
    public bool Value { get; }
    public Action<bool> OnChanged { get; }

    public Switch(bool value, Action<bool> onChanged) =>
        (Value, OnChanged) = (
            value,
            onChanged ?? throw new ArgumentNullException(nameof(onChanged))
        );
}

public sealed record Slider : Node, IStateStyled, ILayoutable
{
    public float Value { get; }
    public float Minimum { get; }
    public float Maximum { get; }
    public Action<float> OnChanged { get; }

    public Slider(float value, Action<float> onChanged, float minimum = 0, float maximum = 1)
    {
        if (
            !float.IsFinite(value)
            || !float.IsFinite(minimum)
            || !float.IsFinite(maximum)
            || maximum <= minimum
            || value < minimum
            || value > maximum
        )
            throw new ArgumentOutOfRangeException(nameof(value));
        (Value, Minimum, Maximum, OnChanged) = (
            value,
            minimum,
            maximum,
            onChanged ?? throw new ArgumentNullException(nameof(onChanged))
        );
    }
}

public enum NestedScrollMode : byte
{
    Chain = 0,
    Contain = 1,
}

public sealed record ScrollView : ContainerNode
{
    internal bool Virtualized { get; init; }

    /// <summary>The scrolling axis, independent of the child layout direction.</summary>
    public Axis ScrollAxis { get; init; } = Axis.Vertical;
    public ScrollController? Controller { get; init; }
    public Action<ScrollMetrics>? OnScrolled { get; init; }
    public Action<float>? OnTapped { get; init; }
    public Action<bool>? OnDraggingChanged { get; init; }
    public Action<float>? OnFling { get; init; }

    /// <summary>Android gesture policy; vertical scrolling also supports nested fling transfer. Defaults to Contain.</summary>
    public NestedScrollMode NestedScrolling { get; init; } = NestedScrollMode.Contain;

    /// <summary>Pull-to-refresh (vertical only); the native control ends when the task completes.</summary>
    public Func<Task>? OnRefresh { get; init; }

    // One content node owns the scrollable extent; Taffy lays it out naturally.
    public ScrollView(Element child)
        : base(child) { }

    /// <summary>Pull-to-refresh (vertical only); the native control ends when the task completes.</summary>
    public ScrollView WithRefresh(Func<Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return this with { OnRefresh = handler };
    }
}

public sealed class ImageSource
{
    internal byte[] Data { get; }

    private ImageSource(byte[] data) => Data = data;

    public static ImageSource FromBytes(ReadOnlySpan<byte> encoded)
    {
        if (encoded.Length == 0 || encoded.Length > 8 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(encoded));
        return new(encoded.ToArray());
    }

    public static async Task<ImageSource> FromFileAsync(
        string path,
        CancellationToken cancellation = default
    ) => FromBytes(await File.ReadAllBytesAsync(path, cancellation));
}

public enum ImageFit : byte
{
    Contain,
    Cover,
    Fill,
    None,
    ScaleDown,
}

public static class ImageStyling
{
    /// <summary>Colors the image alpha mask; null restores original colors.</summary>
    public static Image TintColor(this Image image, Color? value) =>
        image with
        {
            ImageTint = value,
        };

    /// <summary>Fits the image inside its layout box. Intrinsic measurement is unchanged.</summary>
    public static Image Fit(this Image image, ImageFit value)
    {
        if (!Enum.IsDefined(value))
            throw new ArgumentOutOfRangeException(nameof(value));
        return image with { ImageFit = value };
    }
}

public sealed record Image(ImageSource Source) : Node, ILayoutable, IVisualBox
{
    public ImageFit ImageFit { get; internal init; }
    public Color? ImageTint { get; internal init; }

    /// <summary>Flip horizontally when the resolved layout direction is RTL. See <c>MirrorInRtl()</c>.</summary>
    public bool MirrorsInRtl { get; internal init; }
}

public enum IconName
{
    Star,
    Check,
    Info,
}

/// <summary>
/// A layout slot filled by a plugin-created native view. Width and height come
/// from layout. An unregistered <see cref="ViewType"/> stays an empty rectangle.
/// Apple and GTK plugins register through <c>dotnative_register_platform_view</c>.
/// Android uses <c>NativeHost.registerPlatformView</c>. Windows uses
/// <c>DotNative.WinUI.PlatformViews.Register</c>.
/// </summary>
public sealed record PlatformView : Node, ILayoutable, IVisualBox
{
    public string ViewType { get; }

    public PlatformView(string viewType)
    {
        ArgumentNullException.ThrowIfNull(viewType);
        if (
            viewType.Length is < 1 or > 64
            || viewType.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-')
            )
        )
            throw new ArgumentException(
                "Platform view type must be 1-64 ASCII letters, digits, '.', '_' or '-'.",
                nameof(viewType)
            );
        ViewType = viewType;
    }
}

public sealed record Icon : Node, ILayoutable, IVisualBox, ITintable
{
    public IconName Name { get; }

    public Icon(IconName name)
    {
        if (!Enum.IsDefined(name))
            throw new ArgumentOutOfRangeException(nameof(name));
        Name = name;
        Layout = new(Width: 24, Height: 24);
    }

    /// <summary>Flip horizontally when the resolved layout direction is RTL. See <c>MirrorInRtl()</c>.</summary>
    public bool MirrorsInRtl { get; internal init; }
}

internal readonly record struct ControlProperties(
    float Value = 0,
    float Minimum = 0,
    float Maximum = 1,
    uint FocusRevision = 0,
    bool FocusRequested = false,
    string Placeholder = "",
    ScrollAnchor? Anchor = null
);

public enum NativeEventKind : uint
{
    Click = 1,
    TextChanged = 2,
    ValueChanged = 3,
    FocusChanged = 4,
    NavigationShown = 5,
    NavigationStarted = 6,
    PressedChanged = 7,
    HoverChanged = 8,
    TextSubmitted = 9,
    ScrollChanged = 10,
    LayoutMeasured = 11,
    ScrollTapped = 12,
    ScrollDraggingChanged = 13,
    ScrollFling = 14,
    OpenUri = 20,
    OpenNotification = 21,

    /// <summary>Screen-reader activation (opcode 51 activate bit).</summary>
    AccessibilityActivate = 30,
    AccessibilityIncrement = 31,
    AccessibilityDecrement = 32,

    /// <summary>value = custom action index, text = action name.</summary>
    AccessibilityCustomAction = 33,

    /// <summary>value 1/0 when the screen-reader cursor enters/leaves the node.</summary>
    AccessibilityFocusChanged = 34,

    /// <summary>A native back gesture/key the platform did not perform because the
    /// navigation host intercepts back (opcode 56). Value is the native depth.</summary>
    BackRequested = 35,

    /// <summary>The user tried to dismiss a modal whose dismissal requires confirmation.</summary>
    ModalDismissRequested = 36,

    /// <summary>A modal host is no longer presented (interactive or requested dismissal finished).</summary>
    ModalDismissed = 37,

    /// <summary>A modal host finished its presentation.</summary>
    ModalPresented = 38,

    /// <summary>The user selected another sheet detent; value is its index.</summary>
    ModalDetentChanged = 39,

    Tap = 40,
    LongPress = 41,
    Pan = 42,
    Pinch = 43,
    Rotation = 44,
    Swipe = 45,

    /// <summary>Value -1 requests pull-to-refresh; 0-2 leading and 16-18 trailing swipe actions.</summary>
    GestureAction = 46,

    /// <summary>DatePicker value; text is the decimal wire value (UTC ticks or minutes).</summary>
    DateChanged = 47,
    WebNavigationStarted = 48,
    WebNavigationFinished = 49,
    WebNavigationFailed = 50,
    WebUrlChanged = 51,
    WebNavigationBlocked = 52,
    WebScriptResult = 53,
    WebMessage = 54,

    /// <summary>Dialog request ID; value -2 presented, -1 dismissed, otherwise the button index.</summary>
    DialogResult = 55,

    /// <summary>Node ID 0. Text: newline-separated BCP-47 tags (formatting locale, then preferred languages); value: 1 LTR, 2 RTL.</summary>
    LocaleChanged = 56,
}
