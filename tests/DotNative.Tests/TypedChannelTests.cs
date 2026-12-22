using System.Buffers.Binary;
using System.Collections.Concurrent;
using DotNative;
using DotNative.Plugins;

/// <summary>Typed runtime: handshake, sync quadrants, host calls (callbacks) and streams.</summary>
internal static class TypedChannelTests
{
    private static readonly NativeContract Contract = new("test.typed", 2, "aaaa1111bbbb2222");
    private static readonly NativeContract HostContract = new(
        "test.typed.host",
        1,
        "hhhh1111hhhh2222"
    );
    private static readonly ChannelId Meta = NamedChannels.GetId("test.typed#contract", 1);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    public static void Run()
    {
        SyncOnUiThreadInProcessRepliesInlineWithoutBlockingOrPosting();
        SyncFromBackgroundThreadWhileUiThreadPumps();
        SyncNotCompletedCancelsAndFails();
        SyncTimeoutOnUiAndBackgroundThreads();
        RemoteSyncBlocksUiWhileReplyArrivesFromAnotherThread();
        ReentrantSyncHostCallIsServicedDuringRemoteWait();
        SyncErrorsAreNativeChannelExceptions();
        HandshakeMatchSharesOneCallAndCaches();
        HandshakeMismatchNamesBothSidesAndIsCached();
        HandshakeLegacyProceeds();
        HandshakeTransportFailureIsNotCached();
        SyncFirstCallHandshakesSynchronously();
        AsyncCancellationSendsKindTwoAndErrorsAreMapped();
        InvalidArgumentsBecomeInvalidData();
        CallbackSyncAsyncAndBackground();
        CallbackErrorMapping();
        CallbackRejectsWrongHashMissingHandlerAndUnknownMethod();
        CallbackSyncPathRules();
        CallbackShutdown();
        CallbackShutdownRace();
        RetiredRegistrations();
        CallbackCancellationFailure();
        CallbackNativeCancelCancelsToken();
        CallbackInvalidReplyAndRegistration();
        StreamDataEndErrorAndCancel();
    }

    // ---- sync quadrants -------------------------------------------------------------

    private static void SyncOnUiThreadInProcessRepliesInlineWithoutBlockingOrPosting()
    {
        var (channels, fake, ui) = Create(inProcess: true, inline: false);
        fake.Handle = request => new(0, 42L);
        var started = DateTime.UtcNow;
        var result = channels.InvokeSync(Contract.Id, "add", Args(("a", 1L)));
        Check((long)result! == 42, "in-process result");
        Check(ui.Posts == 0, "UI-thread sync call must not post to the dispatcher");
        Check(fake.Sent.Single().ThreadId == Environment.CurrentManagedThreadId, "send on caller");
        Check(DateTime.UtcNow - started < TimeSpan.FromSeconds(2), "never blocks");
        Check(fake.Sent.Single().Method == "add", "method on the wire");
        channels.Dispose();
    }

    private static void SyncFromBackgroundThreadWhileUiThreadPumps()
    {
        var (channels, fake, ui) = Create(inProcess: true, inline: false);
        fake.Handle = request => new(0, "ok");
        int uiThread = Environment.CurrentManagedThreadId;
        var call = Task.Run(() => channels.InvokeSync(Contract.Id, "echo", null));
        Until(() => call.IsCompleted, ui);
        Check((string)call.GetAwaiter().GetResult()! == "ok", "background result");
        Check(fake.Sent.Single().ThreadId == uiThread, "send ran on the UI thread");
        channels.Dispose();
    }

    private static void SyncNotCompletedCancelsAndFails()
    {
        var (channels, fake, ui) = Create(inProcess: true);
        var error = Throws<NativeChannelException>(() =>
            channels.InvokeSync(Contract.Id, "slow", null)
        );
        Check(error.Code == "sync_not_completed", "code " + error.Code);
        Check(fake.Sent.Select(s => s.Kind).SequenceEqual([1u, 2u]), "cancel sent as kind 2");
        channels.Dispose();
    }

    private static void SyncTimeoutOnUiAndBackgroundThreads()
    {
        var (channels, fake, ui) = Create(inProcess: false);
        channels.SyncTimeout = TimeSpan.FromMilliseconds(150);
        var error = Throws<NativeChannelException>(() =>
            channels.InvokeSync(Contract.Id, "slow", null)
        );
        Check(error.Code == "sync_timeout", "ui timeout " + error.Code);
        Check(error.Message.Contains("preview connection"), "message names the connection");
        Check(fake.Sent.Select(s => s.Kind).SequenceEqual([1u, 2u]), "cancel after timeout");
        fake.Sent.Clear();
        var background = Task.Run(() => channels.InvokeSync(Contract.Id, "slow", null));
        Until(() => background.IsCompleted, ui);
        var failure = Throws<NativeChannelException>(() => background.GetAwaiter().GetResult());
        Check(failure.Code == "sync_timeout", "background timeout");
        Until(() => fake.Sent.Count == 2, ui);
        Check(fake.Sent.Select(s => s.Kind).SequenceEqual([1u, 2u]), "background cancel");
        channels.Dispose();
    }

