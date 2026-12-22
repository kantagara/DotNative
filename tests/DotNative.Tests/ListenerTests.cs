using System.Runtime.CompilerServices;
using DotNative;

internal static class ListenerTests
{
    public static void Run()
    {
        var state = new State<int>(0);
        int count = 0;
        Action callback = () => count++;
        var registration = state.Listen(callback);
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                registration.Dispose();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.Start();
        thread.Join();
        if (error is not InvalidOperationException)
            throw new Exception("Expected owner thread check");
        registration.Dispose();
        state.Value++;
        if (count != 0)
            throw new Exception("Listener leaked after retry on its owning thread");

        var first = state.Listen(callback);
        var second = state.Listen(callback);
        state.Value++;
        first.Dispose();
        state.Value++;
        first.Dispose();
        second.Dispose();
        state.Value++;
        if (count != 3)
            throw new Exception("Each listener must own its registration");

        var (token, target) = Retire(state);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        if (target.IsAlive)
            throw new Exception("Disposed listener retained its callback target");
        GC.KeepAlive(token);
        GC.KeepAlive(state);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (IDisposable, WeakReference) Retire(State<int> state)
    {
        var target = new object();
        var token = state.Listen(() => GC.KeepAlive(target));
        token.Dispose();
        return (token, new WeakReference(target));
    }
}
