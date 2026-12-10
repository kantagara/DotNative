using System.Diagnostics;

namespace FniSlice.Shared;

/// <summary>
/// Call MarkFirstFrame once, when the first screen is visible. It logs the wall-clock
/// time (Unix ms) so the measurement script can subtract the launch command's time on
/// every platform, plus the in-process estimate where the OS exposes the start time.
/// </summary>
public static class StartupProbe
{
    private static int marked;

    public static void MarkFirstFrame()
    {
        if (Interlocked.Exchange(ref marked, 1) == 1)
            return;
        var now = DateTimeOffset.UtcNow;
        string sinceStart;
        try
        {
            sinceStart = (
                now.LocalDateTime - Process.GetCurrentProcess().StartTime
            ).TotalMilliseconds.ToString("F0");
        }
        catch (Exception)
        {
            // iOS does not expose the process start time.
            sinceStart = "unavailable";
        }
        Console.WriteLine(
            $"FNI_FIRST_FRAME unix_ms={now.ToUnixTimeMilliseconds()} since_start_ms={sinceStart}"
        );
    }
}