    private static void RemoteSyncBlocksUiWhileReplyArrivesFromAnotherThread()
    {
        var (channels, fake, ui) = Create(inProcess: false);
        int replier = -1;
        fake.OnSend = request =>
        {
            if (request.Kind == 1)
                Task.Run(() =>
                {
                    Thread.Sleep(80);
                    replier = Environment.CurrentManagedThreadId;
                    channels.AcceptReply(ReplyBytes(request.Id, 0, 7L));
                });
        };
        var result = channels.InvokeSync(Contract.Id, "add", null);
        Check((long)result! == 7, "remote result");
        Check(replier != Environment.CurrentManagedThreadId, "reply from another thread");
        channels.Dispose();
    }

    private static void ReentrantSyncHostCallIsServicedDuringRemoteWait()
    {
        var (channels, fake, ui) = Create(inProcess: false);
        var callbacks = new Callbacks();
        using var registration = NativeCallbacks.Register(channels, callbacks);
        byte[]? hostReply = null;
        fake.OnSend = request =>
        {
            if (request.Kind != 1)
                return;
            Task.Run(() =>
            {
                using var done = new ManualResetEventSlim();
                channels.AcceptSyncHostCall(
                    HostRequest(5, "add", Args(("a", 1L), ("b", 2L))),
                    reply =>
                    {
                        hostReply = reply;
                        done.Set();
                    }
                );
                if (!done.Wait(Limit))
                    return;
                channels.AcceptReply(ReplyBytes(request.Id, 0, "after"));
            });
        };
        var result = channels.InvokeSync(Contract.Id, "outer", null);
        Check((string)result! == "after", "outer call completed");
        Check(hostReply is not null, "host call replied");
        Check(
            callbacks.LastThread == Environment.CurrentManagedThreadId,
            "handler ran on the waiting UI thread"
        );
        var (status, value) = ParseSyncReply(hostReply!, 5);
        Check(status == 0 && (long)value! == 3, "sync host reply");
        Check(ui.Posts >= 1, "drain was also posted for the non-waiting case");
        channels.Dispose();
    }

    private static void SyncErrorsAreNativeChannelExceptions()
    {
        var (channels, fake, ui) = Create(inProcess: true);
        ui.Inline = true;
        fake.Handle = request =>
            new(
                1,
                new Dictionary<string, object?>
                {
                    ["code"] = "sample.not_found",
                    ["message"] = "gone",
                    ["details"] = "d",
                }
            );
        var typed = TypedChannel.Get(channels, Contract);
        fake.HandleMeta = true;
        var error = Throws<NativeChannelException>(() => typed.Invoke("find", null));
        Check(
            error.Code == "sample.not_found"
                && error.Message == "gone"
                && (string?)error.Details == "d",
            "mapped error"
        );
        channels.Dispose();
    }

    // ---- handshake ------------------------------------------------------------------

    private static void HandshakeMatchSharesOneCallAndCaches()
    {
        var (channels, fake, ui) = Create(inProcess: true, inline: false);
        ui.Inline = true;
        fake.HandleMeta = true;
        fake.Handle = request => new(0, 1L);
        var typed = TypedChannel.Get(channels, Contract);
        Check(ReferenceEquals(typed, TypedChannel.Get(channels, Contract)), "cached per session");
        var first = typed.InvokeAsync("one", null);
        var second = typed.InvokeAsync("two", null);
        Check(fake.Sent.Count(s => s.Channel == Meta.Value) == 1, "one shared handshake");
        Check(!fake.Sent.Any(s => s.Channel == Contract.Id.Value), "no call before the handshake");
        PumpAsync(fake, channels, first, second);
        Await(first);
        Await(second);
        var third = typed.InvokeAsync("three", null);
        PumpAsync(fake, channels, third);
        Await(third);
        Check(fake.Sent.Count(s => s.Channel == Meta.Value) == 1, "handshake not repeated");
        Check(
            fake.Sent.Count(s => s.Channel == Contract.Id.Value && s.Kind == 1) == 3,
            "three calls"
        );
        Check(fake.Sent.First(s => s.Channel == Meta.Value).Method == "describe", "describe");
        channels.Dispose();
    }

    private static void HandshakeMismatchNamesBothSidesAndIsCached()
    {
        var (channels, fake, ui) = Create(inProcess: true);
        ui.Inline = true;
        fake.HandleMeta = true;
        fake.NativeVersion = 1;
        fake.NativeHash = "4be2000000000000";
        fake.Handle = request => new(0, null);
        var typed = TypedChannel.Get(channels, Contract);
        var error = ThrowsAsync<NativeContractMismatchException>(() =>
            typed.InvokeAsync("x", null)
        );
        Check(error.Code == "contract_mismatch", "code");
        foreach (
            var part in new[]
            {
                "test.typed",
                "v2",
                "aaaa1111bbbb2222",
                "v1",
                "4be2000000000000",
                "dotnative plugin generate",
            }
        )
            Check(error.Message.Contains(part), "message mentions " + part + ": " + error.Message);
        Check(
            error.ActualVersion == 1
                && error.ActualHash == "4be2000000000000"
                && error.ExpectedVersion == 2,
            "properties"
        );
        int meta = fake.Sent.Count(s => s.Channel == Meta.Value);
        ThrowsAsync<NativeContractMismatchException>(() => typed.InvokeAsync("x", null));
        Throws<NativeContractMismatchException>(() => typed.Invoke("x", null));
        Check(fake.Sent.Count(s => s.Channel == Meta.Value) == meta, "mismatch cached");
        Check(!fake.Sent.Any(s => s.Channel == Contract.Id.Value), "no call after mismatch");
        channels.Dispose();
    }

