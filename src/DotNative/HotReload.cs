using System.Reflection.Metadata;

[assembly: MetadataUpdateHandler(typeof(DotNative.HotReload))]

namespace DotNative;

// Called by a managed development host after supported code deltas are applied.
// This hook itself cannot patch code in a NativeAOT binary.
public static class HotReload
{
    private static readonly object Gate = new();
    private static readonly List<WeakReference<RenderHost>> Hosts = [];
    private static readonly List<(
        WeakReference<Navigator> Navigator,
        IUiDispatcher Dispatcher
    )> Navigators = [];

    internal static void Register(Navigator navigator, IUiDispatcher dispatcher)
    {
        lock (Gate)
        {
            Navigators.RemoveAll(x => !x.Navigator.TryGetTarget(out _));
            Navigators.Add((new(navigator), dispatcher));
        }
    }

    internal static void Unregister(Navigator navigator)
    {
        lock (Gate)
            Navigators.RemoveAll(x =>
                !x.Navigator.TryGetTarget(out var target) || ReferenceEquals(target, navigator)
            );
    }

    internal static void Register(RenderHost host)
    {
        lock (Gate)
        {
            Hosts.RemoveAll(x => !x.TryGetTarget(out _));
            Hosts.Add(new(host));
        }
    }

    internal static void Unregister(RenderHost host)
    {
        lock (Gate)
            Hosts.RemoveAll(x => !x.TryGetTarget(out var target) || ReferenceEquals(target, host));
    }

    public static void UpdateApplication(Type[]? updatedTypes)
    {
        RenderHost[] live;
        (Navigator, IUiDispatcher)[] navigators;
        lock (Gate)
        {
            navigators = Navigators
                .Select(x =>
                    (Navigator: x.Navigator.TryGetTarget(out var n) ? n : null, x.Dispatcher)
                )
                .Where(x => x.Navigator is not null)
                .Select(x => (x.Navigator!, x.Dispatcher))
                .ToArray();
            var targets = new List<RenderHost>();
            foreach (var reference in Hosts)
                if (reference.TryGetTarget(out var host))
                    targets.Add(host);
            live = targets.ToArray();
        }
        // Screens are recreated (keeping arguments and scopes) before hosts rebuild.
        foreach (var (navigator, dispatcher) in navigators)
        {
            try
            {
                dispatcher.Post(() => navigator.ReloadScreens(updatedTypes));
            }
            catch (Exception)
            {
                // Dispatcher stopped: the session is shutting down.
            }
        }
        foreach (var host in live)
            host.RequestRebuild();
    }
}
