using System.Runtime.InteropServices;
using System.Text;
using static SharedCoreDemo.CoveNative;

namespace SharedCoreDemo;

internal sealed record Chat(int Id, uint Unread, string Name, string Preview);

internal sealed record Message(string Body, bool Mine);

internal sealed record Screen(
    uint Connection,
    int Selected,
    string Title,
    Chat[] Chats,
    Message[] Messages,
    nuint Total
);

internal sealed unsafe class Core : IDisposable
{
    private static string Decode(CoveText value) =>
        Encoding.UTF8.GetString(new ReadOnlySpan<byte>(value.ptr, checked((int)value.len)));

    // Serialize calls that borrow the native handle with teardown. Notify runs
    // under the native store lock and must never acquire this gate.
    private readonly object gate = new();
    private nint handle;
    private GCHandle token;
    private Action<Action>? post;
    private Action? changed;
    private TaskCompletionSource? online;
    private int queued;
    private nint Handle => handle != 0 ? handle : throw new ObjectDisposedException(nameof(Core));

    // Construct, read, issue commands and dispose on the owner thread.
    public Core(Action<Action> post, Action changed)
    {
        this.post = post;
        this.changed = changed;
        uint version;
        try
        {
            version = cove_abi_version();
        }
        catch (EntryPointNotFoundException error)
        {
            throw new NotSupportedException(
                $"Expected Cove ABI {COVE_ABI_VERSION}, but the library has no version export.",
                error
            );
        }
        if (version != COVE_ABI_VERSION)
            throw new NotSupportedException(
                $"Expected Cove ABI {COVE_ABI_VERSION}, found {version}."
            );
        handle = cove_start();
        if (handle == 0)
            throw new InvalidOperationException("Could not start the message worker.");
        try
        {
            token = GCHandle.Alloc(this);
            cove_observe(handle, &Notify, (nuint)GCHandle.ToIntPtr(token));
        }
        catch
        {
            cove_free(handle);
            if (token.IsAllocated)
                token.Free();
            throw;
        }
    }

    [UnmanagedCallersOnly]
    private static void Notify(nuint cookie)
    {
        var self = (Core)GCHandle.FromIntPtr((nint)cookie).Target!;
        if (Interlocked.Exchange(ref self.queued, 1) != 0)
            return;
        try
        {
            self.post!(self.Refresh);
        }
        catch (Exception e)
        {
            Volatile.Write(ref self.queued, 0);
            System.Diagnostics.Debug.WriteLine(e);
        }
    }

    private void Refresh()
    {
        lock (gate)
        {
            Volatile.Write(ref queued, 0);
            if (handle == 0)
                return;
            if (online is { } wait && Connection == COVE_ONLINE)
            {
                online = null;
                wait.TrySetResult();
            }
            changed!();
        }
    }

    // Call from the owner thread. The worker keeps connecting independently.
    // A caller cancels its own wait, never another subscriber or the worker.
    public Task WaitForOnlineAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(handle == 0, this);
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);
            if (Connection == COVE_ONLINE)
                return Task.CompletedTask;
            online ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            return online.Task.WaitAsync(cancellationToken);
        }
    }

    public Screen Read()
    {
        CoveView* v;
        nint snapshot;
        lock (gate)
            snapshot = cove_snapshot(Handle, &v);
        // A snapshot owns its spans independently of the core until release.
        if (snapshot == 0)
            throw new InvalidOperationException("Cove could not create a snapshot.");
        try
        {
            var chats = new Chat[checked((int)v->count)];
            for (int i = 0; i < chats.Length; i++)
            {
                var r = v->rows[i];
                chats[i] = new(r.id, r.unread, Decode(r.name), Decode(r.preview));
            }
            var messages = new Message[checked((int)v->length)];
            for (int i = 0; i < messages.Length; i++)
            {
                var line = v->lines[i];
                messages[i] = new(Decode(line.body), line.mine != 0);
            }
            return new(v->connection, v->selected, Decode(v->title), chats, messages, v->total);
        }
        finally
        {
            cove_release(snapshot);
        }
    }

    public int Select(int id)
    {
        lock (gate)
            return cove_select(Handle, id);
    }

    public uint Connection
    {
        get
        {
            lock (gate)
                return cove_connection(Handle);
        }
    }

    public void Burst(uint count)
    {
        lock (gate)
            cove_burst(Handle, count);
    }

    public int Send(string body) => Command(body, true);

    public int Filter(string query) => Command(query, false);

    private int Command(string text, bool send)
    {
        byte[] data = Encoding.UTF8.GetBytes(text);
        fixed (byte* ptr = data)
        {
            var input = new CoveText { ptr = ptr, len = (nuint)data.Length };
            lock (gate)
                return send ? cove_send(Handle, input) : cove_filter(Handle, input);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (handle == 0)
                return;
            cove_observe(handle, null, 0);
            cove_free(handle);
            token.Free();
            handle = 0;
            // Queued Refresh delegates may live until the dispatcher drains.
            post = null;
            changed = null;
            online?.TrySetCanceled();
            online = null;
        }
    }
}
