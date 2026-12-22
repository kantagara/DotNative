using DotNative.Hosting;
using DotNative.Plugins;

namespace DotNative;

// Confined to the session UI dispatcher. Coalesce commits while a native change is in flight.
internal sealed class DesktopMenuHost(
    MethodChannel channel,
    DispatcherSynchronizationContext context,
    CancellationToken stopping
)
{
    private MenuEntry[] current = [],
        installed = [];
    private long firstId = 1;
    private bool updating;
    private CancellationTokenSource? listener;

    internal void Commit(MenuEntry[] entries)
    {
        current = entries;
        if (
            updating
            || stopping.IsCancellationRequested
            || (entries.Length == 0 && installed.Length == 0)
        )
            return;
        updating = true;
        context.Post(state => _ = ApplyAsync(), null);
    }

    private async Task ApplyAsync()
    {
        try
        {
            while (!ReferenceEquals(installed, current) && !stopping.IsCancellationRequested)
            {
                var next = current;
                if (SameStructure(installed, next))
                {
                    var changes = Changes(installed, next, firstId);
                    if (changes.Length != 0)
                        await channel.InvokeAsync("update", changes, stopping);
                }
                else
                {
                    listener?.Cancel();
                    listener = null;
                    firstId += installed.Length;
                    if (next.Length == 0)
                        await channel.InvokeAsync("clear", null, stopping);
                    else
                    {
                        var items = next.Select((entry, i) => entry.Encode(firstId + i)).ToArray();
                        await channel.InvokeAsync("install", items, stopping);
                        listener = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                        _ = ListenAsync(listener);
                    }
                }
                installed = next;
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Could not update application menu: {error}");
        }
        finally
        {
            updating = false;
        }
    }

    internal static bool SameStructure(MenuEntry[] before, MenuEntry[] after)
    {
        if (before.Length != after.Length)
            return false;
        for (int i = 0; i < before.Length; i++)
            if (!before[i].SameShape(after[i]))
                return false;
        return true;
    }

    internal static object[] Changes(MenuEntry[] before, MenuEntry[] after, long firstId) =>
        after
            .Select((entry, i) => (entry, i))
            .Where(pair =>
                pair.entry.Item.IsEnabled != before[pair.i].Item.IsEnabled
                || pair.entry.Item.IsChecked != before[pair.i].Item.IsChecked
            )
            .Select(pair =>
                (object)
                    new Dictionary<string, object?>
                    {
                        ["id"] = firstId + pair.i,
                        ["enabled"] = pair.entry.Item.IsEnabled,
                        ["checked"] = pair.entry.Item.IsChecked,
                    }
            )
            .ToArray();

    private async Task ListenAsync(CancellationTokenSource owner)
    {
        var token = owner.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var result = await channel.InvokeAsync("next", null, token);
                if (result is not long id || token.IsCancellationRequested)
                    return;
                var index = id - firstId;
                if (index < 0 || index >= current.Length || !SameStructure(installed, current))
                    continue;
                _ = ExecuteAsync(current[index].Item, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Menu listener stopped: {error}");
        }
        finally
        {
            if (ReferenceEquals(owner, listener))
                listener = null;
            owner.Dispose();
        }
    }

    private static async Task ExecuteAsync(MenuItem item, CancellationToken token)
    {
        try
        {
            await item.InvokeAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Menu action {item.Title} failed: {error}");
        }
    }
}
