using Avalonia;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.Desktop;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppServices.IsIos = true; // same look as the iOS build (back chevron)
        AppServices.ScrollBenchRequested = ScrollBench.Requested("com.fnislice.avalonia");
        AppServices.RunScrollBench = DesktopScrollBench.Run;
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}