    private static void HandshakeLegacyProceeds()
    {
        foreach (var code in new[] { "missing_plugin", "not_implemented" })
        {
            var (channels, fake, ui) = Create(inProcess: true);
            ui.Inline = true;
            fake.Handle = request =>
                request.Channel == Meta.Value
                    ? new(
                        1,
                        new Dictionary<string, object?> { ["code"] = code, ["message"] = "none" }
                    )
                    : new(0, "legacy");
            var typed = TypedChannel.Get(channels, Contract);
            Check((string)Await(typed.InvokeAsync("m", null))! == "legacy", "legacy async " + code);
            Check((string)typed.Invoke("m", null)! == "legacy", "legacy sync");
            Check(fake.Sent.Count(s => s.Channel == Meta.Value) == 1, "legacy verified once");
            channels.Dispose();
        }
    }

    private static void HandshakeTransportFailureIsNotCached()
    {
        var (channels, fake, ui) = Create(inProcess: true);
        ui.Inline = true;
        int attempts = 0;
        fake.Handle = request =>
        {
            if (request.Channel != Meta.Value)
                return new(0, "ok");
            return ++attempts == 1
                ? new(
                    1,
                    new Dictionary<string, object?> { ["code"] = "transport", ["message"] = "down" }
                )
                : new(0, Describe(Contract.Version, Contract.Hash));
        };
        var typed = TypedChannel.Get(channels, Contract);
        var error = ThrowsAsync<NativeChannelException>(() => typed.InvokeAsync("m", null));
        Check(error.Code == "transport", "failure surfaces");
        Check((string)Await(typed.InvokeAsync("m", null))! == "ok", "retried handshake");
        Check(attempts == 2, "two handshakes");
        channels.Dispose();
    }

    private static void SyncFirstCallHandshakesSynchronously()
    {
        var (channels, fake, ui) = Create(inProcess: true);
        fake.HandleMeta = true;
        fake.Handle = request => new(0, 9L);
        var typed = TypedChannel.Get(channels, Contract);
        Check((long)typed.Invoke("m", null)! == 9, "sync result");
        Check(
            fake.Sent.Select(s => s.Channel).SequenceEqual([Meta.Value, Contract.Id.Value]),
            "handshake then call"
        );
        Check(ui.Posts == 0, "fully synchronous on the UI thread");
        channels.Dispose();
    }

    // ---- async ----------------------------------------------------------------------

    private static void AsyncCancellationSendsKindTwoAndErrorsAreMapped()
    {
        var (channels, fake, ui) = Create(inProcess: true, inline: false);
        ui.Inline = true;
        fake.HandleMeta = true;
        var typed = TypedChannel.Get(channels, Contract);
        using var cancellation = new CancellationTokenSource();
        var hold = typed.InvokeAsync("hold", null, cancellation.Token);
        PumpUntil(fake, channels, () => fake.Sent.Any(s => s.Kind == 1 && s.Method == "hold"));
        cancellation.Cancel();
        try
        {
            Await(hold);
            throw new Exception("cancelled call completed");
        }
        catch (OperationCanceledException) { }
        Check(fake.Sent.Any(s => s.Kind == 2 && s.Channel == Contract.Id.Value), "kind 2 sent");
        fake.Handle = request =>
            new(
                1,
                new Dictionary<string, object?>
                {
                    ["code"] = "vendor.bad",
                    ["message"] = "m",
                    ["details"] = 5L,
                }
            );
        var failing = typed.InvokeAsync("bad", null);
        PumpAsync(fake, channels, failing);
        var error = ThrowsAsync<NativeChannelException>(() => failing);
        Check(
            error.Code == "vendor.bad" && error.Message == "m" && (long)error.Details! == 5,
            "async error mapped"
        );
        channels.Dispose();
    }

    private static void InvalidArgumentsBecomeInvalidData()
    {
        var (channels, fake, ui) = Create(inProcess: true);
        ui.Inline = true;
        fake.HandleMeta = true;
        var typed = TypedChannel.Get(channels, Contract);
        var huge = new string('x', PluginCodec.MaximumBytes + 1);
        var error = ThrowsAsync<NativeChannelException>(() =>
            typed.InvokeAsync("m", Args(("s", huge)))
        );
        Check(error.Code == "invalid_data", "async " + error.Code);
        error = Throws<NativeChannelException>(() => typed.Invoke("m", Args(("s", huge))));
        Check(error.Code == "invalid_data", "sync " + error.Code);
        channels.Dispose();
    }

