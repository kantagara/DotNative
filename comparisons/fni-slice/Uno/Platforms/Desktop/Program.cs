using Uno.UI.Hosting;

namespace FniSlice.Uno;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var host = UnoPlatformHostBuilder.Create().App(() => new App()).UseMacOS().Build();
        host.Run();
    }
}
