using DotNative;

namespace SharedCoreDemo;

public static class Program
{
    public static void Main()
    {
        var builder = DotNativeApplication.CreateBuilder();
        builder.Build().Run<App>();
    }
}
