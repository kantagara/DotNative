using DotNative;
using DotNative.Hosting;
using DotNative.Plugins;
using Microsoft.Extensions.DependencyInjection;

internal static class LifecycleTests
{
    public static void Run()
    {
        Resources();
        SynchronousStop();
        DetachFailure(false);
        DetachFailure(true);
        ThrowingStopStillCleansUp();
        RepeatedSessions();
        CallbackFailures();
        var dispatcher = new Dispatcher();
        var seen = new List<ApplicationActivity>();
        IApplicationLifecycle? lifecycle = null;
        using var session = ApplicationSession.Start(
            () =>
            {
                var app = DotNativeApplication.CreateBuilder().Build();
                lifecycle = app.Services.GetRequiredService<IApplicationLifecycle>();
                lifecycle.Changed += seen.Add;
                app.Run<Root>();
            },
            dispatcher,
            new Sink(),
            320,
            600
        );
        session.SetActivity(ApplicationActivity.Active);
        session.SetActivity(ApplicationActivity.Active);
        session.SetActivity(ApplicationActivity.Inactive);
        session.SetActivity(ApplicationActivity.Background);
        session.SetActivity(ApplicationActivity.Inactive);
        session.SetActivity(ApplicationActivity.Active);
        var shutdown = session.DisposeAsync().AsTask();
        Pump(shutdown, dispatcher);
        Require(
            seen.SequenceEqual(
                new[]
                {
                    ApplicationActivity.Active,
                    ApplicationActivity.Inactive,
                    ApplicationActivity.Background,
                    ApplicationActivity.Inactive,
                    ApplicationActivity.Active,
                    ApplicationActivity.Stopping,
                }
            )
        );
        session.SetActivity(ApplicationActivity.Active);
        Require(lifecycle!.Activity == ApplicationActivity.Stopping);
    }

    private static void ThrowingStopStillCleansUp()
    {
        var dispatcher = new Dispatcher();
        var stopping = CancellationToken.None;
        var session = ApplicationSession.Start(
            () =>
            {
                var app = DotNativeApplication.CreateBuilder().Build();
                stopping = app.Stopping;
                app.Services.GetRequiredService<IApplicationLifecycle>().Changed += activity =>
                {
                    if (activity == ApplicationActivity.Stopping)
                        throw new InvalidOperationException("stopping observer failed");
                };
                app.Run<Root>();
            },
            dispatcher,
            new Sink(),
            320,
            600
        );
        try
        {
            session.Dispose();
            throw new Exception("Expected lifecycle error");
        }
        catch (InvalidOperationException error) when (error.Message == "stopping observer failed")
        { }
        Require(session.MountedHost is null && stopping.IsCancellationRequested);
        session.Dispose();
    }

    private sealed class BrokenTransport : ICommandTransport, IPluginTransport
    {
        public int Detaches;

        public void Flush(ReadOnlySpan<byte> bytes) { }

        public void SendPlugin(ReadOnlySpan<byte> bytes) { }

        public void Detach(PlatformChannels channels)
        {
            Detaches++;
            throw new InvalidOperationException("detach failed");
        }
    }

    private static void DetachFailure(bool asynchronous)
    {
        var dispatcher = new Dispatcher();
        var transport = new BrokenTransport();
        CancellationToken stopping = default;
        var session = ApplicationSession.Start(
            () =>
            {
                var app = DotNativeApplication.CreateBuilder().Build();
                stopping = app.Stopping;
                app.Run<Root>();
            },
            dispatcher,
            transport,
            320,
            600
        );
        var pending = session.Channels.Get(new(1)).InvokeAsync("neverReplies");
        dispatcher.Drain();
        try
        {
            if (asynchronous)
                Pump(session.DisposeAsync().AsTask(), dispatcher);
            else
                session.Dispose();
            throw new Exception("Expected transport failure");
        }
        catch (Exception error) when (error.GetBaseException().Message == "detach failed") { }
        Require(session.MountedHost is null && stopping.IsCancellationRequested);
        try
        {
            Pump(pending, dispatcher);
            throw new Exception("Expected pending call to fail");
        }
        catch (ObjectDisposedException) { }
        session.Dispose();
        Require(transport.Detaches == 1);
    }