    // ---- callbacks ------------------------------------------------------------------

    private static void CallbackSyncAsyncAndBackground()
    {
        var (channels, fake, ui) = Create(inProcess: true);
        var callbacks = new Callbacks();
        using var registration = NativeCallbacks.Register(channels, callbacks);
        int main = Environment.CurrentManagedThreadId;

        // Async request, sync method: runs on the UI thread.
        channels.AcceptHostCall(HostRequest(11, "add", Args(("a", 4L), ("b", 5L))));
        var reply = HostReply(fake, 11);
        Check(
            reply.Channel == HostContract.Id.Value && reply.Status == 0 && (long)reply.Value! == 9,
            "sync via async path"
        );
        Check(callbacks.LastThread == main, "sync ran on UI thread");

        // Async method on the UI dispatcher.
        channels.AcceptHostCall(HostRequest(12, "echo", Args(("text", "hi"))));
        Until(() => fake.HostReplies.ContainsKey(12), ui);
        Check((string)HostReply(fake, 12).Value! == "hi!", "async reply");
        Check(callbacks.LastThread == main, "async handler started on UI thread");

        // Background async method on the pool.
        channels.AcceptHostCall(HostRequest(13, "bgAsync", null));
        Until(() => fake.HostReplies.ContainsKey(13), ui);
        Check((long)HostReply(fake, 13).Value! == 1, "pool reply");
        Check(callbacks.LastThread != main, "background async ran off the UI thread");

        // Background sync method over the async path runs off the UI thread too.
        channels.AcceptHostCall(HostRequest(14, "bg", null));
        Until(() => fake.HostReplies.ContainsKey(14), ui);
        Check(callbacks.LastThread != main, "background sync off the UI thread");
        Check(fake.HostReplyThreads[14] == main, "reply is sent from the UI thread");
        channels.Dispose();
    }

    private static void CallbackErrorMapping()
    {
        var (channels, fake, ui) = Create(inProcess: true);
        using var registration = NativeCallbacks.Register(channels, new Callbacks());
        channels.AcceptHostCall(HostRequest(21, "fail", Args(("kind", "native"))));
        var native = HostReply(fake, 21);
        var map = (Dictionary<string, object?>)native.Value!;
        Check(
            native.Status == 1
                && (string)map["code"]! == "sample.rejected"
                && (string)map["message"]! == "no"
                && (string)map["details"]! == "why",
            "NativeChannelException keeps fields"
        );
        channels.AcceptHostCall(HostRequest(22, "fail", Args(("kind", "cancel"))));
        Check(HostReply(fake, 22).Status == 2, "OperationCanceledException is status 2");
        channels.AcceptHostCall(HostRequest(23, "fail", Args(("kind", "other"))));
        var other = (Dictionary<string, object?>)HostReply(fake, 23).Value!;
        Check(
            (string)other["code"]! == "exception"
                && (string)other["message"]! == "boom"
                && ((string)other["details"]!).Contains("InvalidOperationException"),
            "other exception"
        );
        channels.AcceptHostCall(HostRequest(24, "failAsync", Args(("kind", "native"))));
        Until(() => fake.HostReplies.ContainsKey(24), ui);
        Check(
            (string)((Dictionary<string, object?>)HostReply(fake, 24).Value!)["code"]!
                == "sample.rejected",
            "async NativeChannelException"
        );
        channels.AcceptHostCall(HostRequest(25, "failAsync", Args(("kind", "cancel"))));
        Until(() => fake.HostReplies.ContainsKey(25), ui);
        Check(HostReply(fake, 25).Status == 2, "async cancellation");
        channels.AcceptHostCall(HostRequest(26, "failAsync", Args(("kind", "other"))));
        Until(() => fake.HostReplies.ContainsKey(26), ui);
        Check(
            (string)((Dictionary<string, object?>)HostReply(fake, 26).Value!)["code"]!
                == "exception",
            "async other"
        );
        channels.Dispose();
    }

    private static void CallbackRejectsWrongHashMissingHandlerAndUnknownMethod()
    {
        var (channels, fake, ui) = Create(inProcess: true);
        // No handler registered yet.
        channels.AcceptHostCall(HostRequest(31, "add", Args(("a", 1L), ("b", 1L))));
        Check(ErrorCode(HostReply(fake, 31)) == "missing_callback", "missing_callback");
        using var registration = NativeCallbacks.Register(channels, new Callbacks());
        channels.AcceptHostCall(
            HostRequest(32, "add", Args(("a", 1L), ("b", 1L)), hash: "deadbeef")
        );
        var mismatch = (Dictionary<string, object?>)HostReply(fake, 32).Value!;
        Check((string)mismatch["code"]! == "contract_mismatch", "contract_mismatch");
        var text = (string)mismatch["message"]!;
        Check(
            text.Contains("deadbeef") && text.Contains(HostContract.Hash) && text.Contains("v1"),
            "mismatch names both: " + text
        );
        channels.AcceptHostCall(HostRequest(33, "nope", null));
        Check(ErrorCode(HostReply(fake, 33)) == "not_implemented", "not_implemented");
        var inline = ParseSyncReply(
            channels.InvokeHostInline(HostRequest(34, "add", null, hash: "bad")),
            34
        );
        Check(inline.Status == 1, "inline mismatch");
        channels.Dispose();
    }

