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
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity<App>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        AppServices.Platform = new AndroidPlatformServices();
        AppServices.ScrollBenchRequested = ScrollBench.Requested("com.fnislice.avalonia");
        AppServices.RunScrollBench = ScrollBench.Run;
        AppServices.HandleBack = () => global::Avalonia.Application.Current is App app && app.HandleBack();
        return base.CustomizeAppBuilder(builder);
    }

    /// <summary>Back goes to the previous in-app screen first; the activity closes only from Home or Landing.</summary>
    public override void OnBackPressed()
    {
        if (AppServices.HandleBack?.Invoke() != true)
            base.OnBackPressed();
    }
}
