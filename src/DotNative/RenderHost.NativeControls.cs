namespace DotNative;

/// <summary>A script evaluated by <see cref="WebViewController"/> threw or could not run.</summary>
public sealed class JavaScriptException(string message) : Exception(message);

// Picker, DatePicker, WebView and dialog support. Node state is diffed into the
// render batch; imperative requests (dialogs, scripts, history commands) travel in
// their own small batches so they never depend on a pending render.
public sealed partial class RenderHost
{
    private sealed class PendingDialog(DialogRequest request)
    {
        public DialogRequest Request { get; } = request;
        public TaskCompletionSource<DialogResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ITimer? Timer;
        public CancellationTokenRegistration Registration;
        public bool Sent;
    }

    private sealed class PendingScript(uint node)
    {
        public uint Node { get; } = node;
        public TaskCompletionSource<string> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ITimer? Timer;
        public CancellationTokenRegistration Registration;
    }

    /// <summary>The live host used by <see cref="Dialogs"/>. One host exists per engine session.</summary>
    internal static RenderHost? Active { get; private set; }

    private readonly CommandBuffer _imperative = new(256);
    private readonly Dictionary<uint, PendingDialog> _dialogs = [];
    private readonly Dictionary<uint, PendingScript> _scripts = [];
    private readonly Dictionary<uint, WebViewController> _webControllers = [];
    private uint _lastRequest;
    private uint _webRevision;

    private void ActivateNativeControls() => Active = this;

    private uint NextRequest()
    {
        if (++_lastRequest == 0)
            ++_lastRequest;
        return _lastRequest;
    }

    // Imperative batches are independent of the render diff. During a render or
    // build they are deferred to the dispatcher instead of reentering the transport.
    private void RunImperative(Action send)
    {
        if (_rendering)
            _dispatcher.Post(() =>
            {
                if (!_disposed && !_faulted)
                    send();
            });
        else
            send();
    }

