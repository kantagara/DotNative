namespace DotNative;

public sealed partial class RenderHost
{
    private LocalizationService? _localization;

    // Native starts left-to-right; the committed value is what native has applied.
    private FlowDirection _layoutDirection = FlowDirection.LeftToRight;
    private FlowDirection _pendingLayoutDirection = FlowDirection.LeftToRight;

    /// <summary>
    /// Application localization. Changes re-render the whole tree and update the
    /// native base layout direction. Platform locale reports (event 56) update it.
    /// </summary>
    public LocalizationService Localization
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _localization ?? Attach(new LocalizationService());
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            VerifyThread();
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (ReferenceEquals(value, _localization))
                return;
            Attach(value);
            RequestRebuild();
        }
    }

    // Attaching the default lazily during the first build must not force a rebuild.
    private LocalizationService Attach(LocalizationService value)
    {
        if (_localization is not null)
        {
            _localization.Changed -= OnLocalizationChanged;
            if (!value.HasSystemReport && _localization.HasSystemReport)
                value.ReportSystemLocale(_localization.System);
        }
        if (!value.HasSystemReport && _transport is NativeTransport)
            if (NativeLocale.TryRead() is { } report)
                value.ReportSystemLocale(report);
        _localization = value;
        value.Changed += OnLocalizationChanged;
        return value;
    }

    private void OnLocalizationChanged(Localizer localizer)
    {
        if (!_disposed)
            RequestRebuild();
    }

    private void DispatchLocale(float direction, string text)
    {
        if (SystemLocale.Parse(text, direction) is { } report)
            Localization.ReportSystemLocale(report);
    }

    /// <summary>Writes the base direction when it differs from what native applied.</summary>
    private bool WriteLayoutDirection()
    {
        _pendingLayoutDirection = Localization.Current.Direction;
        if (_pendingLayoutDirection == _layoutDirection)
            return false;
        _buffer.SetLayoutDirection(0, _pendingLayoutDirection);
        return true;
    }

    private void CommitLayoutDirection() => _layoutDirection = _pendingLayoutDirection;

    private void ApplyLocalizationUpdates(uint id, Node node, Node? old)
    {
        bool mirror = Mirrors(node);
        if (old is null ? mirror : mirror != Mirrors(old))
            _buffer.SetMirrorInRtl(id, mirror);
    }

    private static bool Mirrors(Node node) =>
        node switch
        {
            Image image => image.MirrorsInRtl,
            Icon icon => icon.MirrorsInRtl,
            _ => false,
        };
}
