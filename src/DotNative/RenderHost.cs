#if DOTNATIVE_RENDER_TIMINGS
using System.Diagnostics;
#endif

namespace DotNative;

// One instance owns one native engine session. All public operations except
// RequestRebuild run on the OS main thread supplied by the runner dispatcher.
public sealed partial class RenderHost : IDisposable
{
    private sealed record Snapshot(
        uint Id,
        Node Node,
        Snapshot[] Children,
        ControlProperties Control
    );

    private readonly Component _root;
    private readonly IUiDispatcher _dispatcher;
    private readonly Hosting.DispatcherSynchronizationContext _synchronizationContext;
    private readonly ICommandTransport _transport;
    private Exception? _transportFailure;
    private readonly CommandBuffer _buffer = new();
    private readonly Dictionary<(string Family, string Hash), uint> _registeredFonts = new();
    private Dictionary<(string Family, string Hash), uint> _pendingFonts = new();
    private readonly ElementResolver _resolver;
    private ElementResolver.Entry? _resolved;
    private DesktopMenuHost? _menu;
    private DesktopWindowHost? _window;

    internal void AttachMenu(
        Component owner,
        Plugins.IPlatformChannels channels,
        NativePlatform platform,
        CancellationToken stopping
    )
    {
        _resolver.MenuOwner = owner;
        _resolver.MenuPlatform = platform;
        _window = new DesktopWindowHost(
            Plugins.NamedChannels.Get(channels, "dotnative.desktop-window"),
            _synchronizationContext,
            stopping
        );
        _menu = new DesktopMenuHost(
            Plugins.NamedChannels.Get(channels, "dotnative.desktop-menu"),
            _synchronizationContext,
            stopping
        );
    }

    private int _forceRebuild;
    private Dictionary<uint, Action> _clicks = [];
    private Dictionary<uint, Node> _inputs = [];
    private Snapshot? _current;
    private uint _lastId;
    private readonly Dictionary<uint, InteractionState> _interactionStates = [];

    // Committed child -> parent ids, so an interaction change re-diffs only the
    // changed node and its ancestors instead of the whole tree.
    private readonly Dictionary<uint, uint> _parents = [];
    private readonly HashSet<uint> _interactionDirty = [];

    // Original descriptions whose diff wrote commands in the current transaction;
    // used to attribute a rejected batch to an ErrorBoundary.
    private readonly List<Node> _touched = [];
    private int _queued;
    private volatile bool _disposed;
    private bool _rendering,
        _faulted;
    private float _width,
        _height,
        _safeTop,
        _safeBottom,
        _keyboard;
    private bool _viewportDirty = true;
    internal int LastResolvedElements => _resolver.Visited;
    internal int LastDiffedNodes { get; private set; }

