using System.Collections.Concurrent;
using SharedCoreDemo;
using static SharedCoreDemo.CoveNative;

const int count = 18_000;
const int batch = 32; // Fits the outbox and the 40-line snapshot.
using var queue = new BlockingCollection<Action>();
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));

void Pump(Func<bool> done, string phase)
{
    while (!done())
    {
        if (!queue.TryTake(out var refresh, 10_000, deadline.Token))
            throw new TimeoutException(phase);
        refresh();
    }
}

Core Join(Action changed)
{
    var core = new Core(queue.Add, changed);
    try
    {
        var online = core.WaitForOnlineAsync();
        Pump(() => online.IsCompleted, "Connecting to Cove");
        online.GetAwaiter().GetResult();
        if (core.Select(0) != COVE_OK || core.Read().Title != "Cove Live")
            throw new InvalidOperationException("Expected the live room");
        return core;
    }
    catch
    {
        core.Dispose();
        throw;
    }
}

string Body(int i) => $"Poruka {i:D5} 😄";

void Verify(Screen screen, int first, int last)
{
    if (
        screen.Connection != COVE_ONLINE
        || screen.Total != (nuint)last
        || screen.Messages.Length < last - first + 1
    )
        throw new InvalidOperationException($"Expected {first}..{last}, cursor {screen.Total}");
    for (int i = first; i <= last; i++)
        if (screen.Messages[^(last - i + 1)].Body != $"Smoke · {Body(i)}")
            throw new InvalidOperationException($"Unexpected message at {i}");
}

int sent = 0,
    received = 0;
using (var sender = Join(() => sent++))
using (var receiver = Join(() => received++))
{
    for (int first = 1; first <= count; first += batch)
    {
        int last = Math.Min(first + batch - 1, count);
        for (int i = first; i <= last; i++)
            if (sender.Send(Body(i)) != COVE_OK)
                throw new InvalidOperationException($"Send failed at {i}");
        Pump(
            () =>
                sent > 0
                && received > 0
                && receiver.Read().Total >= (nuint)last
                && sender.Read().Total >= (nuint)last,
            $"Waiting for message {last}"
        );
        Verify(receiver.Read(), first, last);
        Verify(sender.Read(), first, last);
        sent = received = 0;
    }
}
using var restarted = Join(() => { });
Verify(restarted.Read(), count - 39, count);
Console.WriteLine($"PASS: {count} ordered messages, sender echoes and cold HTTP restore");