    private static void CallbackSyncPathRules()
    {
        var (channels, _, ui) = Create(inProcess: true);
        var callbacks = new Callbacks();
        using var registration = NativeCallbacks.Register(channels, callbacks);
        var ok = ParseSyncReply(
            channels.InvokeHostInline(HostRequest(41, "add", Args(("a", 2L), ("b", 3L)))),
            41
        );
        Check(ok.Status == 0 && (long)ok.Value! == 5, "inline result");
        var asyncOnly = ParseSyncReply(
            channels.InvokeHostInline(HostRequest(42, "echo", Args(("text", "x")))),
            42
        );
        Check(ErrorCodeOf(asyncOnly.Value) == "sync_unsupported", "sync_unsupported");
        var missing = ParseSyncReply(channels.InvokeHostInline(new byte[3]), 0);
        Check(missing.Status == 1, "garbage request still replies");

        // Preview: SyncBackground runs on the calling thread, Sync on the dispatcher.
        byte[]? backgroundReply = null;
        int caller = -1;
        Task.Run(() =>
            {
                caller = Environment.CurrentManagedThreadId;
                channels.AcceptSyncHostCall(
                    HostRequest(43, "bg", null),
                    reply => backgroundReply = reply
                );
            })
            .Wait(Limit);
        Check(
            backgroundReply is not null && callbacks.LastThread == caller,
            "SyncBackground ran on the caller"
        );
        byte[]? posted = null;
        var worker = Task.Run(() =>
            channels.AcceptSyncHostCall(
                HostRequest(44, "add", Args(("a", 1L), ("b", 1L))),
                reply => posted = reply
            )
        );
        worker.Wait(Limit);
        Check(posted is null, "UI sync call waits for the UI thread");
        Until(() => posted is not null, ui);
        Check(callbacks.LastThread == Environment.CurrentManagedThreadId, "ran on UI thread");
        channels.Dispose();
    }

    private static void CallbackShutdown()
    {
        var (channels, _, ui) = Create(inProcess: false);
        var callbacks = new Callbacks();
        using var registration = NativeCallbacks.Register(channels, callbacks);
        var replies = new List<byte[]>();
        void Queue(long id) =>
            channels.AcceptSyncHostCall(
                HostRequest(id, "add", Args(("a", 1L), ("b", 2L))),
                replies.Add
            );
        Queue(71);
        channels.Dispose();
        Check(replies.Count == 1, "shutdown must reply without pumping the UI");
        Queue(72);
        Check(replies.Count == 2, "late calls must not wait for the retired dispatcher");
        ui.Pump();
        Check(replies.Count == 2 && callbacks.LastThread == 0, "no replay or user callbacks");
        for (int i = 0; i < replies.Count; i++)
        {
            var reply = ParseSyncReply(replies[i], 71 + i);
            Check(ErrorCodeOf(reply.Value) == "disposed", "shutdown error");
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.NoInlining
    )]
    private static (IDisposable Token, WeakReference Owner, WeakReference Handler) Retire(
        bool unregister
    )
    {
        var (channels, _, _) = Create(inProcess: false);
        var handler = new Callbacks();
        var token = NativeCallbacks.Register(channels, handler);
        if (unregister)
        {
            token.Dispose();
            using var replacement = NativeCallbacks.Register(channels, handler);
            token.Dispose();
            var reply = channels.InvokeHostInline(HostRequest(83, "bg", null));
            Check(ParseSyncReply(reply, 83).Status == 0, "stale token removed replacement");
        }
        channels.Dispose();
        return (token, new(channels), new(handler));
    }

    private static void RetiredRegistrations()
    {
        var retired = Enumerable.Range(0, 64).Select(i => Retire(i % 2 == 0)).ToArray();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(
            retired.All(r => !r.Owner.IsAlive && !r.Handler.IsAlive),
            "tokens retained callbacks"
        );
        GC.KeepAlive(retired);
    }

    private static void CallbackShutdownRace()
    {
        var (channels, _, ui) = Create(inProcess: false);
        var callbacks = new Callbacks();
        using var registration = NativeCallbacks.Register(channels, callbacks);
        var replies = new ConcurrentBag<byte[]>();
        using var started = new ManualResetEventSlim();
        var worker = Task.Run(() =>
        {
            for (int id = 1; id <= 1024; id++)
            {
                channels.AcceptSyncHostCall(HostRequest(id, "add", null), replies.Add);
                if (id == 1)
                    started.Set();
            }
        });
        Check(started.Wait(Limit), "reader started");
        channels.Dispose();
        Check(worker.Wait(Limit), "reader returned");
        Check(replies.Count == 1024, "all callers released before pumping");
        ui.Pump();
        Check(replies.Count == 1024 && callbacks.LastThread == 0, "no replay");
        var ids = replies.Select(bytes => BinaryPrimitives.ReadInt64LittleEndian(bytes));
        Check(
            ids.Order().SequenceEqual(Enumerable.Range(1, 1024).Select(i => (long)i)),
            "reply ids"
        );
    }

