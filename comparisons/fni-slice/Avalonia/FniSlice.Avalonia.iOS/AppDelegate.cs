using Avalonia;
using Avalonia.iOS;
using Foundation;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.iOS;

[Register("AppDelegate")]
public class AppDelegate : AvaloniaAppDelegate<App>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        AppServices.Platform = new IosPlatformServices();
        AppServices.ScrollBenchRequested = ScrollBench.Requested("com.fnislice.avalonia");
        AppServices.RunScrollBench = ScrollBench.Run;
        return base.CustomizeAppBuilder(builder);
    }
}
