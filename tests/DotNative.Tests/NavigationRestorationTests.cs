using DotNative;

internal static partial class NavigationCompletenessTests
{
    private sealed class Checkpoints : INavigationStateStore
    {
        public NavigationSnapshot? Snapshot;
        public Task<NavigationSnapshot?>? Pending;
        public int Reads;
        public int Writes;
        public Task NextWrite = Task.CompletedTask;

        public Task<NavigationSnapshot?> ReadAsync(
            string accountId,
            CancellationToken cancellationToken
        )
        {
            ++Reads;
            return Pending ?? Task.FromResult(Snapshot);
        }

        public Task WriteAsync(
            string accountId,
            NavigationSnapshot? snapshot,
            CancellationToken cancellationToken
        )
        {
            Require(accountId == "A");
            ++Writes;
            Snapshot = snapshot;
            var result = NextWrite;
            NextWrite = Task.CompletedTask;
            return result;
        }
    }

    // Persist only fixture data outside the runtime. The second process has
    // no shared service provider, memory or native host from the first one.
    internal static void RestartPhase(string phase, string path)
    {
        var store = new Checkpoints();
        var (nav, dispatcher, context, services) = Create(native: false);
        if (phase == "write")
        {
            Pump(Run(context, () => nav.PushRouteAsync("/")), dispatcher);
            Pump(Run(context, () => nav.PushRouteAsync("/product/7")), dispatcher);
            var lifecycle = new ApplicationLifecycle();
            lifecycle.Transition(ApplicationActivity.Active);
            store.NextWrite = Task.FromException(new IOException());
            var failed = false;
            _ = nav.ObserveCheckpoints(
                lifecycle,
                store,
                "A",
                error => failed = error is IOException
            );
            Require(failed && store.Writes == 1);
            store.Snapshot = null;
            lifecycle.Transition(ApplicationActivity.Inactive);
            lifecycle.Transition(ApplicationActivity.Background);
            Require(store.Writes == 2 && store.Snapshot is not null);
            using (var output = File.Open(path, FileMode.CreateNew, FileAccess.Write))
                System.Text.Json.JsonSerializer.Serialize(output, store.Snapshot);
            // Simulate loss of the host without invoking navigator disposal.
            return;
        }
        Require(phase == "read");
        store.Snapshot = System.Text.Json.JsonSerializer.Deserialize<NavigationSnapshot>(
            File.ReadAllBytes(path)
        );
        var other = Run(context, () => nav.RestoreOnLaunchAsync(store, "B"));
        Pump(other, dispatcher);
        Require(other.Result == NavigationRestoreResult.Invalid && nav.Count == 0);
        var restore = Run(context, () => nav.RestoreOnLaunchAsync(store, "A"));
        Pump(restore, dispatcher);
        Require(restore.Result == NavigationRestoreResult.Restored);
        Require(nav.Count == 2 && nav.Current is Product { Args.Id: 7 });
        Pump(Run(context, () => nav.DisposeAsync().AsTask()), dispatcher);
        services.Dispose();
        Console.WriteLine(
            "PASS fresh process restores matching account and rejects another account"
        );
    }

    private static void ObserveLifecycle()
    {
        var (nav, dispatcher, context, services) = Create(native: false);
        var slow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Checkpoints { NextWrite = slow.Task };
        var lifecycle = new ApplicationLifecycle();
        var errors = new List<Exception>();
        IAsyncDisposable Attach() => nav.ObserveCheckpoints(lifecycle, store, "A", errors.Add);
        var binding = Attach();
        Throws<InvalidOperationException>(() => Attach());
        lifecycle.Transition(ApplicationActivity.Active);
        Require(store.Writes == 0);
        void Push(string route) => Pump(Run(context, () => nav.PushRouteAsync(route)), dispatcher);
        Push("/");
        Push("/product/7");
        lifecycle.Transition(ApplicationActivity.Inactive);
        Push("/product/8");
        lifecycle.Transition(ApplicationActivity.Background);
        Require(store.Writes == 1 && store.Snapshot!.Locations.SequenceEqual(["/"]));
        var closing = binding.DisposeAsync().AsTask();
        Require(!closing.IsCompleted);
        Throws<InvalidOperationException>(() => Attach());
        slow.SetResult();
        Pump(closing, dispatcher);
        Require(
            store.Writes == 2
                && store.Snapshot!.Locations.SequenceEqual(["/", "/product/7", "/product/8"])
        );
        Push("/product/9");
        lifecycle.Transition(ApplicationActivity.Active);
        Require(store.Writes == 2);
        store.NextWrite = Task.FromException(new IOException());
        _ = Attach();
        Require(errors is [IOException] && store.Writes == 3);
        lifecycle.Transition(ApplicationActivity.Inactive);
        lifecycle.Transition(ApplicationActivity.Background);
        Require(store.Writes == 4 && store.Snapshot!.Locations.Last() == "/product/9");
        Pump(Run(context, () => nav.DisposeAsync().AsTask()), dispatcher);
        lifecycle.Transition(ApplicationActivity.Stopping);
        Require(store.Writes == 4);
        services.Dispose();
    }