    private static void CallbackCancellationFailure()
    {
        var (channels, fake, ui) = Create(inProcess: false);
        var callbacks = new Callbacks();
        using var registration = NativeCallbacks.Register(channels, callbacks);
        channels.AcceptHostCall(HostRequest(81, "badCancel", null));
        channels.AcceptHostCall(HostRequest(82, "wait", null));
        var error = Throws<AggregateException>(() => channels.Dispose());
        Check(error.GetBaseException().Message == "cancel failed", "cancellation failure surfaced");
        Until(() => callbacks.TokenCancelled, ui);
        Check(fake.Detached && fake.HostReplies.IsEmpty, "detach despite cancellation failure");
    }

    private static void CallbackNativeCancelCancelsToken()
    {
        var (channels, fake, ui) = Create(inProcess: true);
        var callbacks = new Callbacks();
        using var registration = NativeCallbacks.Register(channels, callbacks);
        channels.AcceptHostCall(HostRequest(51, "wait", null));
        Check(!fake.HostReplies.ContainsKey(51), "still running");
        channels.AcceptHostCall(HostPacket(51, HostContract.Id.Value, 2, []));
        Until(() => fake.HostReplies.ContainsKey(51), ui);
        Check(
            callbacks.TokenCancelled && HostReply(fake, 51).Status == 2,
            "token cancelled, status 2"
        );
        channels.Dispose();
    }

    private static void CallbackInvalidReplyAndRegistration()
    {
        var (channels, fake, ui) = Create(inProcess: true);
        var registration = NativeCallbacks.Register(channels, new Callbacks());
        Throws<InvalidOperationException>(() =>
            NativeCallbacks.Register(channels, new Callbacks())
        );
        channels.AcceptHostCall(HostRequest(61, "unencodable", null));
        Check(ErrorCode(HostReply(fake, 61)) == "invalid_reply", "invalid_reply");
        channels.AcceptHostCall(HostRequest(62, "huge", null));
        Check(ErrorCode(HostReply(fake, 62)) == "invalid_reply", "oversized reply");
        registration.Dispose();
        channels.AcceptHostCall(HostRequest(63, "add", null));
        Check(ErrorCode(HostReply(fake, 63)) == "missing_callback", "unregistered");
        NativeCallbacks.Register(channels, new Callbacks()).Dispose();
        channels.Dispose();
    }

    // ---- streams --------------------------------------------------------------------

    private static void StreamDataEndErrorAndCancel()
    {
        var (channels, fake, ui) = Create(inProcess: true);
        ui.Inline = true;
        fake.HandleMeta = true;
        var streamChannel = NamedChannels.GetId("test.typed#count", 2).Value;
        int next = 0;
        string failure = "";
        fake.Handle = request =>
        {
            if (request.Channel != streamChannel)
                return new(0, null);
            switch (request.Method)
            {
                case "next" when failure != "":
                    return new(
                        0,
                        new Dictionary<string, object?>
                        {
                            ["event"] = "error",
                            ["code"] = failure,
                            ["message"] = "failed",
                            ["details"] = "x",
                        }
                    );
                case "next":
                    return new(
                        0,
                        ++next <= 2
                            ? new Dictionary<string, object?>
                            {
                                ["event"] = "data",
                                ["value"] = (long)next,
                            }
                            : new Dictionary<string, object?> { ["event"] = "end" }
                    );
                default:
                    return new(0, null);
            }
        };
        var typed = TypedChannel.Get(channels, Contract);
        var items = new List<long>();
        Task.Run(async () =>
            {
                await foreach (var item in typed.StreamAsync("count", Args(("total", 2L))))
                    items.Add((long)item!);
            })
            .Wait(Limit);
        Check(items.SequenceEqual([1L, 2L]), "data then end");
        Check(
            fake.Sent.Single(s => s.Method == "listen").Args!.ContainsKey("total"),
            "listen carries arguments"
        );
        Check(
            fake.Sent.Any(s => s.Method == "cancel" && s.Channel == streamChannel),
            "cancel on completion"
        );

        failure = "sample.not_found";
        var error = ThrowsAsync<NativeChannelException>(async () =>
        {
            await foreach (var _ in typed.StreamAsync("count", null)) { }
        });
        Check(
            error.Code == "sample.not_found"
                && error.Message == "failed"
                && (string?)error.Details == "x",
            "stream error mapped"
        );

        failure = "";
        next = 0;
        fake.Sent.Clear();
        Task.Run(async () =>
            {
                await foreach (var _ in typed.StreamAsync("count", null))
                    break;
            })
            .Wait(Limit);
        Check(fake.Sent.Any(s => s.Method == "cancel"), "disposing the enumerator sends cancel");

        using var token = new CancellationTokenSource();
        fake.Sent.Clear();
        fake.Handle = request =>
            request.Method == "next" && request.Channel == streamChannel ? null : new Resp(0, null);
        var pending = Task.Run(async () =>
        {
            await foreach (var _ in typed.StreamAsync("count", null, token.Token)) { }
        });
        Until(() => fake.Sent.Any(s => s.Method == "next"));
        token.Cancel();
        try
        {
            pending.Wait(Limit);
            throw new Exception("cancelled stream completed");
        }
        catch (AggregateException error2) when (error2.InnerException is OperationCanceledException)
        { }
        channels.Dispose();
    }

