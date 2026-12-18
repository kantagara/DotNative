namespace DotNative;

/// <summary>How a modal screen is presented.</summary>
public enum ModalPresentationStyle
{
    /// <summary>Covers the whole window (UIKit full-screen, an AppKit sheet sized to the
    /// window, an Android full-height container).</summary>
    FullScreen,

    /// <summary>A resizable sheet attached to the bottom edge (UIKit sheet detents, an
    /// AppKit document sheet, an Android bottom sheet).</summary>
    Sheet,
}

public enum SheetDetentKind : byte
{
    Medium,
    Large,

    /// <summary>A fixed visible height in logical points (iOS 16+ custom detent).</summary>
    Height,
}

/// <summary>A resting height of a sheet. Sheet content is always laid out at the full
/// window size; a detent only determines how much of its top edge is visible, matching
/// UIKit semantics. Place important content near the top of a medium sheet.</summary>
public readonly record struct SheetDetent(SheetDetentKind Kind, float Height = 0)
{
    public static SheetDetent Medium => new(SheetDetentKind.Medium);
    public static SheetDetent Large => new(SheetDetentKind.Large);

    public static SheetDetent Fixed(float height) => new(SheetDetentKind.Height, height);
}

/// <summary>Modal presentation options. The dismissal callbacks run on the UI thread.</summary>
public sealed record ModalOptions
{
    public ModalPresentationStyle Style { get; init; } = ModalPresentationStyle.Sheet;

    /// <summary>Sheet resting heights (1–8). Ignored for full-screen modals.</summary>
    public IReadOnlyList<SheetDetent> Detents { get; init; } = [SheetDetent.Large];

    /// <summary>Index into <see cref="Detents"/> used when the sheet appears.</summary>
    public int SelectedDetent { get; init; }

    /// <summary>Shows the drag indicator on top of a sheet.</summary>
    public bool ShowGrabber { get; init; } = true;

    /// <summary>Allows dismissal by dragging the sheet down, tapping the dimmed
    /// background (Android), pressing Escape (macOS) or the system back key (Android).</summary>
    public bool DismissOnDrag { get; init; } = true;

    public bool Animated { get; init; } = true;

    /// <summary>When set, user-initiated dismissal is intercepted: the platform keeps the
    /// modal on screen and this callback decides asynchronously. Return true to dismiss.
    /// Programmatic <see cref="Navigator.DismissAsync()"/> is not intercepted.</summary>
    public Func<ValueTask<bool>>? CanDismiss { get; init; }

    /// <summary>Raised when the user drags a sheet to another detent.</summary>
    public Action<int>? DetentChanged { get; init; }

    internal ModalOptions Validate()
    {
        if (!Enum.IsDefined(Style))
            throw new ArgumentOutOfRangeException(nameof(Style));
        ArgumentNullException.ThrowIfNull(Detents);
        if (Style == ModalPresentationStyle.Sheet)
        {
            if (Detents.Count is < 1 or > 8)
                throw new ArgumentOutOfRangeException(
                    nameof(Detents),
                    "A sheet needs between one and eight detents."
                );
            if (SelectedDetent < 0 || SelectedDetent >= Detents.Count)
                throw new ArgumentOutOfRangeException(nameof(SelectedDetent));
            foreach (var detent in Detents)
            {
                if (!Enum.IsDefined(detent.Kind))
                    throw new ArgumentOutOfRangeException(nameof(Detents));
                if (
                    detent.Kind == SheetDetentKind.Height
                        ? !float.IsFinite(detent.Height)
                            || detent.Height <= 0
                            || detent.Height > 100_000
                        : detent.Height != 0
                )
                    throw new ArgumentOutOfRangeException(nameof(Detents));
            }
        }
        return this;
    }
}

/// <summary>Implemented by a screen that must confirm user-initiated back navigation
/// (header back, Android system back, iOS edge swipe). While the screen is on top of a
/// stack deeper than one, native back gestures are intercepted and this method decides.
/// Programmatic <see cref="Navigator.PopAsync()"/> bypasses the guard.</summary>
public interface IPopGuard
{
    /// <summary>Return true to allow the pop.</summary>
    ValueTask<bool> CanPopAsync();
}

// Kind 17. Exactly one content child; the native adapter presents it above its owner.
internal sealed record NativeModalNode(
    Element Content,
    ModalOptions Options,
    bool Presented,
    Action<NativeEventKind, float> Event
) : ContainerNode(Content);
