using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SharedCoreDemo;
using static SharedCoreDemo.CoveNative;

static unsafe class Program
{
    private static int calls;

    [UnmanagedCallersOnly]
    static void Count(nuint unused) => calls++;

    static void Check(bool test)
    {
        if (!test)
            throw new Exception("Interop check failed");
    }

    static void CheckLocalStream()
    {
        // Each batch visits every conversation once. Read through the same
        // managed bridge as the UI and drain pending refreshes on this thread.
        var queue = new ConcurrentQueue<Action>();
        int refreshes = 0;
        using var core = new Core(queue.Enqueue, () => refreshes++);
        Check(core.Select(0) == 0);
        var ready = core.WaitForOnlineAsync();
        var limit = Stopwatch.StartNew();
        while (!ready.IsCompleted && limit.ElapsedMilliseconds < 3000)
        {
            if (queue.TryDequeue(out var refresh))
                refresh();
            else
                Thread.Sleep(1);
        }
        Check(ready.IsCompletedSuccessfully);
        while (queue.TryDequeue(out var pending))
            pending();
        refreshes = 0;
        long start = Stopwatch.GetTimestamp();
        for (int batch = 1; batch <= 3600; batch++)
        {
            core.Burst(5);
            while (queue.TryDequeue(out var update))
                update();
            var screen = core.Read();
            Check(screen.Total == (nuint)(batch + 3));
            Check(screen.Messages.Length == Math.Min(40, batch + 3));
            Check(screen.Chats.Length == 5 && screen.Chats[0].Unread == 0);
            Check(screen.Chats[1].Unread == batch + 2);
            Check(screen.Messages[^1].Body == screen.Chats[0].Preview);
        }
        var elapsed = Stopwatch.GetElapsedTime(start);
        Check(refreshes == 3600);
        Console.WriteLine(
            $"Local stream PASS 18000 deliveries, 3600 snapshots in {elapsed.TotalMilliseconds:F2} ms"
        );
    }

    static void CheckConcurrentShutdown()
    {
        // Deliberately pause one native worker callback inside the enqueue
        // operation. It holds the native lock. Only this test may block here.
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        using var closing = new ManualResetEventSlim();
        var queue = new ConcurrentQueue<Action>();
        int callbacks = 0;
        using var core = new Core(
            refresh =>
            {
                queue.Enqueue(refresh);
                entered.Set();
                resume.Wait(TimeSpan.FromSeconds(5));
            },
            () => Interlocked.Increment(ref callbacks)
        );
        var pending = core.WaitForOnlineAsync();
        Check(entered.Wait(TimeSpan.FromSeconds(5)));
        var teardown = Task.Run(() =>
        {
            closing.Set();
            core.Dispose();
        });
        try
        {
            Check(closing.Wait(TimeSpan.FromSeconds(3)));
            Check(!teardown.Wait(50));
        }
        finally
        {
            resume.Set();
        }
        Check(teardown.Wait(3000) && pending.IsCanceled);
        Check(queue.TryDequeue(out var late));
        late!();
        Check(callbacks == 0 && queue.IsEmpty);

        // Race queued work, independent snapshots and two disposers. Once
        // disposal completes the old dispatcher cannot mutate another session.
        for (int round = 0; round < 32; round++)
        {
            using var session = new Core(queue.Enqueue, () => Interlocked.Increment(ref callbacks));
            session.Select(0);
            using var start = new ManualResetEventSlim();
            Task Race(Action action) =>
                Task.Run(() =>
                {
                    start.Wait();
                    action();
                });
            var reader = Race(() =>
            {
                try
                {
                    for (int i = 0; i < 32; i++)
                    {
                        Check(session.Read().Chats.Length == 5);
                        session.Filter("");
                        session.Burst(1);
                    }
                }
                catch (ObjectDisposedException) { }
            });
            var dispatch = Race(() =>
            {
                if (queue.TryDequeue(out var next))
                    next();
            });
            var first = Race(session.Dispose);
            var second = Race(session.Dispose);
            start.Set();
            Check(Task.WaitAll([first, second], 3000));
            int atClose = Volatile.Read(ref callbacks);
            Check(Task.WaitAll([reader, dispatch], 3000));
            while (queue.TryDequeue(out var refresh))
                refresh();
            Check(callbacks == atClose);
        }
        Console.WriteLine("Concurrent teardown and queued callbacks PASS");
    }