    // ---- harness --------------------------------------------------------------------

    private sealed record Req(
        long Id,
        uint Channel,
        uint Kind,
        string? Method,
        Dictionary<string, object?>? Args,
        int ThreadId
    );

    private sealed record Resp(uint Status, object? Value);

    private sealed record HostReplyPacket(uint Channel, uint Status, object? Value);

    private sealed class Fake : IPluginTransport
    {
        private readonly ConcurrentQueue<byte[]> _queued = new();
        public PlatformChannels Owner = null!;
        public bool InProcess;
        public bool Detached;

        public void Detach(PlatformChannels channels) => Detached = true;

        public bool Inline = true;
        public bool HandleMeta;
        public uint NativeVersion = Contract.Version;
        public string NativeHash = Contract.Hash;
        public Func<Req, Resp?>? Handle;
        public Action<Req>? OnSend;
        public ConcurrentQueue<Req> Sent = new();
        public ConcurrentDictionary<long, HostReplyPacket> HostReplies = new();
        public ConcurrentDictionary<long, int> HostReplyThreads = new();

        public void SendPlugin(ReadOnlySpan<byte> message)
        {
            var id = BinaryPrimitives.ReadInt64LittleEndian(message);
            var channel = BinaryPrimitives.ReadUInt32LittleEndian(message[8..]);
            var kind = BinaryPrimitives.ReadUInt32LittleEndian(message[12..]);
            if (kind == 4)
            {
                var value = PluginCodec.Decode(message[20..]);
                HostReplies[id] = new(
                    channel,
                    BinaryPrimitives.ReadUInt32LittleEndian(message[16..]),
                    value
                );
                HostReplyThreads[id] = Environment.CurrentManagedThreadId;
                return;
            }
            string? method = null;
            Dictionary<string, object?>? args = null;
            if (kind == 1)
            {
                var call = (Dictionary<string, object?>)PluginCodec.Decode(message[16..])!;
                method = (string)call["method"]!;
                args = call["arguments"] as Dictionary<string, object?>;
            }
            var request = new Req(
                id,
                channel,
                kind,
                method,
                args,
                Environment.CurrentManagedThreadId
            );
            Sent.Enqueue(request);
            OnSend?.Invoke(request);
            if (kind != 1)
                return;
            Resp? response = null;
            if (HandleMeta && channel == Meta.Value)
                response = new(0, Describe(NativeVersion, NativeHash));
            else
                response = Handle?.Invoke(request);
            if (response is null)
                return;
            var bytes = ReplyBytes(id, response.Status, response.Value);
            if (Inline)
                Owner.AcceptReply(bytes);
            else
                _queued.Enqueue(bytes);
        }

        public bool TryPumpReplies(PlatformChannels channels)
        {
            while (_queued.TryDequeue(out var reply))
                channels.AcceptReply(reply);
            return InProcess;
        }
    }

    private sealed class QueueDispatcher : IUiDispatcher
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private readonly ConcurrentQueue<Action> _queue = new();
        private int _posts;

        /// <summary>Run posted work immediately (async-only tests).</summary>
        public bool Inline;

        public int Posts => Volatile.Read(ref _posts);

        public bool CheckAccess() => Environment.CurrentManagedThreadId == _thread;

        public void Post(Action action)
        {
            Interlocked.Increment(ref _posts);
            if (Inline)
                action();
            else
                _queue.Enqueue(action);
        }

