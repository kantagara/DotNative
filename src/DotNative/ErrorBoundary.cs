namespace DotNative;

/// <summary>
/// Catches exceptions thrown while building its descendants and renders
/// <see cref="Fallback"/> in their place instead of aborting the whole render.
/// </summary>
/// <remarks>
/// The fallback stays mounted until <see cref="Reset"/> is called on this instance,
/// so keep boundaries that should remember their error in a field. A different
/// boundary instance at the same position retries its child. The boundary also
/// receives native rejections (<see cref="NativeEngineException.StateUnchanged"/>)
/// whose commands all belong to its retained subtree. Exceptions thrown by the
/// fallback propagate to the next enclosing boundary, or to the host without one.
/// <see cref="OnError"/> runs on the UI thread after the fallback is committed.
/// </remarks>
public sealed class ErrorBoundary : Element
{
    private readonly State<int> _resets = new(0);

    public ErrorBoundary(Element child, Func<Exception, Element> fallback)
    {
        Child = child ?? throw new ArgumentNullException(nameof(child));
        Fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
    }

    public Element Child { get; }
    public Func<Exception, Element> Fallback { get; }

    /// <summary>Called once per captured exception, after the fallback is committed.</summary>
    public Action<Exception>? OnError { get; init; }

    /// <summary>Discard the captured error and build <see cref="Child"/> again on the next render.</summary>
    public void Reset() => _resets.Value = unchecked(_resets.Value + 1);

    // Read during resolve so that Reset invalidates every mounted occurrence.
    internal int Generation => _resets.Value;
}
