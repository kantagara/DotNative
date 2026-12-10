using FniSlice.Shared;

namespace FniSlice.Avalonia.Services;

public static class FirstFrame
{
    /// <summary>
    /// Calls StartupProbe.MarkFirstFrame once. Shared's probe reads Process.StartTime, which throws
    /// PlatformNotSupportedException on iOS; the app keeps running and FNI_FIRST_FRAME is not logged there.
    /// </summary>
    public static void Mark()
    {
        try
        {
            StartupProbe.MarkFirstFrame();
        }
        catch (PlatformNotSupportedException)
        {
            // iOS: Process.StartTime is unsupported. See NOTES.md.
        }
    }
}