        public void Pump()
        {
            while (_queue.TryDequeue(out var action))
                action();
        }
    }

    private static (PlatformChannels Channels, Fake Fake, QueueDispatcher Ui) Create(
        bool inProcess,
        bool inline = true
    )
    {
        var ui = new QueueDispatcher();
        var fake = new Fake { InProcess = inProcess, Inline = inline };
        var channels = new PlatformChannels(ui, fake);
        fake.Owner = channels;
        return (channels, fake, ui);
    }

    private sealed class Callbacks : NativeCallbackHandler
    {
        public override NativeContract Contract => HostContract;
        public int LastThread;
        public volatile bool TokenCancelled;

        public override NativeCallbackKind Describe(string method) =>
            method switch
            {
                "add" or "fail" or "unencodable" or "huge" => NativeCallbackKind.Sync,
                "bg" => NativeCallbackKind.SyncBackground,
                "echo" or "failAsync" or "wait" or "badCancel" => NativeCallbackKind.Async,
                "bgAsync" => NativeCallbackKind.AsyncBackground,
                "outer" => NativeCallbackKind.Sync,
                _ => NativeCallbackKind.Unknown,
            };

        public override object? Invoke(
            string method,
            IReadOnlyDictionary<string, object?> arguments
        )
        {
            LastThread = Environment.CurrentManagedThreadId;
            switch (method)
            {
                case "add":
                    return (long)arguments["a"]! + (long)arguments["b"]!;
                case "bg":
                    return 1L;
                case "unencodable":
                    return new object();
                case "huge":
                    return new string('x', PluginCodec.MaximumBytes + 1);
                case "fail":
                    throw Make((string)arguments["kind"]!);
                default:
                    return base.Invoke(method, arguments);
            }
        }

        public override async ValueTask<object?> InvokeAsync(
            string method,
            IReadOnlyDictionary<string, object?> arguments,
            CancellationToken cancellationToken
        )
        {
            LastThread = Environment.CurrentManagedThreadId;
            switch (method)
            {
                case "echo":
                    await Task.Yield();
                    return (string)arguments["text"]! + "!";
                case "bgAsync":
                    return 1L;
                case "badCancel":
                    var wait = Task.Delay(Timeout.Infinite, cancellationToken);
                    using (cancellationToken.Register(() => throw new Exception("cancel failed")))
                        await wait;
                    return null;
                case "wait":
                    try
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        TokenCancelled = true;
                        throw;
                    }
                    return null;
                case "failAsync":
                    await Task.Yield();
                    throw Make((string)arguments["kind"]!);
                default:
                    return await base.InvokeAsync(method, arguments, cancellationToken);
            }
        }
    }

    private static Exception Make(string kind) =>
        kind switch
        {
            "native" => new NativeChannelException("sample.rejected", "no", "why"),
            "cancel" => new OperationCanceledException(),
            _ => new InvalidOperationException("boom"),
        };

    private static Dictionary<string, object?> Describe(uint version, string hash) =>
        new()
        {
            ["version"] = (long)version,
            ["hash"] = hash,
            ["generator"] = 1L,
        };

    private static Dictionary<string, object?>? Args(
        params (string Name, object? Value)[] fields
    ) => PluginArgs.Create(fields);

    private static byte[] ReplyBytes(long id, uint status, object? value)
    {
        var payload = PluginCodec.Encode(value);
        var result = new byte[12 + payload.Length];
        BinaryPrimitives.WriteInt64LittleEndian(result, id);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), status);
        payload.CopyTo(result, 12);
        return result;
    }

    private static byte[] HostPacket(long id, uint channel, uint kind, byte[] payload)
    {
        var result = new byte[16 + payload.Length];
        BinaryPrimitives.WriteInt64LittleEndian(result, id);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), channel);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), kind);
        payload.CopyTo(result, 16);
        return result;
    }

    private static byte[] HostRequest(
        long id,
        string method,
        Dictionary<string, object?>? arguments,
        string? hash = null
    ) =>
        HostPacket(
            id,
            HostContract.Id.Value,
            1,
            PluginCodec.Encode(
                new Dictionary<string, object?>
                {
                    ["method"] = method,
                    ["arguments"] = arguments ?? new Dictionary<string, object?>(),
                    ["hash"] = hash ?? HostContract.Hash,
                }
            )
        );

    private static (uint Status, object? Value) ParseSyncReply(byte[] reply, long expectedId)
    {
        Check(
            BinaryPrimitives.ReadInt64LittleEndian(reply) == expectedId,
            "reply carries the call id"
        );
        return (
            BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(8)),
            PluginCodec.Decode(reply.AsSpan(12))
        );
    }

    private static HostReplyPacket HostReply(Fake fake, long id) =>
        fake.HostReplies.TryGetValue(id, out var reply)
            ? reply
            : throw new Exception($"No reply for host call {id}");

    private static string? ErrorCode(HostReplyPacket reply) => ErrorCodeOf(reply.Value);

    private static string? ErrorCodeOf(object? value) =>
        (value as Dictionary<string, object?>)?.GetValueOrDefault("code") as string;

    private static void PumpAsync(Fake fake, PlatformChannels channels, params Task[] tasks) =>
        PumpUntil(fake, channels, () => tasks.All(t => t.IsCompleted));

    private static void PumpUntil(Fake fake, PlatformChannels channels, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!condition())
        {
            fake.TryPumpReplies(channels);
            if (DateTime.UtcNow > deadline)
                throw new Exception("Timed out waiting for the typed channel test condition");
            Thread.Sleep(1);
        }
    }

    private static void Until(Func<bool> condition, QueueDispatcher? ui = null)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!condition())
        {
            ui?.Pump();
            if (DateTime.UtcNow > deadline)
                throw new Exception("Timed out waiting for the typed channel test condition");
            Thread.Sleep(1);
        }
    }

    private static object? Await(Task<object?> task) =>
        task.WaitAsync(Limit).GetAwaiter().GetResult();

    private static T Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T error)
        {
            return error;
        }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    private static T ThrowsAsync<T>(Func<Task> action)
        where T : Exception
    {
        try
        {
            action().WaitAsync(Limit).GetAwaiter().GetResult();
        }
        catch (T error)
        {
            return error;
        }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    private static void Check(bool condition, string what)
    {
        if (!condition)
            throw new Exception("Typed channel check failed: " + what);
    }
}