    public RenderHost(
        Component root,
        IUiDispatcher dispatcher,
        ICommandTransport transport,
        TimeProvider? clock = null
    )
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _synchronizationContext = new(dispatcher);
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _resolver = new ElementResolver(ScheduleRender);
        _clock = clock ?? TimeProvider.System;
        VerifyThread();
        HotReload.Register(this);
        ActivateNativeControls();
    }

    public void SetViewport(float width, float height)
    {
        VerifyUsable();
        Styling.Nonnegative(width);
        Styling.Nonnegative(height);
        if (Math.Abs(_width - width) < float.Epsilon && Math.Abs(_height - height) < float.Epsilon)
            return;
        _width = width;
        _height = height;
        _viewportDirty = true;
        RequestRebuild();
    }

    public void SetWindowInsets(float top, float bottom, float keyboard)
    {
        VerifyUsable();
        Styling.Nonnegative(top);
        Styling.Nonnegative(bottom);
        Styling.Nonnegative(keyboard);
        if (
            Math.Abs(_safeTop - top) < float.Epsilon
            && Math.Abs(_safeBottom - bottom) < float.Epsilon
            && Math.Abs(_keyboard - keyboard) < float.Epsilon
        )
            return;
        _safeTop = top;
        _safeBottom = bottom;
        _keyboard = keyboard;
        RequestRebuild();
    }

    public void RequestRebuild()
    {
        Interlocked.Exchange(ref _forceRebuild, 1);
        ScheduleRender();
    }

    private void ScheduleRender()
    {
        if (_disposed || Interlocked.Exchange(ref _queued, 1) != 0)
            return;
        try
        {
            _dispatcher.Post(RenderPending);
        }
        catch
        {
            Interlocked.Exchange(ref _queued, 0);
            throw;
        }
    }

    public void RenderNow() => Render(force: true);

    /// <summary>
    /// Renders if a change asked for it and it has not run yet. Call at the end of each native frame, so that
    /// what changed during the frame is shown by it and not by the next one.
    /// </summary>
    public void RenderPending()
    {
        if (Interlocked.Exchange(ref _queued, 0) == 0 || _disposed || _faulted)
            return;
        Render(force: false);
    }

    private void Render(bool force)
    {
        VerifyUsable();
        if (BuildScope.Reads is not null)
            throw new InvalidOperationException("Nested rendering is forbidden.");
        Interlocked.Exchange(ref _queued, 0);
#if DOTNATIVE_RENDER_TIMINGS
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long renderStart = Stopwatch.GetTimestamp();
#endif
        _rendering = true;
        force |= Interlocked.Exchange(ref _forceRebuild, 0) != 0;
        uint lastId = _lastId;
        (ErrorBoundary Boundary, Exception Error)[] caught = [];
        try
        {
            // Resolve dirty branches before writing commands; reuse clean descriptions.
            // Failed Build leaves the committed tree/subscriptions intact.
            BuildScope.Reads = new();
            ElementResolver.Entry next;
            var lifetime = new BuildContext.Lifetime();
            try
            {
                next = _resolver.Resolve(
                    _root,
                    _resolved,
                    new BuildContext(lifetime)
                        .With(new ViewportSize(_width, _height))
                        .With(new WindowInsets(_safeTop, _safeBottom, _keyboard))
                        .With(Localization.Current),
                    force
                );
            }
            finally
            {
                lifetime.Active = false;
                BuildScope.Reads = null;
            }
            _buffer.Reset();
            _touched.Clear();
            // Commands outside any node description belong to the host.
            bool hostCommands = _viewportDirty;
            if (_viewportDirty)
                _buffer.SetViewport(_width, _height);
            hostCommands |= WriteLayoutDirection();
            _pendingMotions = new(_motions);
            _pendingFonts = new(_registeredFonts);
            BeginGestureTransaction();
            var obsolete = new List<Snapshot>();
            var updates = new List<Snapshot>();
            LastDiffedNodes = 0;
            Snapshot candidate = Diff(next.Node, _current, obsolete, updates);
            ValidateControllers(candidate);
            if (_current?.Id != candidate.Id)
            {
                hostCommands = true;
                _buffer.SetRoot(candidate.Id);
            }
            foreach (var removed in obsolete)
                DeleteTree(removed);
            WriteAccessibilityRequests(candidate);
#if DOTNATIVE_RENDER_TIMINGS
            bool hasCommands = !_buffer.IsEmpty;
            long flushStart = Stopwatch.GetTimestamp();
            long flushEnd = flushStart;
#endif
            bool flushed = false;
            try
            {
                Flush();
#if DOTNATIVE_RENDER_TIMINGS
                flushEnd = Stopwatch.GetTimestamp();
#endif
                flushed = true;
            }
            catch (NativeEngineException rejected) when (rejected.StateUnchanged)
            {
                // Native kept the last committed tree. Leave _current, _resolved,
                // callbacks, inputs, motions, fonts and resolver subscriptions as
                // committed, and reuse the ids that native never created. Dirty
                // resolver entries and dirty flags stay set, so the next render
                // diffs the same changes against what native really has.
                _lastId = lastId;
                _pendingMotions = [];
                _pendingFonts = [];
                AbortGestureTransaction();
                var target = hostCommands ? null : RejectedBoundary(next);
                if (target is not { } owner)
                    throw;
                // The boundary renders its fallback on the next (scheduled) render.
                owner.Entry.Error = rejected;
                owner.Entry.ErrorGeneration = owner.Boundary.Generation;
                owner.Entry.Changed();
                caught = [(owner.Boundary, rejected)];
                if (force)
                    Interlocked.Exchange(ref _forceRebuild, 1);
            }
            if (flushed)
            {
                caught = Commit(next, candidate, obsolete, updates);
#if DOTNATIVE_RENDER_TIMINGS
                if (hasCommands)
                {
                    long end = Stopwatch.GetTimestamp();
                    long bytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                    long elapsed = Stopwatch.GetElapsedTime(renderStart, end).Ticks;
                    long flush = Stopwatch.GetElapsedTime(flushStart, flushEnd).Ticks;
                    Console.Error.WriteLine(
                        $"DN_RENDER {DateTime.UtcNow.Ticks} {elapsed} {flush} {bytes} {LastDiffedNodes}"
                    );
                }
#endif
            }
        }
        catch
        {
            // A failed full rebuild must remain full on the next attempt.
            if (force)
                Interlocked.Exchange(ref _forceRebuild, 1);
            throw;
        }
        finally
        {
            _resolver.Clear();
            _touched.Clear();
            _rendering = false;
        }
        ReportBoundaryErrors(caught);
    }

    private (ErrorBoundary Boundary, Exception Error)[] Commit(
        ElementResolver.Entry next,
        Snapshot candidate,
        List<Snapshot> obsolete,
        List<Snapshot> updates
    )
    {
        _registeredFonts.Clear();
        foreach (var font in _pendingFonts)
            _registeredFonts.Add(font.Key, font.Value);
        CommitLayoutDirection();
        _current = candidate;
        AccessibilityRevision++;
        _motions = _pendingMotions;
        foreach (var removed in obsolete)
        foreach (var snapshot in Enumerate(removed))
        {
            _parents.Remove(snapshot.Id);
            _interactionStates.Remove(snapshot.Id);
            _motions.Remove(snapshot.Id);
            _clicks.Remove(snapshot.Id);
            _inputs.Remove(snapshot.Id);
        }
        foreach (var snapshot in updates)
        {
            foreach (var child in snapshot.Children)
                _parents[child.Id] = snapshot.Id;
            if (!snapshot.Node.IsEnabled)
                _interactionStates.Remove(snapshot.Id);
            if (snapshot.Node is Button button)
                _clicks[snapshot.Id] = button.OnClick;
            if (
                snapshot.Node
                is IInteractive
                    or TextField
                    or ScrollView
                    or MeasuredItem
                    or Switch
                    or Slider
                    or RadioButton
                    or NativeNavigationNode
                    or NativeNavigationPage
                    or NativeHeaderNode
                    or NativeModalNode
            )
                _inputs[snapshot.Id] = snapshot.Node;
        }
        CommitGestures(obsolete, updates);
        CommitNativeControls(obsolete, updates);
        CommitAccessibility(obsolete, updates);
        var caught = _resolver.Commit();
        _resolved = next;
        if (_resolver.PendingMenu is { } menu)
            _menu?.Commit(menu);
        if (_resolver.PendingWindow is { } window)
            _window?.Commit(window);
        _viewportDirty = false;
        _accessibilityDirty = false;
        _interactionDirty.Clear();
        UpdateMotionTimer();
        return caught;
    }

    private void ReportBoundaryErrors((ErrorBoundary Boundary, Exception Error)[] caught)
    {
        List<Exception>? failures = null;
        foreach (var (boundary, error) in caught)
            if (boundary.OnError is { } report)
                try
                {
                    _synchronizationContext.Run(() => report(error));
                }
                catch (Exception failure)
                {
                    (failures ??= []).Add(failure);
                }
        if (failures is [var single])
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(single).Throw();
        if (failures is not null)
            throw new AggregateException(failures);
    }

    // Finds the innermost committed boundary whose subtree owns every command of
    // the rejected batch. Boundaries already showing their fallback, and boundary
    // instances that are not mounted yet, pass the error outward. Runs only after
    // a rejection, so the full candidate walk costs nothing per frame.
    private (ErrorBoundary Boundary, ElementResolver.Entry Entry)? RejectedBoundary(
        ElementResolver.Entry root
    )
    {
        if (_touched.Count == 0)
            return null;
        var owners = new Dictionary<Node, ElementResolver.Entry?>(
            ReferenceEqualityComparer.Instance
        );
        var enclosing = new Dictionary<ElementResolver.Entry, ElementResolver.Entry?>(
            ReferenceEqualityComparer.Instance
        );
        void Walk(ElementResolver.Entry entry, ElementResolver.Entry? boundary)
        {
            if (entry.Source is ErrorBoundary)
            {
                enclosing[entry] = boundary;
                boundary = entry;
            }
            // Descendants overwrite: a node belongs to its deepest producer.
            owners[entry.Node] = boundary;
            foreach (var child in entry.Children)
                Walk(child, boundary);
        }
        Walk(root, null);

        ElementResolver.Entry? common = null;
        for (int i = 0; i < _touched.Count; i++)
        {
            if (!owners.TryGetValue(_touched[i], out var owner) || owner is null)
                return null;
            if (i == 0)
            {
                common = owner;
                continue;
            }
            var ancestors = new HashSet<ElementResolver.Entry>(ReferenceEqualityComparer.Instance);
            for (var item = common; item is not null; item = enclosing[item])
                ancestors.Add(item);
            while (owner is not null && !ancestors.Contains(owner))
                owner = enclosing[owner];
            if ((common = owner) is null)
                return null;
        }
        for (var item = common; item is not null; item = enclosing[item])
        {
            var committed = item.Mounted ? item : item.Committed;
            if (!item.ShowingFallback && committed is { Mounted: true, ShowingFallback: false })
                return ((ErrorBoundary)item.Source, committed);
        }
        return null;
    }

    public bool DispatchClick(uint nodeId)
    {
        VerifyUsable();
        if (_inputs.TryGetValue(nodeId, out var control) && !control.IsEnabled)
            return false;
        if (!_clicks.TryGetValue(nodeId, out var action))
            return false;
        _synchronizationContext.Run(action);
        return true;
    }

    // Retained subtrees can share a controller with a newly mounted sibling.
    // Visit them too, without creating iterator objects for every retained node.
    private static void ValidateControllers(Snapshot candidate)
    {
        HashSet<object>? controllers = null;
        Visit(candidate);

        void Visit(Snapshot snapshot)
        {
            object? controller = snapshot.Node switch
            {
                ScrollView scroll => scroll.Controller,
                WebView web => web.Controller,
                _ => null,
            };
            if (controller is not null)
            {
                controllers ??= new(ReferenceEqualityComparer.Instance);
                if (!controllers.Add(controller))
                    throw new InvalidOperationException(
                        snapshot.Node is ScrollView
                            ? "A ScrollController can belong to only one mounted ScrollView."
                            : "A WebViewController can belong to only one mounted WebView."
                    );
            }
            foreach (var child in snapshot.Children)
                Visit(child);
        }
    }

    // Parents come before their children, and siblings keep their order.
    private static IEnumerable<Snapshot> Enumerate(Snapshot root)
    {
        var waiting = new Stack<Snapshot>();
        waiting.Push(root);
        while (waiting.TryPop(out var snapshot))
        {
            yield return snapshot;
            for (int i = snapshot.Children.Length - 1; i >= 0; i--)
                waiting.Push(snapshot.Children[i]);
        }
    }

    internal Action<ApplicationActivation>? ActivationReceived { get; set; }

    /// <summary>Dispatch a platform input event on the owning UI thread.</summary>
    public void DispatchInput(uint id, NativeEventKind kind, float number, string text)
    {
        VerifyUsable();
        ArgumentNullException.ThrowIfNull(text);
        if (
            !Enum.IsDefined(kind)
            || !float.IsFinite(number)
            || kind
                is NativeEventKind.FocusChanged
                    or NativeEventKind.PressedChanged
                    or NativeEventKind.HoverChanged
                && number is not (0 or 1)
        )
            return;
        _synchronizationContext.Run(() => DispatchInputCore(id, kind, number, text));
    }

    private void DispatchInputCore(uint id, NativeEventKind kind, float number, string text)
    {
        if (id == 0 && kind is NativeEventKind.OpenUri or NativeEventKind.OpenNotification)
        {
            ActivationReceived?.Invoke(
                new(
                    kind == NativeEventKind.OpenUri
                        ? ApplicationActivationKind.Uri
                        : ApplicationActivationKind.Notification,
                    text
                )
            );
            return;
        }
        if (id == 0 && kind == NativeEventKind.LocaleChanged)
        {
            DispatchLocale(number, text);
            return;
        }
        if (
            kind
            is NativeEventKind.FocusChanged
                or NativeEventKind.PressedChanged
                or NativeEventKind.HoverChanged
        )
        {
            if (!_inputs.TryGetValue(id, out var interactive))
                return;
            var flag = kind switch
            {
                NativeEventKind.FocusChanged => InteractionState.Focused,
                NativeEventKind.PressedChanged => InteractionState.Pressed,
                _ => InteractionState.Hovered,
            };
            var before = _interactionStates.GetValueOrDefault(id);
            var after = number != 0 && interactive.IsEnabled ? before | flag : before & ~flag;
            if (before != after)
            {
                _interactionStates[id] = after;
                // Mark the node and its committed ancestors; clean siblings keep
                // the reference-equality short-circuit.
                for (uint current = id; _interactionDirty.Add(current); )
                    if (!_parents.TryGetValue(current, out current))
                        break;
                ScheduleRender();
            }
            if (kind != NativeEventKind.FocusChanged)
                return;
        }
        if (DispatchNativeControl(id, kind, number, text))
            return;
        if (kind == NativeEventKind.Click)
        {
            DispatchClick(id);
            return;
        }
        if (IsAccessibilityEvent(kind))
        {
            DispatchAccessibility(id, kind, number, text);
            return;
        }
        if (kind is >= NativeEventKind.Tap and <= NativeEventKind.GestureAction)
        {
            DispatchGesture(id, kind, number, text);
            return;
        }
        if (
            !_inputs.TryGetValue(id, out var node)
            || (
                !node.IsEnabled
                && kind
                    is not (
                        NativeEventKind.FocusChanged
                        or NativeEventKind.LayoutMeasured
                        or NativeEventKind.ScrollChanged
                    )
            )
        )
            return;
        if (
            kind == NativeEventKind.ValueChanged
            && (node is NativeNavigationPage || node is NativeHeaderNode)
        )
        {
            var options = node is NativeNavigationPage page
                ? page.Options
                : ((NativeHeaderNode)node).Options;
            if (node is NativeHeaderNode header && number == -1)
            {
                header.Back();
                return;
            }
            var actions = options.Leading.Concat(options.Trailing).ToArray();
            if (
                options.HeaderVisible
                && float.IsFinite(number)
                && number >= 0
                && number < actions.Length
                && number == MathF.Truncate(number)
            )
                actions[(int)number].Execute();
            return;
        }
        switch (node, kind)
        {
            case (NativeNavigationNode navigation, NativeEventKind.NavigationShown):
                navigation.Shown(checked((int)number));
                break;
            case (NativeNavigationNode navigation, NativeEventKind.NavigationStarted):
                navigation.Transition(true);
                break;
            case (NativeNavigationNode navigation, NativeEventKind.BackRequested):
                navigation.BackRequested?.Invoke();
                break;
            case (
                NativeModalNode modal,
                NativeEventKind.ModalDismissRequested
                    or NativeEventKind.ModalDismissed
                    or NativeEventKind.ModalPresented
                    or NativeEventKind.ModalDetentChanged
            ):
                modal.Event(kind, number);
                break;
            case (MeasuredItem item, NativeEventKind.LayoutMeasured):
                if (
                    ScrollReport.Decode(number, text, out var measureRevision, out var measured)
                    && measureRevision == item.Revision
                    && measured.ViewportExtent > 0
                )
                    item.Measured(measured.Offset, measured.ViewportExtent);
                break;
            case (ScrollView fling, NativeEventKind.ScrollFling) when float.IsFinite(number):
                fling.OnFling?.Invoke(number);
                break;
            case (ScrollView dragging, NativeEventKind.ScrollDraggingChanged):
                dragging.OnDraggingChanged?.Invoke(number != 0);
                break;
            case (ScrollView tapped, NativeEventKind.ScrollTapped) when float.IsFinite(number):
                tapped.OnTapped?.Invoke(number);
                break;
            case (ScrollView scroll, NativeEventKind.ScrollChanged):
                if (
                    ScrollReport.Decode(
                        number,
                        text,
                        out var revision,
                        out var metrics,
                        out var anchor
                    )
                )
                {
                    if (anchor is { } list)
                    {
                        // Rows may have changed since. The controller translates the position.
                        if (scroll.Controller?.Report(revision, metrics, list) == true)
                            scroll.OnScrolled?.Invoke(metrics);
                    }
                    // A callback can reset the controller before the new tree is
                    // committed. Reject queued reports from its previous position.
                    else if (
                        revision == scroll.ResolvedControl.FocusRevision
                        && (
                            scroll.Controller is null || scroll.Controller.Report(revision, metrics)
                        )
                    )
                        scroll.OnScrolled?.Invoke(metrics);
                }
                break;
            case (TextField field, NativeEventKind.TextSubmitted):
                field.OnSubmitted?.Invoke(text);
                break;
            case (TextField field, NativeEventKind.TextChanged):
                field.OnChanged(text);
                break;
            case (TextField field, NativeEventKind.FocusChanged):
                field.OnFocusChanged?.Invoke(number != 0);
                break;
            case (NativeDesktopNavigation sidebar, NativeEventKind.ValueChanged):
                if (number == -1)
                    sidebar.OnOpenChanged(!sidebar.IsOpen);
                else if (
                    float.IsFinite(number)
                    && number == MathF.Truncate(number)
                    && number >= 0
                    && number < sidebar.Items.Length
                )
                    sidebar.Items[(int)number].OnClick();
                break;
            case (BottomNavigationBar bar, NativeEventKind.ValueChanged)
                when float.IsFinite(number)
                    && number == MathF.Truncate(number)
                    && number >= 0
                    && number < bar.Items.Count:
                bar.OnTap((int)number);
                break;
            case (RadioButton radio, NativeEventKind.ValueChanged)
                when number == 1 && !radio.IsSelected:
                radio.OnSelected();
                break;
            case (Switch toggle, NativeEventKind.ValueChanged):
                toggle.OnChanged(number != 0);
                break;
            case (Slider slider, NativeEventKind.ValueChanged):
                slider.OnChanged(Math.Clamp(number, slider.Minimum, slider.Maximum));
                break;
        }
    }

    internal static ControlProperties Control(Node node)
    {
        if (node is ScrollView scroll)
        {
            var request = scroll.Controller?.Request ?? default;
            return new(
                Value: request.Offset,
                FocusRevision: request.Revision,
                FocusRequested: scroll.Controller is not null || scroll.OnScrolled is not null,
                Anchor: scroll.Virtualized ? request.Anchor : null
            );
        }
        if (node is NativeNavigationNode navigation)
            return new(
                Value: navigation.Depth,
                Maximum: Math.Max(1, navigation.Children.Count),
                FocusRevision: (uint)navigation.Mode
            );
        if (node is TextField field)
        {
            ArgumentNullException.ThrowIfNull(field.Input);
            field.Input.Validate();
            var focus = field.Focus?.Read() ?? default;
            return new(
                // TextField reserves minimum = -1 for a selection carried by
                // this focus revision. Value and maximum are UTF-16 endpoints.
                Value: focus.Selection?.Start ?? 0,
                Minimum: focus.Selection.HasValue ? -1 : 0,
                Maximum: focus.Selection?.End ?? 1,
                FocusRevision: focus.Revision,
                FocusRequested: focus.Requested,
                Placeholder: field.Placeholder
            );
        }
        if (node is RadioButton radio)
            return new(Value: radio.IsSelected ? 1 : 0);
        if (node is Switch toggle)
            return new(Value: toggle.Value ? 1 : 0);
        if (node is Slider slider)
            return new(Value: slider.Value, Minimum: slider.Minimum, Maximum: slider.Maximum);
        return new();
    }

    private static ScreenOptions? Header(Node node) =>
        node switch
        {
            NativeNavigationPage page => page.Options,
            NativeHeaderNode header => header.Options,
            _ => null,
        };

    private static bool SameModal(ModalOptions a, ModalOptions b) =>
        a.Style == b.Style
        && a.SelectedDetent == b.SelectedDetent
        && a.ShowGrabber == b.ShowGrabber
        && a.DismissOnDrag == b.DismissOnDrag
        && a.Animated == b.Animated
        && (a.CanDismiss is null) == (b.CanDismiss is null)
        && a.Detents.SequenceEqual(b.Detents);

    private static bool SameHeader(ScreenOptions a, ScreenOptions? b) =>
        b is not null
        && a.HeaderVisible == b.HeaderVisible
        && a.BackButtonVisible == b.BackButtonVisible
        && a.CanGoBack == b.CanGoBack
        && a.TitleDisplay == b.TitleDisplay
        && a.Leading.Select(x => x.Title).SequenceEqual(b.Leading.Select(x => x.Title))
        && a.Trailing.Select(x => x.Title).SequenceEqual(b.Trailing.Select(x => x.Title));

    private Snapshot Diff(Node node, Snapshot? old, List<Snapshot> obsolete, List<Snapshot> updates)
    {
        LastDiffedNodes++;
        // Accessibility changes (OS font scale) stay global: they are rare and
        // rescale every textual node anyway, so a per-node dirty set buys nothing.
        if (
            !_accessibilityDirty
            && old is not null
            && ReferenceEquals(node, old.Node)
            && (_interactionDirty.Count == 0 || !_interactionDirty.Contains(old.Id))
        )
            return old;
        var source = node;
        if (
            old is not null
            && (
                (
                    old.Node is ScrollView oldScroll
                    && node is ScrollView newScroll
                    && oldScroll.Virtualized != newScroll.Virtualized
                )
                || Kind(old.Node) != Kind(node)
                || old.Node.Key != node.Key
                || (
                    old.Node is TextField previousField
                    && node is TextField field
                    && previousField.Input.IsMultiline != field.Input.IsMultiline
                )
            )
        )
        {
            obsolete.Add(old);
            old = null;
        }
        uint id = old?.Id ?? NextId();
        if (node.InteractionRules.Length != 0)
        {
            var state = node.IsEnabled
                ? _interactionStates.GetValueOrDefault(id)
                : InteractionState.Disabled;
            if (node is RadioButton { IsSelected: true } or Switch { Value: true })
                state |= InteractionState.Selected;
            foreach (var rule in node.InteractionRules)
                if ((state & rule.State) == rule.State)
                    node = rule.Style.Apply(node);
        }
        node = ApplyAccessibility(node);
        int written = _buffer.WrittenSpan.Length;
        ApplyNodeUpdates(id, node, old?.Node, old?.Control);
        ApplyLocalizationUpdates(id, node, old?.Node);
        if (_buffer.WrittenSpan.Length != written)
            _touched.Add(source);

        var children = DiffChildren(id, source, node, old, obsolete, updates);
        var next = new Snapshot(id, node, children, node.ResolvedControl);
        updates.Add(next);
        return next;
    }

    private void ApplyNodeUpdates(uint id, Node node, Node? old, ControlProperties? oldControl)
    {
        bool isNew = old is null;
        (node, old) = TransitionNode(id, node, old);

        if (isNew)
            _buffer.Create(id, Kind(node));
        if (isNew ? !node.IsEnabled : node.IsEnabled != old!.IsEnabled)
            _buffer.SetEnabled(id, node.IsEnabled);
        if (
            node is Image fitted
            && (
                old is not Image priorImage
                    ? fitted.ImageFit != ImageFit.Contain
                    : fitted.ImageFit != priorImage.ImageFit
            )
        )
            _buffer.SetImageFit(id, fitted.ImageFit);
        if (
            node is Image tinted
            && (
                old is not Image previousTint
                    ? tinted.ImageTint is not null
                    : tinted.ImageTint != previousTint.ImageTint
            )
        )
            _buffer.SetImageTint(id, tinted.ImageTint);
        if (
            isNew
                ? node.BackgroundImageSource is not null
                : !ReferenceEquals(old!.BackgroundImageSource, node.BackgroundImageSource)
                    || old.BackgroundImageFit != node.BackgroundImageFit
        )
            _buffer.SetBackgroundImage(id, node.BackgroundImageSource, node.BackgroundImageFit);
        if (isNew ? node.Decoration != default : old!.Decoration != node.Decoration)
            _buffer.SetBoxDecoration(id, node.Decoration);
        if (
            node is Text rich
            && (
                old is not Text previousText
                    ? rich.Runs.Length != 0
                    : !rich.Runs.SequenceEqual(previousText.Runs)
            )
        )
            _buffer.SetTextRuns(id, rich.Runs);
        if (isNew ? node.ZIndex != 0 : old!.ZIndex != node.ZIndex)
            _buffer.SetZIndex(id, node.ZIndex);
        if (isNew ? node.Gradient is not null : !Equals(old!.Gradient, node.Gradient))
            _buffer.SetGradient(id, node.Gradient);
        if (
            isNew
                ? node.AdvancedLayout != AdvancedLayoutStyle.Default
                : old!.AdvancedLayout != node.AdvancedLayout
        )
            _buffer.SetAdvancedLayout(id, node.AdvancedLayout);
        if (isNew ? node.FontAsset is not null : !ReferenceEquals(old!.FontAsset, node.FontAsset))
        {
            if (node.FontAsset is { } font)
            {
                if (!_pendingFonts.TryGetValue(font.CacheKey, out var key))
                {
                    key = checked((uint)_pendingFonts.Count + 1);
                    _buffer.RegisterFont(key, font);
                    _pendingFonts.Add(font.CacheKey, key);
                }
                _buffer.SetFontReference(id, key);
            }
            else
                _buffer.SetFontSource(id, null);
        }
        if (
            isNew ? node.FontVariation is not null : !Equals(old!.FontVariation, node.FontVariation)
        )
            _buffer.SetFontVariations(id, node.FontVariation);
        if (isNew ? node.Typography != TypographyStyle.Default : old!.Typography != node.Typography)
            _buffer.SetTypography(id, node.Typography);
        if (
            isNew
                ? node.Projection != System.Numerics.Matrix4x4.Identity
                : old!.Projection != node.Projection
        )
            _buffer.SetProjection(id, node.Projection);
        if (isNew ? node.Visual != VisualStyle.Default : old!.Visual != node.Visual)
            _buffer.SetVisualStyle(id, node.Visual);
        if (isNew || old!.Style != node.Style)
            _buffer.SetStyle(id, node.Style);
        if (isNew ? node.Layout != default : old!.Layout != node.Layout)
            _buffer.SetLayout(id, node.Layout);
        if (Label(node) is { } text && (isNew || Label(old!) != text))
            _buffer.SetText(id, text);
        if (
            node is ScrollView scroll
            && (old is not ScrollView prior || scroll.NestedScrolling != prior.NestedScrolling)
        )
            _buffer.SetScroll(id, scroll.NestedScrolling);
        if (
            node is ScrollView axisScroll
            && (old is not ScrollView oldScroll || axisScroll.ScrollAxis != oldScroll.ScrollAxis)
        )
            _buffer.SetScrollAxis(id, axisScroll.ScrollAxis);

        if (isNew && node is ScrollView { Virtualized: true })
            _buffer.SetVirtualList(id);
        var observation = (node as MeasuredItem)?.Revision ?? 0;
        if (observation != ((old as MeasuredItem)?.Revision ?? 0))
            _buffer.ObserveLayout(id, observation);
        if (
            node.ResolvedControl.Anchor is { } anchor
            && (isNew || oldControl?.Anchor != node.ResolvedControl.Anchor)
        )
            _buffer.SetScrollAnchor(id, anchor);
        if (node is ScrollView && (isNew || oldControl != node.ResolvedControl))
            _buffer.SetScrollPosition(
                id,
                (
                    node.ResolvedControl.FocusRevision,
                    node.ResolvedControl.Value,
                    node.ResolvedControl.FocusRequested
                )
            );
        if (
            node is BottomNavigationBar bar
            && (
                old is not BottomNavigationBar oldBar
                || oldBar.CurrentIndex != bar.CurrentIndex
                || !oldBar.Items.SequenceEqual(bar.Items)
            )
        )
            _buffer.SetBottomNavigation(id, bar);
        if (
            node is NativeDesktopNavigation desktop
            && (
                old is not NativeDesktopNavigation previousDesktop
                || previousDesktop.Title != desktop.Title
                || previousDesktop.CurrentIndex != desktop.CurrentIndex
                || previousDesktop.IsOpen != desktop.IsOpen
                || previousDesktop.PaneWidth != desktop.PaneWidth
                || previousDesktop.ThemeMode != desktop.ThemeMode
                || !previousDesktop.Items.SequenceEqual(desktop.Items)
            )
        )
            _buffer.SetDesktopNavigation(id, desktop);
        if (Header(node) is { } header)
        {
            var oldHeader = old is not null ? Header(old) : null;
            if (
                oldHeader is null
                || oldHeader.HeaderBackgroundOpacity != header.HeaderBackgroundOpacity
            )
                _buffer.SetHeaderOpacity(id, header.HeaderBackgroundOpacity);
            if (!SameHeader(header, oldHeader))
                _buffer.SetHeader(id, header);
        }

        if (
            node is TextField or Switch or Slider or RadioButton or NativeNavigationNode
            && (isNew || oldControl != node.ResolvedControl)
        )
            _buffer.SetControl(id, node.ResolvedControl);
        if (
            node is TextField input
            && (old is not TextField previousInput || input.Input != previousInput.Input)
        )
            _buffer.SetTextInput(id, input.Input);
        if (
            node is NativeNavigationNode navigation
            && (
                old is not NativeNavigationNode previousNavigation
                || navigation.TransitionOptions != previousNavigation.TransitionOptions
            )
        )
            _buffer.SetNavigationTransition(id, navigation.TransitionOptions);
        if (
            node is NativeNavigationNode intercepting
            && intercepting.InterceptBack != ((old as NativeNavigationNode)?.InterceptBack ?? false)
        )
            _buffer.SetBackInterception(id, intercepting.InterceptBack);
        if (
            node is NativeModalNode modal
            && (
                old is not NativeModalNode previousModal
                || previousModal.Presented != modal.Presented
                || !SameModal(previousModal.Options, modal.Options)
            )
        )
            _buffer.SetModal(id, modal.Options, modal.Presented);
        if (
            node is Image image
            && (old is not Image previous || !ReferenceEquals(image.Source, previous.Source))
        )
            _buffer.SetImage(id, image.Source);
        if (
            node is PlatformView slot
            && (old is not PlatformView previousSlot || previousSlot.ViewType != slot.ViewType)
        )
            _buffer.SetPlatformView(id, slot.ViewType);
        ApplyGestureUpdates(id, node, isNew ? null : old);
        WriteNativeControl(id, node, old);
        WriteAccessibilityUpdates(id, node, isNew ? null : old);
    }

    private Snapshot[] DiffChildren(
        uint parentId,
        Node source,
        Node node,
        Snapshot? old,
        List<Snapshot> obsolete,
        List<Snapshot> updates
    )
    {
        var oldChildren = old?.Children ?? [];
        var children = (node as ContainerNode)?.Children;
        if (children is null || children.Count == 0)
        {
            obsolete.AddRange(oldChildren);
            if (node is ContainerNode && (old is null || oldChildren.Length > 0))
            {
                _buffer.SetChildren(parentId, []);
                _touched.Add(source);
            }
            return [];
        }

        // Resolve has already validated sibling keys. If the key sequence
        // is stable, both keyed and unkeyed children match by position.
        bool aligned = oldChildren.Length == children.Count;
        for (int i = 0; aligned && i < children.Count; i++)
            aligned = oldChildren[i].Node.Key == ((Node)children[i]).Key;

        Dictionary<string, Snapshot>? keyed = null;
        HashSet<uint>? used = null;
        if (!aligned && oldChildren.Length > 0)
        {
            keyed = new(StringComparer.Ordinal);
            used = new();
            foreach (var child in oldChildren)
                if (child.Node.Key is { } key)
                    keyed.Add(key, child);
        }

        var next = new Snapshot[children.Count];
        bool orderChanged = !aligned;
        for (int i = 0; i < next.Length; ++i)
        {
            var child = (Node)children[i];
            Snapshot? match = null;
            if (aligned)
                match = oldChildren[i];
            else if (child.Key is { } key)
                keyed?.TryGetValue(key, out match);
            else if (i < oldChildren.Length && oldChildren[i].Node.Key is null)
                match = oldChildren[i];
            if (match is not null)
                used?.Add(match.Id);

            next[i] = Diff(child, match, obsolete, updates);
            if (!orderChanged && oldChildren[i].Id != next[i].Id)
                orderChanged = true;
        }

        if (used is not null)
            foreach (var child in oldChildren)
                if (!used.Contains(child.Id))
                    obsolete.Add(child);

        if (orderChanged)
        {
            var nextIds = new uint[next.Length];
            for (int i = 0; i < next.Length; i++)
                nextIds[i] = next[i].Id;
            _buffer.SetChildren(parentId, nextIds);
            _touched.Add(source);
        }

        return next;
    }

    private uint NextId() => _lastId = checked(_lastId + 1);

    private static string? Label(Node node) =>
        node switch
        {
            Text t => t.Value,
            RadioButton radio => radio.Label,
            NativeNavigationPage page => page.Options.Title,
            NativeHeaderNode header => header.Options.Title,
            Button b => b.Title,
            TextField f => f.Value,
            Picker picker => picker.SelectedIndex >= 0
                ? picker.Options[picker.SelectedIndex]
                : picker.Placeholder,
            Icon icon => icon.Name.ToString().ToLowerInvariant(),
            _ => null,
        };

    private static NodeKind Kind(Node node) =>
        node switch
        {
            NativeNavigationNode => NodeKind.Navigation,
            NativeModalNode => NodeKind.ModalHost,
            NativeNavigationPage => NodeKind.NavigationPage,
            NativeHeaderNode => NodeKind.NavigationHeader,
            BottomNavigationBar => NodeKind.BottomNavigationBar,
            NativeDesktopNavigation => NodeKind.DesktopNavigation,
            ScrollView => NodeKind.ScrollView,
            TextField => NodeKind.TextField,
            Switch => NodeKind.Switch,
            RadioButton => NodeKind.RadioButton,
            Slider => NodeKind.Slider,
            Image => NodeKind.Image,
            PlatformView => NodeKind.PlatformView,
            Picker => NodeKind.Picker,
            DatePicker => NodeKind.DatePicker,
            WebView => NodeKind.WebView,
            Icon => NodeKind.Icon,
            ContainerNode => NodeKind.VStack,
            Text => NodeKind.Text,
            Button => NodeKind.Button,
            _ => throw new NotSupportedException(),
        };

    private void DeleteTree(Snapshot node)
    {
        foreach (var child in node.Children)
            DeleteTree(child);
        _buffer.Delete(node.Id);
    }

    private void Flush()
    {
        if (_buffer.IsEmpty)
            return;
        try
        {
            _transport.Flush(_buffer.WrittenSpan);
        }
        catch (NativeEngineException error) when (error.StateUnchanged)
        {
            // Rejected before commit: native state is unchanged, so the session
            // stays usable and callers keep their committed managed state.
            _buffer.Reset();
            throw;
        }
        catch (Exception error)
        {
            _faulted = true;
            _transportFailure = error;
            throw;
        }
    }

    private void VerifyThread()
    {
        if (!_dispatcher.CheckAccess())
            throw new InvalidOperationException("Operation requires the OS UI thread.");
    }

    private void VerifyUsable()
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            throw new InvalidOperationException(
                "Transport failed; recreate the native engine session.",
                _transportFailure
            );
        if (_rendering)
            throw new InvalidOperationException("Reentrant rendering/event dispatch is forbidden.");
    }

    public void Dispose()
    {
        VerifyThread();
        if (_disposed)
            return;
        if (_rendering)
            throw new InvalidOperationException("Cannot dispose during rendering.");
        _disposed = true;
        if (_localization is not null)
            _localization.Changed -= OnLocalizationChanged;
        DisposeNativeControls();
        _motionTimer?.Dispose();
        _motionTimer = null;
        _motions.Clear();
        _pendingMotions.Clear();
        _interactionStates.Clear();
        _interactionDirty.Clear();
        _parents.Clear();
        HotReload.Unregister(this);
        if (_resolved is not null)
            ElementResolver.Unmount(_resolved);
        _resolved = null;
        _clicks.Clear();
        _inputs.Clear();
        ClearAccessibility();
        if (_faulted || _current is null)
            return;
        _buffer.Reset();
        _buffer.SetRoot(0);
        DeleteTree(_current);
        Flush();
        _current = null;
    }
}