    private static void ProcessRestoration()
    {
        ObserveLifecycle();
        var store = new Checkpoints();
        var (first, firstDispatcher, firstContext, firstServices) = Create(native: false);
        Pump(Run(firstContext, () => first.PushRouteAsync("/")), firstDispatcher);
        Pump(Run(firstContext, () => first.PushRouteAsync("/product/7")), firstDispatcher);
        Pump(Run(firstContext, () => first.PushAsync<Named>()), firstDispatcher);
        Pump(Run(firstContext, () => first.SaveCheckpointAsync(store, "A")), firstDispatcher);
        var saved = store.Snapshot!;
        Require(saved.Locations.SequenceEqual(["/", "/product/7"]));
        Pump(Run(firstContext, () => first.DisposeAsync().AsTask()), firstDispatcher);
        firstServices.Dispose();

        var (nav, dispatcher, context, services) = Create(native: false);
        Task<NavigationRestoreResult> Launch(
            string account = "A",
            CancellationToken token = default
        ) => Run(context, () => nav.RestoreOnLaunchAsync(store, account, token));

        // Even a store returning another account's checkpoint cannot replay it.
        Require(Launch("a").Result == NavigationRestoreResult.Invalid);
        store.Snapshot = saved with { Version = 99 };
        Require(Launch().Result == NavigationRestoreResult.Invalid);
        store.Snapshot = saved with { Locations = ["/", "/removed"] };
        Require(Launch().Result == NavigationRestoreResult.Invalid);
        store.Pending = Task.FromException<NavigationSnapshot?>(new IOException());
        Throws<IOException>(() => Launch().GetAwaiter().GetResult());
        Require(nav.Count == 0);
        store.Pending = null;
        Pump(Run(context, () => nav.SaveCheckpointAsync(store, "A")), dispatcher);
        Require(store.Snapshot is null && Launch().Result == NavigationRestoreResult.Missing);

        var pending = new TaskCompletionSource<NavigationSnapshot?>();
        store.Pending = pending.Task;
        using var cancellation = new CancellationTokenSource();
        var cancelled = Launch(token: cancellation.Token);
        cancellation.Cancel();
        pending.SetResult(saved);
        Throws<OperationCanceledException>(() => Pump(cancelled, dispatcher));
        Require(nav.Count == 0);

        pending = new();
        store.Pending = pending.Task;
        var old = Launch();
        store.Pending = null;
        Require(Launch("B").Result == NavigationRestoreResult.Missing);
        pending.SetResult(saved);
        Pump(old, dispatcher);
        Require(old.Result == NavigationRestoreResult.Superseded && nav.Count == 0);

        store.Snapshot = saved;
        Require(Launch().Result == NavigationRestoreResult.Restored);
        Require(nav.Count == 2 && nav.Current is Product { Args.Id: 7 });
        Require(Launch().Result == NavigationRestoreResult.Superseded);
        Pump(Run(context, () => nav.DisposeAsync().AsTask()), dispatcher);
        services.Dispose();

        (nav, dispatcher, context, services) = Create(native: false);
        pending = new();
        store.Pending = pending.Task;
        var abandoned = Launch();
        Pump(Run(context, () => nav.DisposeAsync().AsTask()), dispatcher);
        services.Dispose();
        pending.SetResult(saved);
        Pump(abandoned, dispatcher);
        Require(abandoned.Result == NavigationRestoreResult.Superseded);

        foreach (bool cold in new[] { true, false })
        {
            (nav, dispatcher, context, services) = Create(native: false);
            var source = new ApplicationActivations();
            var link = new ApplicationActivation(
                ApplicationActivationKind.Uri,
                "myapp://product/8"
            );
            if (cold)
                source.Publish(link);
            using var connection = nav.ConnectActivations(source);
            pending = new();
            store.Pending = pending.Task;
            var reads = store.Reads;
            var attempt = Launch();
            if (!cold)
                source.Publish(link);
            pending.SetResult(saved);
            dispatcher.Drain();
            Pump(attempt, dispatcher);
            Require(attempt.Result == NavigationRestoreResult.Superseded);
            Require(store.Reads == reads + (cold ? 0 : 1));
            Require(nav.Current is Product { Args.Id: 8 });
            Pump(Run(context, () => nav.DisposeAsync().AsTask()), dispatcher);
            services.Dispose();
        }
    }
}
