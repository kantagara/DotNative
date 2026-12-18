using DotNative.Plugins;

namespace DotNative.Skia;

/// <summary>
/// Composes Skia UI commands with the platform host's existing plugin transport.
/// The host owns both dependencies, polls replies into ApplicationSession.Channels,
/// and disposes the application session before releasing the renderer or plugins.
/// </summary>
public sealed class SkiaHostTransport : ICommandTransport, IPluginTransport
{
    public SkiaRenderer Renderer { get; }
    private readonly IPluginTransport plugins;
    public PresentationTarget Target => Renderer.Target;

    public SkiaHostTransport(SkiaRenderer renderer, IPluginTransport plugins)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(plugins);
        Renderer = renderer;
        this.plugins = plugins;
    }

    public void Flush(ReadOnlySpan<byte> commands) => Renderer.Flush(commands);

    public void SendPlugin(ReadOnlySpan<byte> message)
    {
        Renderer.Verify();
        plugins.SendPlugin(message);
    }

    public bool TryPumpReplies(PlatformChannels channels) => plugins.TryPumpReplies(channels);

    void IPluginTransport.Attach(PlatformChannels channels) => plugins.Attach(channels);

    void IPluginTransport.Detach(PlatformChannels channels) => plugins.Detach(channels);
}