    static void Main(string[] args)
    {
        if (args is ["--reject-abi", var expected])
        {
            try
            {
                using var incompatible = new Core(_ => { }, () => { });
            }
            catch (NotSupportedException error)
                when (error.Message.Contains(expected, StringComparison.Ordinal))
            {
                Console.WriteLine($"PASS {error.Message}");
                return;
            }
            throw new Exception("Incompatible core accepted.");
        }
        if (args.Contains("--local-stream"))
            CheckLocalStream();
        var queue = new BlockingCollection<Action>();
        int refreshes = 0;
        using var core = new Core(queue.Add, () => refreshes++);
        using var cancellation = new CancellationTokenSource();
        Task first = core.WaitForOnlineAsync(cancellation.Token);
        Task second = core.WaitForOnlineAsync();
        cancellation.Cancel();
        Check(first.IsCanceled && !second.IsCompleted);
        Check(core.Select(0) == 0 && core.Select(99) == 1);
        var initial = queue.Take();
        Check(refreshes == 0);
        // A worker event must be able to enqueue again after the first refresh.
        // Issue another command while it is pending to test coalescing.
        core.Filter("MIRA");
        Check(queue.Count == 0);
        initial();
        Check(queue.TryTake(out var online, 3000));
        online!();
        Check(second.IsCompletedSuccessfully && core.WaitForOnlineAsync().IsCompletedSuccessfully);
        Check(core.Connection == 1 && core.Read().Chats.Length == 1);
        Check(core.Send(" ") == 3 && core.Send(new string('a', 281)) == 4);
        string limit = string.Concat(Enumerable.Repeat("🌊", 280));
        Check(core.Send(limit + "🌊") == 4);
        Check(core.Send("\u3000" + limit + "\u2009") == 0);
        Check(core.Read().Messages[^1].Body == limit);
        Check(core.Send("  ćao 🌊\0! ") == 0);
        var before = core.Read();
        Check(before.Messages.Last().Body == "ćao 🌊\0!");
        core.Burst(10000);
        var after = core.Read();
        Check(after.Messages.Length == 40 && after.Total == before.Total + 2000);
        Check(queue.Count == 1);
        core.Dispose();
        core.Dispose();
        queue.Take()();
        Check(refreshes == 2);
        try
        {
            core.Read();
            throw new Exception("Read after dispose");
        }
        catch (ObjectDisposedException) { }
        for (int i = 0; i < 100; i++)
        {
            using var session = new Core(queue.Add, () => throw new Exception("Late refresh"));
            session.Select(1);
            Task waiting = session.WaitForOnlineAsync();
            session.Dispose();
            Check(waiting.IsCanceled);
            queue.Take()();
        }
        Console.WriteLine("Interop lifecycle PASS");
        CheckConcurrentShutdown();
        using var bench = new Core(queue.Add, () => { });
        const int n = 1_000_000;
        cove_probe(&Count, 1000);
        uint sum = 0;
        for (int round = 0; round < 5; round++)
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < n; i++)
                sum += bench.Connection;
            var elapsed = Stopwatch.GetElapsedTime(start);
            start = Stopwatch.GetTimestamp();
            cove_probe(&Count, n);
            var reverse = Stopwatch.GetElapsedTime(start);
            Console.WriteLine(
                $"Read {elapsed.TotalNanoseconds / n:F2} ns, callback {reverse.TotalNanoseconds / n:F2} ns"
            );
        }
        Check(calls == 5 * n + 1000);
        GC.KeepAlive(sum);
    }
}
