namespace DotNative;

/// <summary>Collects garbage and gives the pages it occupied back to the system.</summary>
internal static class UnusedMemory
{
    // How long the collection in the background may take before the compaction.
    private static readonly TimeSpan Settling = TimeSpan.FromMilliseconds(200);

    private static readonly IdleMemory Idle = new(
        TimeProvider.System,
        () => GC.GetTotalAllocatedBytes(),
        () => Release(() => Idle!.IsQuiet)
    );
    private static int s_releasing;

    // Phones end background applications by their memory use. Desktop systems do not.
    private static bool Applies => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

    /// <summary>Releases memory once no further update follows for a while.</summary>
    public static void ReleaseWhenIdle()
    {
        if (Applies)
            Idle.Updated();
    }

    /// <summary>
    /// Collects large buffers that were just dropped. Phones do that once the UI is idle: even a
    /// background collection starts with a pause, which would delay the first screen there.
    /// </summary>
    public static void CollectDroppedBuffers()
    {
        if (!Applies)
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
    }

    /// <summary>Releases memory now, without waiting for it.</summary>
    public static void ReleaseSoon()
    {
        if (Applies)
            ThreadPool.UnsafeQueueUserWorkItem(static _ => Release(static () => true), null);
    }

    private static void Release(Func<bool> mayCompact)
    {
        if (Interlocked.Exchange(ref s_releasing, 1) != 0)
            return;
        try
        {
            // Compacting stops every managed thread. Most garbage goes before that, alongside
            // the UI, so the stop is short, and it is skipped when the user is back already.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
            NativeMethods.ReleaseMemory();
            Thread.Sleep(Settling);
            if (mayCompact())
                GC.Collect(
                    GC.MaxGeneration,
                    GCCollectionMode.Aggressive,
                    blocking: true,
                    compacting: true
                );
        }
        finally
        {
            Volatile.Write(ref s_releasing, 0);
        }
    }
}
