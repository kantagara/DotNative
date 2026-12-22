using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DotNative;
using Microsoft.Extensions.DependencyInjection;

namespace MobileProbe;

public sealed class App : Component
{
    public static void Main()
    {
        var app = DotNativeApplication.CreateBuilder().Build();
        var lifecycle = app.Services.GetRequiredService<IApplicationLifecycle>();
        var resources = app.Services.GetRequiredService<IApplicationResources>();
        string? traceOverride = null;
        var path =
            traceOverride
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "lifecycle.log"
            );
        var gate = new object();
        void Mark(string value)
        {
            lock (gate)
                File.AppendAllText(path, value + "\n");
        }
        resources.MemoryPressure += level => Mark($"Pressure {level} {lifecycle.Activity}");
        lifecycle.Changed += async state =>
        {
            Mark(state.ToString());
            if (state != ApplicationActivity.Background)
                return;
            try
            {
                await resources.RunWhileBackgroundedAsync(
                    async token =>
                    {
                        Mark("Worker");
                        try
                        {
                            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                        }
                        finally
                        {
                            Mark("Expired");
                        }
                    },
                    TimeSpan.FromMinutes(2)
                );
            }
            catch (OperationCanceledException)
            {
                Mark("Cancelled");
            }
        };
        app.Run<App>();
    }

    public override Element Build() => new Text("Memory pressure and background work");
}
