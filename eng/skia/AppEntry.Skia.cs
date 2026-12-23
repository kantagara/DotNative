using DotNative;
using DotNative.Hosting;
using DotNative.Skia;

namespace DotNative.Generated;

internal static partial class AppEntry
{
    private static SkiaRenderer? _skia;
    private static MobileSkiaHost? _skiaHost;

    private static ICommandTransport CreateSkiaTransport(NativeTransport plugins)
    {
        _skia = new();
        return new SkiaHostTransport(_skia, plugins);
    }

    private static void TickSkia(RenderHost host)
    {
        _skiaHost ??= new MobileSkiaHost(_skia!, host);
        _skia!.DispatchPendingEvents(host);
        host.RenderPending();
        _skiaHost.Tick();
    }

    private static void StopSkia()
    {
        _skiaHost?.Dispose();
        _skiaHost = null;
        _skia?.Dispose();
        _skia = null;
    }
}
