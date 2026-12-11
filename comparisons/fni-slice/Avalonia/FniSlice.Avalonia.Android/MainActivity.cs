using Android.App;
using Android.Content.PM;
using Avalonia;
using Avalonia.Android;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.Android;

[Activity(
    Label = "FNI Slice",
    Theme = "@style/Theme.AppCompat.Light.NoActionBar",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.ScreenLayout
        | ConfigChanges.UiMode
)]
public class MainActivity : AvaloniaMainActivity<App>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        AppServices.ScrollBenchRequested = ScrollBench.Requested("com.fnislice.avalonia");
        AppServices.RunScrollBench = ScrollBench.Run;
        return base.CustomizeAppBuilder(builder);
    }
}
