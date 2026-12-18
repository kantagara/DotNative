namespace DotNative.Hosting;

internal static class DispatcherPost
{
    /// <summary>
    /// Post from a timer or cancellation callback. Those run on thread-pool threads
    /// where an exception (for example a dispatcher that already stopped during
    /// shutdown) would terminate the process, so failure is reported, not thrown.
    /// </summary>
    internal static bool TryPost(IUiDispatcher dispatcher, Action action)
    {
        try
        {
            dispatcher.Post(action);
            return true;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"DotNative: dropped background UI callback: {error.Message}");
            return false;
        }
    }
}
