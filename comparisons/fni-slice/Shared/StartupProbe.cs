using System.Diagnostics;

namespace FniSlice.Shared;

/// <summary>Call MarkFirstFrame once, when the first screen is visible.</summary>
public static class StartupProbe
{
    private static int marked;

    public static void MarkFirstFrame()
    {
        if (Interlocked.Exchange(ref marked, 1) == 1)
            return;
        var started = Process.GetCurrentProcess().StartTime;
        var elapsed = (DateTime.Now - started).TotalMilliseconds;
        Console.WriteLine($"FNI_FIRST_FRAME {elapsed:F0}");
    }
}