    private static void SynchronousStop()
    {
        var dispatcher = new Dispatcher();
        IApplicationResources? resources = null;
        int stops = 0;
        CancellationToken stopping = default;
        var session = ApplicationSession.Start(
            () =>
            {
                var app = DotNativeApplication.CreateBuilder().Build();
                stopping = app.Stopping;
                resources = app.Services.GetRequiredService<IApplicationResources>();
                app.Services.GetRequiredService<IApplicationLifecycle>().Changed += activity =>
                {
                    if (activity == ApplicationActivity.Stopping)
                        stops++;
                };
                app.Run<Root>();
            },
            dispatcher,
            new Sink(),
            320,
            600
        );
        session.SetActivity(ApplicationActivity.Background);
        var work = resources!.RunWhileBackgroundedAsync(
            token => Task.Delay(Timeout.Infinite, token),
            TimeSpan.FromSeconds(30)
        );
        session.Dispose();
        session.Dispose();
        if (stops != 1 || !stopping.IsCancellationRequested)
            throw new Exception($"Synchronous session stop delivered {stops} stopping events.");
        try
        {
            Pump(work, dispatcher);
        }
        catch (OperationCanceledException) when (work.IsCanceled) { }
        Require(work.IsCanceled);
        Pump(session.DisposeAsync().AsTask(), dispatcher);
        Require(stops == 1);
    }

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.NoInlining
    )]
    private static WeakReference[] OpenAndClose(
        Dispatcher dispatcher,
        LocalizationService service,
        bool asyncStop
    )
    {
        var session = ApplicationSession.Start(
            () =>
            {
                var app = DotNativeApplication.CreateBuilder().Build();
                app.Run<Root>();
            },
            dispatcher,
            new Sink(),
            320,
            600
        );
        session.Host.Localization = service;
        dispatcher.Drain();
        var weak = new[] { new WeakReference(session), new WeakReference(session.Host) };
        session.SetActivity(ApplicationActivity.Active);
        session.SetActivity(ApplicationActivity.Background);
        if (asyncStop)
            Pump(session.DisposeAsync().AsTask(), dispatcher);
        else
            session.Dispose();
        dispatcher.Drain();
        return weak;
    }

    internal static void RepeatedSessions(int count = 64)
    {
        var dispatcher = new Dispatcher();
        var service = new LocalizationService();
        var retired = Enumerable
            .Range(0, count)
            .SelectMany(i => OpenAndClose(dispatcher, service, i % 2 == 0))
            .ToArray();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int alive = retired.Count(reference => reference.IsAlive);
        if (alive != 0 || retired.Length != 2 * count || dispatcher.Count != 0)
            throw new Exception(
                $"Tracked {retired.Length} objects across {count} sessions, {alive} retained and {dispatcher.Count} calls queued."
            );
        GC.KeepAlive(dispatcher);
        GC.KeepAlive(service);
    }

    private static void CallbackFailures()
    {
        var lifecycle = new ApplicationLifecycle();
        lifecycle.Transition(ApplicationActivity.Background);
        using var ready = new ManualResetEventSlim();
        var work = lifecycle.RunWhileBackgroundedAsync(
            async token =>
            {
                var pending = Task.Delay(Timeout.Infinite, token);
                using var registration = token.Register(() =>
                    throw new InvalidOperationException("expiry")
                );
                ready.Set();
                await pending;
            },
            TimeSpan.FromSeconds(10)
        );
        Require(ready.Wait(TimeSpan.FromSeconds(5)));
        var seen = new List<ApplicationActivity>();
        lifecycle.Changed += seen.Add;
        try
        {
            lifecycle.Transition(ApplicationActivity.Active);
            throw new Exception("Missing expiry failure");
        }
        catch (AggregateException error)
            when (error.Flatten().InnerExceptions.Single().Message == "expiry") { }
        try
        {
            work.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { }
        Require(work.IsCanceled && seen.SequenceEqual([ApplicationActivity.Active]));

        var pressure = new List<MemoryPressureLevel>();
        lifecycle.MemoryPressure += _ => throw new InvalidOperationException("trim");
        lifecycle.MemoryPressure += pressure.Add;
        try
        {
            lifecycle.ReportPressure(MemoryPressureLevel.Critical);
            throw new Exception("Missing pressure failure");
        }
        catch (InvalidOperationException error) when (error.Message == "trim") { }
        Require(pressure.SequenceEqual([MemoryPressureLevel.Critical]));

        lifecycle.Changed += _ => throw new InvalidOperationException("first");
        lifecycle.Changed += _ => throw new InvalidOperationException("second");
        var last = ApplicationActivity.Active;
        lifecycle.Changed += activity => last = activity;
        try
        {
            lifecycle.Transition(ApplicationActivity.Stopping);
            throw new Exception("Missing stopping failures");
        }
        catch (AggregateException error)
        {
            Require(
                error.InnerExceptions.Select(e => e.Message).SequenceEqual(["first", "second"])
            );
        }
        Require(last == ApplicationActivity.Stopping);
    }

    private static void Resources()
    {
        var dispatcher = new Dispatcher();
        var pressure = new List<MemoryPressureLevel>();
        IApplicationResources? resources = null;
        using var session = ApplicationSession.Start(
            () =>
            {
                var app = DotNativeApplication.CreateBuilder().Build();
                resources = app.Services.GetRequiredService<IApplicationResources>();
                resources.MemoryPressure += pressure.Add;
                app.Run<Root>();
            },
            dispatcher,
            new Sink(),
            320,
            600
        );
        Task Run(int milliseconds = 10000, CancellationToken cancellation = default) =>
            resources!.RunWhileBackgroundedAsync(
                token => Task.Delay(Timeout.Infinite, token),
                TimeSpan.FromMilliseconds(milliseconds),
                cancellation
            );
        void Cancelled(Task task)
        {
            try
            {
                Pump(task, dispatcher);
                throw new Exception("Expected background work cancellation.");
            }
            catch (OperationCanceledException) when (task.IsCanceled) { }
        }
        Require(Run().Exception?.InnerException is InvalidOperationException);
        session.HandleLifecycleSignal(2);
        var work = Run();
        session.HandleLifecycleSignal(4);
        session.HandleLifecycleSignal(4);
        Require(!work.IsCompleted);
        session.HandleLifecycleSignal(5);
        Cancelled(work);
        Require(Run().Exception?.InnerException is InvalidOperationException);
        session.HandleLifecycleSignal(1);
        session.HandleLifecycleSignal(2);
        Cancelled(Run(20));
        Cancelled(Run(cancellation: new CancellationToken(true)));
        var success = resources!.RunWhileBackgroundedAsync(
            _ => Task.CompletedTask,
            TimeSpan.FromSeconds(5)
        );
        Pump(success, dispatcher);
        work = Run();
        session.HandleLifecycleSignal(0);
        Cancelled(work);
        session.HandleLifecycleSignal(2);
        work = Run();
        Pump(session.DisposeAsync().AsTask(), dispatcher);
        Cancelled(work);
        session.HandleLifecycleSignal(5);
        Require(
            pressure.SequenceEqual([
                MemoryPressureLevel.Warning,
                MemoryPressureLevel.Warning,
                MemoryPressureLevel.Critical,
            ])
        );
    }

    private static void Pump(Task task, Dispatcher dispatcher)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException();
            dispatcher.Drain();
            Thread.Sleep(1);
        }
        task.GetAwaiter().GetResult();
    }

    private static void Require(bool value)
    {
        if (!value)
            throw new Exception("Lifecycle assertion failed");
    }

    private sealed class Sink : ICommandTransport
    {
        public void Flush(ReadOnlySpan<byte> bytes) { }
    }

    public sealed class Root : Component
    {
        public override Element Build() => new Text("lifecycle");
    }
}
