using Avalonia;
using Avalonia.iOS;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;
using Foundation;

namespace FniSlice.Avalonia.iOS;

[Register("AppDelegate")]
public class AppDelegate : AvaloniaAppDelegate<App>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        AppServices.IsIos = true;
        AppServices.ScrollBenchRequested = ScrollBench.Requested("com.fnislice.avalonia");
        AppServices.RunScrollBench = ScrollBench.Run;
        return base.CustomizeAppBuilder(builder);
    }
}
