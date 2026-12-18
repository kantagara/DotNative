using DotNative;
using DotNative.ContractSample;
using Microsoft.Extensions.DependencyInjection;

namespace ContractApp;

public static class Program
{
    public static async Task Main()
    {
        var builder = DotNativeApplication.CreateBuilder();
        builder.Services.AddSampleApi();
        var app = builder.Build();
        app.Run<App>();
        // Let the first frame mount before the suite starts; scenarios resume on the UI thread.
        await Task.Delay(800);
        var mode = Report.Mode();
        var platform = Report.Platform();
        App.Status.Value = $"Running contract scenarios ({platform}, {mode})...";
        var suite = new Suite(app.Services, mode);
        suite.Completed += result =>
            App.Status.Value =
                $"Running ({platform}, {mode}): {suite.Results.Count} done, last {result.Name} {(result.Pass ? "ok" : "FAIL")}";
        try
        {
            await suite.RunAllAsync();
        }
        catch (Exception error)
        {
            Console.WriteLine("CONTRACT_APP_SUITE_CRASH " + error);
        }
        var results = suite.Results;
        var failed = results.Where(r => !r.Pass).ToList();
        var json = Report.ToJson(platform, mode, results);
        var file = Report.Publish(json);
        var skipped = results.Count(r => r.Skipped);
        var verdict = failed.Count == 0 ? "PASS" : "FAIL";
        App.Status.Value =
            $"CONTRACT {verdict}: {results.Count - failed.Count - skipped} passed, {failed.Count} failed, {skipped} skipped ({platform}, {mode})"
            + string.Concat(failed.Take(6).Select(f => $"\n- {f.Name}: {f.Detail}"));
        Console.WriteLine($"CONTRACT_APP_DONE {verdict} file={file}");
        if (Environment.GetEnvironmentVariable("CONTRACT_APP_EXIT") != "0")
        {
            var linger = Environment.GetEnvironmentVariable("CONTRACT_APP_LINGER");
            await Task.Delay(linger is null ? 1500 : int.Parse(linger));
            Environment.Exit(failed.Count == 0 ? 0 : 1);
        }
    }
}
