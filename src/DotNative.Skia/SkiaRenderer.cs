using SkiaSharp;

namespace DotNative.Skia;

/// <summary>
/// Experimental whole-scene backend selected through ICommandTransport.
/// Components, reconciliation and Taffy layout are shared with native rendering.
/// The platform host owns the surface, UI dispatcher and input recognition.
/// </summary>
public sealed partial class SkiaRenderer : ICommandTransport, IDisposable
{
    private readonly int _owner = Environment.CurrentManagedThreadId;
    private readonly SkiaTextRenderer _text = new();
    private readonly SkiaResources _resources = new();
    private readonly SkiaLayoutSession _layout;
    private readonly SkiaPainter _painter;
    private SkiaScene _scene = SkiaScene.Empty;
    private bool _busy,
        _faulted,
        _disposed;

    public SkiaRenderer(PresentationTarget? target = null)
    {
        Target = target ?? PresentationTarget.Local;
        try
        {
            _layout = new SkiaLayoutSession(_text, _resources);
            _painter = new SkiaPainter(_text);
        }
        catch
        {
            _resources.Dispose();
            throw;
        }
    }

    public PresentationTarget Target { get; }

    public void Flush(ReadOnlySpan<byte> commands)
    {
        Verify();
        if (commands.IsEmpty)
            return;
        _busy = true;
        try
        {
            _scene = ResolveScrolls(_layout.Flush(commands));
            _resources.CommitGeneration();
            _text.Prune();
            Revision++;
        }
        catch
        {
            _faulted = true;
            throw;
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Draw in logical coordinates. Host applies its device-scale transform.</summary>
    public void Draw(SKCanvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        Verify();
        _painter.Draw(canvas, _scene, _editing);
    }

    /// <summary>Topmost enabled button at a logical position; zero means no target.</summary>
    public uint HitTest(float x, float y)
    {
        Verify();
        return _scene.HitTest(x, y);
    }

    /// <summary>Host calls on pointer release after its gesture recognition.</summary>
    public bool Click(RenderHost host, float x, float y)
    {
        ArgumentNullException.ThrowIfNull(host);
        var id = HitTest(x, y);
        return id != 0 && host.DispatchClick(id);
    }

    internal void Verify()
    {
        if (_owner != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Skia renderer requires its owning UI thread.");
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_busy)
            throw new InvalidOperationException("Reentrant Skia renderer access.");
        if (_faulted)
            throw new InvalidOperationException(
                "Skia renderer is faulted; dispose it and create a new session."
            );
    }

    public void Dispose()
    {
        if (_owner != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Dispose Skia on its owning UI thread.");
        if (_busy)
            throw new InvalidOperationException("Cannot dispose during a Skia callback.");
        if (_disposed)
            return;
        _layout.Dispose();
        _painter.Dispose();
        _text.Dispose();
        _resources.Dispose();
        _scene = SkiaScene.Empty;
        _disposed = true;
    }
}
