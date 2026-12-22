using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DotNative;
using Microsoft.Extensions.DependencyInjection;

namespace MobileProbe;

public sealed class App(Navigator navigator) : Component
{
    public static async Task Main()
    {
        var builder = DotNativeApplication.CreateBuilder();
        builder.Services.AddDotNativeNavigation(options =>
        {
            options.HandleDeepLinks = true;
            options.Routes.Schemes.Add("probe-scheme");
            options
                .Routes.Map<Home>("/", "Home")
                .Map<Room>("/room", "Room")
                .Map<Draft>("/draft", "Draft")
                .Map<Inbox>("/inbox", "Inbox");
        });
        var app = builder.Build();
        var lifecycle = app.Services.GetRequiredService<IApplicationLifecycle>();
        var nav = app.Services.GetRequiredService<Navigator>();
        var session = Guid.NewGuid().ToString("N");
        string? traceOverride = null; // Set by the harness for Android and the simulator.
        var path =
            traceOverride
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "lifecycle.log"
            );
        Room.TestInput = File.Exists(path + ".recreate");
        var store = new ProbeStore(path + ".checkpoint");
        var pending = new List<ApplicationActivity> { lifecycle.Activity };
        lifecycle.Changed += pending.Add;
        app.Run<App>();
        await Task.Yield();
        void Error(Exception error) => File.AppendAllText(path, error.ToString());
        var linking = File.Exists(path + ".link");
        if (linking)
        {
            // The iOS scene delivers the initial URL as it becomes active.
            var active = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            void Activate(ApplicationActivity activity)
            {
                if (activity == ApplicationActivity.Active)
                    active.TrySetResult();
            }
            lifecycle.Changed += Activate;
            Activate(lifecycle.Activity);
            await active.Task;
            lifecycle.Changed -= Activate;
            await Task.Yield();
        }
        var result = await nav.RestoreOnLaunchAsync(store, "A");
        void Mark(string stage) => File.AppendAllText(path, $"{session} {stage} {result}\n");
        if (linking)
        {
            lifecycle.Changed -= pending.Add;
            await Task.Delay(500);
            if (
                result != NavigationRestoreResult.Superseded
                || nav.Current is not Inbox
                || nav.Count != 2
                || Inbox.Created != 1
                || Room.Created != 0
                || await store.ReadAsync("A", default) is not { Locations: ["/", "/room"] }
            )
                throw new InvalidOperationException("Cold link did not win exactly once");
            Mark("Linked");
            return;
        }
        if (File.Exists(path + ".logout"))
        {
            if (
                result != NavigationRestoreResult.Missing
                || nav.Count != 0
                || await store.ReadAsync("B", default) != null
            )
                throw new InvalidOperationException("A previous account survived logout");
            await nav.PushRouteAsync("/");
            if (nav.Count != 1 || nav.Current is not Home)
                throw new InvalidOperationException("A did not start clean");
            lifecycle.Changed -= pending.Add;
            await nav.PushRouteAsync("/room");
            await nav.SaveCheckpointAsync(store, "A");
            File.WriteAllText(path + ".link", "pending");
            Mark("CleanLogin");
            return;
        }
        if (result == NavigationRestoreResult.Missing)
        {
            await nav.PushRouteAsync("/");
            await nav.PushRouteAsync("/room");
        }
        if (nav.Count != 2 || nav.Current is not Room)
            throw new InvalidOperationException("Expected the room stack");
        if (store.HasPartial)
        {
            store.CheckPartial();
            var account = nav.ObserveCheckpoints(lifecycle, store, "A", Error);
            await account.DisposeAsync();
            await store.WriteAsync("A", null, default);
            if (!await nav.RestoreAsync(["/", "/inbox"]) || nav.Current is not Inbox)
                throw new InvalidOperationException("Account switch failed");
            await nav.ObserveCheckpoints(lifecycle, store, "B", Error).DisposeAsync();
            if (
                await store.ReadAsync("A", default) != null
                || await store.ReadAsync("B", default)
                    is not { AccountId: "B", Locations: ["/", "/inbox"] }
            )
                throw new InvalidOperationException("Cross-account write");
            await store.WriteAsync("B", null, default);
            File.WriteAllText(path + ".logout", "done");
            lifecycle.Changed -= pending.Add;
            Mark("RecoveredAndSwitched");
            return;
        }
        _ = nav.ObserveCheckpoints(lifecycle, store, "A", Error);
        void Record(ApplicationActivity activity) =>
            File.AppendAllText(path, $"{session} {activity} {result}\n");