    private void FlushImperative(Action<CommandBuffer> write)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            throw new InvalidOperationException(
                "Transport failed; recreate the native engine session.",
                _transportFailure
            );
        _imperative.Reset();
        write(_imperative);
        try
        {
            _transport.Flush(_imperative.WrittenSpan);
        }
        catch (NativeEngineException error) when (error.StateUnchanged)
        {
            throw;
        }
        catch (Exception error)
        {
            _faulted = true;
            _transportFailure = error;
            throw;
        }
    }

    private uint AnchorId(string? key)
    {
        if (key is null || _current is null)
            return 0;
        foreach (var snapshot in Enumerate(_current))
            if (snapshot.Node.Key == key)
                return snapshot.Id;
        return 0;
    }

    internal Task<DialogResult> ShowDialog(DialogRequest request, CancellationToken cancellation)
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellation.ThrowIfCancellationRequested();
        uint id = NextRequest();
        var pending = new PendingDialog(request);
        _dialogs[id] = pending;
        if (cancellation.CanBeCanceled)
            pending.Registration = cancellation.Register(() =>
                PostSafely(() =>
                {
                    if (FinishDialog(id) is { } cancelled)
                    {
                        cancelled.Completion.TrySetCanceled(cancellation);
                        SendDismiss(id, cancelled);
                    }
                })
            );
        RunImperative(() => PresentDialog(id, pending));
        return pending.Completion.Task;
    }

    private void PresentDialog(uint id, PendingDialog pending)
    {
        if (!_dialogs.ContainsKey(id))
            return;
        try
        {
            FlushImperative(buffer =>
                buffer.ShowDialog(id, pending.Request, AnchorId(pending.Request.AnchorKey))
            );
            pending.Sent = true;
        }
        catch (Exception error)
        {
            FinishDialog(id);
            pending.Completion.TrySetException(error);
            return;
        }
        // Same recovery as Navigator.NativeConfirmationTimeout: a platform that never
        // confirms presentation must not leave the caller waiting forever.
        var timeout = Dialogs.PresentationTimeout;
        if (timeout != Timeout.InfiniteTimeSpan && _dialogs.ContainsKey(id))
            pending.Timer = _clock.CreateTimer(
                _ =>
                    PostSafely(() =>
                    {
                        if (
                            !_dialogs.TryGetValue(id, out var current)
                            || !ReferenceEquals(current, pending)
                            || current.Timer is null
                        )
                            return;
                        Console.Error.WriteLine(
                            $"DotNative: dialog {id} was not presented within {timeout.TotalMilliseconds:0} ms; cancelling."
                        );
                        FinishDialog(id);
                        pending.Completion.TrySetResult(Cancelled(pending.Request, null));
                        SendDismiss(id, pending);
                    }),
                null,
                timeout,
                Timeout.InfiniteTimeSpan
            );
    }

    private void PostSafely(Action action)
    {
        try
        {
            _dispatcher.Post(() =>
            {
                if (!_disposed)
                    action();
            });
        }
        catch (Exception)
        {
            // Dispatcher already stopped: the session is shutting down.
        }
    }

    private PendingDialog? FinishDialog(uint id)
    {
        if (!_dialogs.Remove(id, out var pending))
            return null;
        pending.Timer?.Dispose();
        pending.Timer = null;
        pending.Registration.Dispose();
        return pending;
    }

    private void SendDismiss(uint id, PendingDialog pending)
    {
        if (!pending.Sent || _disposed || _faulted)
            return;
        RunImperative(() =>
        {
            try
            {
                FlushImperative(buffer => buffer.DismissDialog(id));
            }
            catch (NativeEngineException) { }
        });
    }

    private static DialogResult Cancelled(DialogRequest request, string? text)
    {
        // Report dismissal through the cancel button when the dialog has one.
        for (int i = 0; i < request.Buttons.Count; i++)
            if (request.Buttons[i].Role == DialogButtonRole.Cancel)
                return new(i, request.Buttons[i], text);
        return new(-1, null, text);
    }

    private void CompleteDialog(uint id, float number, string text)
    {
        if (!_dialogs.TryGetValue(id, out var pending))
            return;
        if (number == -2)
        {
            // Presented: the user may now take as long as they like.
            pending.Timer?.Dispose();
            pending.Timer = null;
            return;
        }
        FinishDialog(id);
        string? input = pending.Request.HasTextInput ? text : null;
        int index = number == MathF.Truncate(number) && number >= 0 ? (int)number : -1;
        pending.Completion.TrySetResult(
            index < pending.Request.Buttons.Count && index >= 0
                ? new(index, pending.Request.Buttons[index], input)
                : Cancelled(pending.Request, input)
        );
    }

    internal Task<string> EvaluateScript(
        uint node,
        string script,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellation.ThrowIfCancellationRequested();
        if (System.Text.Encoding.UTF8.GetByteCount(script) > 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(script), "Scripts are limited to 1 MiB.");
        uint request = NextRequest();
        var pending = new PendingScript(node);
        _scripts[request] = pending;
        RunImperative(() =>
        {
            if (!_scripts.ContainsKey(request))
                return;
            try
            {
                FlushImperative(buffer => buffer.EvaluateScript(node, request, script));
            }
            catch (Exception error)
            {
                FinishScript(request)?.Completion.TrySetException(error);
            }
        });
        if (timeout != Timeout.InfiniteTimeSpan && _scripts.ContainsKey(request))
            pending.Timer = _clock.CreateTimer(
                _ =>
                    PostSafely(() =>
                        FinishScript(request)
                            ?.Completion.TrySetException(
                                new TimeoutException("The script did not complete in time.")
                            )
                    ),
                null,
                timeout,
                Timeout.InfiniteTimeSpan
            );
        if (cancellation.CanBeCanceled)
            pending.Registration = cancellation.Register(() =>
                PostSafely(() => FinishScript(request)?.Completion.TrySetCanceled(cancellation))
            );
        return pending.Completion.Task;
    }

    private PendingScript? FinishScript(uint request)
    {
        if (!_scripts.Remove(request, out var pending))
            return null;
        pending.Timer?.Dispose();
        pending.Registration.Dispose();
        return pending;
    }

    private void CompleteScript(float status, string text)
    {
        int colon = text.IndexOf(':');
        if (
            colon <= 0
            || !uint.TryParse(
                text.AsSpan(0, colon),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out uint request
            )
            || FinishScript(request) is not { } pending
        )
            return;
        string payload = text[(colon + 1)..];
        if (status == 0)
            pending.Completion.TrySetResult(payload);
        else
            pending.Completion.TrySetException(new JavaScriptException(payload));
    }

    internal void SendWebCommand(uint node, byte command, string argument)
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
        RunImperative(() => FlushImperative(buffer => buffer.WebCommand(node, command, argument)));
    }

    private void WriteNativeControl(uint id, Node node, Node? old)
    {
        switch (node)
        {
            case Picker picker when old is not Picker previous || !picker.SameOptions(previous):
                _buffer.SetPicker(id, picker);
                break;
            case DatePicker date when old is not DatePicker previous || !date.SameOptions(previous):
                _buffer.SetDatePicker(id, date);
                break;
            case WebView web:
                web.Validate();
                var prior = old as WebView;
                if (prior is null || !web.SameSource(prior))
                    _buffer.SetWebSource(id, ++_webRevision, web);
                if (
                    prior is null
                        ? web.AllowedHosts is not null || !web.JavaScriptEnabled
                        : !web.SamePolicy(prior)
                )
                    _buffer.SetWebPolicy(id, web);
                if ((prior?.Bridge ?? "") != web.Bridge)
                    _buffer.SetWebBridge(id, web.Bridge);
                break;
        }
    }

    private static void ValidateNativeControls(Snapshot candidate)
    {
        var controllers = new HashSet<WebViewController>(ReferenceEqualityComparer.Instance);
        foreach (var snapshot in Enumerate(candidate))
            if (
                snapshot.Node is WebView { Controller: { } controller }
                && !controllers.Add(controller)
            )
                throw new InvalidOperationException(
                    "A WebViewController can belong to only one mounted WebView."
                );
    }

    private void CommitNativeControls(List<Snapshot> obsolete, List<Snapshot> updates)
    {
        foreach (var removed in obsolete)
        foreach (var snapshot in Enumerate(removed))
            ReleaseNativeControl(snapshot.Id);
        foreach (var snapshot in updates)
        {
            if (snapshot.Node is not WebView web)
                continue;
            _inputs[snapshot.Id] = web;
            if (_webControllers.TryGetValue(snapshot.Id, out var previous))
            {
                if (ReferenceEquals(previous, web.Controller))
                    continue;
                previous.Detach(this, snapshot.Id);
                _webControllers.Remove(snapshot.Id);
            }
            if (web.Controller is { } controller)
            {
                // A controller moved from a web view removed in this commit.
                foreach (var (other, owner) in _webControllers)
                    if (ReferenceEquals(owner, controller))
                    {
                        owner.Detach(this, other);
                        _webControllers.Remove(other);
                        break;
                    }
                controller.Attach(this, snapshot.Id);
                _webControllers[snapshot.Id] = controller;
            }
        }
    }

    private void ReleaseNativeControl(uint id)
    {
        if (_webControllers.Remove(id, out var controller))
            controller.Detach(this, id);
        foreach (var (request, script) in _scripts.ToArray())
            if (script.Node == id)
                FinishScript(request)
                    ?.Completion.TrySetException(
                        new InvalidOperationException("The WebView was removed.")
                    );
    }

    private void DisposeNativeControls()
    {
        if (ReferenceEquals(Active, this))
            Active = null;
        foreach (var id in _dialogs.Keys.ToArray())
            if (FinishDialog(id) is { } dialog)
                dialog.Completion.TrySetResult(Cancelled(dialog.Request, null));
        foreach (var request in _scripts.Keys.ToArray())
            FinishScript(request)?.Completion.TrySetCanceled();
        foreach (var (id, controller) in _webControllers)
            controller.Detach(this, id);
        _webControllers.Clear();
    }

    private static Uri? WebUri(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri : null;

    // Returns true when the event belongs to these controls and was handled.
    private bool DispatchNativeControl(uint id, NativeEventKind kind, float number, string text)
    {
        switch (kind)
        {
            case NativeEventKind.DialogResult:
                CompleteDialog(id, number, text);
                return true;
            case NativeEventKind.WebScriptResult:
                CompleteScript(number, text);
                return true;
        }
        if (!_inputs.TryGetValue(id, out var node))
            return kind is >= NativeEventKind.DateChanged and <= NativeEventKind.WebMessage;
        switch (node, kind)
        {
            case (Picker picker, NativeEventKind.ValueChanged):
                if (
                    picker.IsEnabled
                    && number == MathF.Truncate(number)
                    && number >= 0
                    && number < picker.Options.Count
                    && (int)number != picker.SelectedIndex
                )
                    picker.OnChanged((int)number);
                return true;
            case (DatePicker date, NativeEventKind.DateChanged):
                if (date.IsEnabled && date.Accept(text) is { } value && value != date.Value)
                    date.Changed(value);
                return true;
            case (WebView web, NativeEventKind.WebNavigationStarted):
                if (WebUri(text) is { } started)
                    web.OnNavigationStarted?.Invoke(started);
                return true;
            case (WebView web, NativeEventKind.WebNavigationFinished):
                if (WebUri(text) is { } finished)
                    web.OnNavigationFinished?.Invoke(finished);
                return true;
            case (WebView web, NativeEventKind.WebUrlChanged):
                if (WebUri(text) is { } changed)
                    web.OnUrlChanged?.Invoke(changed);
                return true;
            case (WebView web, NativeEventKind.WebNavigationFailed):
                int split = text.IndexOf('\n');
                web.OnNavigationFailed?.Invoke(
                    split < 0
                        ? new(text, (long)number, "")
                        : new(text[..split], (long)number, text[(split + 1)..])
                );
                return true;
            case (WebView web, NativeEventKind.WebNavigationBlocked):
                if (
                    WebUri(text) is { Scheme: "http" or "https" } blocked
                    && web.OnNavigationBlocked?.Invoke(blocked) == true
                    && _inputs.TryGetValue(id, out var current)
                    && current is WebView
                )
                    SendWebCommand(id, 4, blocked.AbsoluteUri);
                return true;
            case (WebView web, NativeEventKind.WebMessage):
                web.OnMessage?.Invoke(text);
                return true;
        }
        return kind is >= NativeEventKind.DateChanged and <= NativeEventKind.WebMessage;
    }
}