        lifecycle.Changed -= pending.Add;
        foreach (var activity in pending)
            Record(activity);
        if (result == NavigationRestoreResult.Restored && !Room.TestInput)
        {
            bool started = lifecycle.Activity == ApplicationActivity.Active;
            bool interrupted = false;
            void Ready()
            {
                if (started && interrupted)
                    Mark("InterruptedWrite");
            }
            void Activated(ApplicationActivity activity)
            {
                Record(activity);
                if (activity == ApplicationActivity.Active)
                {
                    lifecycle.Changed -= Activated;
                    started = true;
                    Ready();
                }
            }
            if (!started)
                lifecycle.Changed += Activated;
            store.PartialWritten = () =>
            {
                interrupted = true;
                Ready();
            };
            await nav.PushRouteAsync("/draft");
        }
        else
            lifecycle.Changed += Record;
    }

    public override Element Build() => new NavigationHost(navigator);
}

public sealed class Home : Component
{
    public override Element Build() => new Text("Home");
}

public sealed class Room : Component
{
    public static int Created;

    public Room() => ++Created;

    public static bool TestInput;
    private readonly State<string> _draft = new("");
    private readonly State<string> _secret = new("");

    public override Element Build() =>
        TestInput
            ? new VStack(
                new Text($"Draft length {_draft.Value.Length}"),
                new TextField(_draft).Height(48),
                new Text($"Masked length {_secret.Value.Length}"),
                new TextField(_secret)
                {
                    Input = new()
                    {
                        IsPassword = true,
                        Action = TextInputAction.Done,
                        Autofill = TextAutofill.Password,
                        Autocorrect = false,
                    },
                }.Height(48)
            )
            : new VStack(new Text("Room"), new TextField(_draft).Height(48));
}

public sealed class Draft : Component
{
    public override Element Build() => new Text("Draft");
}

public sealed class Inbox : Component
{
    public static int Created;

    public Inbox() => ++Created;

    public override Element Build() => new Text("Inbox");
}

// Only the fixed test routes can occur here, so one location per line is sufficient.
internal sealed class ProbeStore(string prefix) : INavigationStateStore
{
    public Action? PartialWritten { get; set; }
    public bool HasPartial => File.Exists(prefix + ".A.tmp");

    public void CheckPartial()
    {
        if (File.ReadAllText(prefix + ".A.tmp") != "partial")
            throw new InvalidOperationException("Expected interrupted temporary file");
    }

    public Task<NavigationSnapshot?> ReadAsync(
        string accountId,
        CancellationToken cancellationToken
    )
    {
        var path = prefix + "." + accountId;
        if (!File.Exists(path))
            return Task.FromResult<NavigationSnapshot?>(null);
        var lines = File.ReadAllLines(path);
        return Task.FromResult<NavigationSnapshot?>(
            new NavigationSnapshot(int.Parse(lines[0]), lines[1], lines[2..])
        );
    }

    public Task WriteAsync(
        string accountId,
        NavigationSnapshot? snapshot,
        CancellationToken cancellationToken
    )
    {
        var path = prefix + "." + accountId;
        if (snapshot is null)
        {
            File.Delete(path);
            File.Delete(path + ".tmp");
        }
        else if (snapshot.Locations is ["/", "/room", "/draft"] && PartialWritten != null)
        {
            // Deliberately suspend this write before replacing the complete record.
            File.WriteAllText(path + ".tmp", "partial");
            PartialWritten();
            return Task.Delay(Timeout.Infinite, cancellationToken);
        }
        else
        {
            File.WriteAllLines(
                path + ".tmp",
                (string[])[snapshot.Version.ToString(), snapshot.AccountId, .. snapshot.Locations]
            );
            File.Move(path + ".tmp", path, true);
        }
        return Task.CompletedTask;
    }
}
