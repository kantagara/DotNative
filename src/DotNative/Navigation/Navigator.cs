using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DotNative;

// Owns screen instances and their DI scopes. Native transition/presentation
// adapters must commit a pop only after interactive dismissal is accepted.
public sealed partial class Navigator(
    IServiceScopeFactory scopes,
    IUiDispatcher dispatcher,
    PresentationTarget? target = null
) : ReactiveSource, IAsyncDisposable
{
    private sealed class Entry
    {
        public required Component Screen;
        public required AsyncServiceScope Scope;
        public required string Title;
        public required string Key;

        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
        public required Type ScreenType;
        public object? Arguments;
        public RouteMatch? Route;

        // Completed with the pop/dismiss result when the entry leaves navigation.
        public readonly TaskCompletionSource<object?> Result = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        // Last options evaluated during rendering (guards are read outside rendering).
        public ScreenOptions? Options;

        // Modal entries only.
        public ModalOptions? Modal;
        public bool Presented;
    }

    private readonly List<Entry> _entries = [];
    private readonly List<Entry> _modals = [];
    private bool _changing;
    private bool _nativeInteraction;
    private bool _guarding;
    private int _nextKey;
    private int? _requestedDepth;
    private TaskCompletionSource<int>? _nativeCompletion;
    private (Entry Modal, TaskCompletionSource<int> Completion)? _modalCompletion;
    private string? _deferredUri;
    private bool _acceptedActivation;
    private int _restoreRequest;
    private Action? _disconnectActivations;

    private NativePlatform Platform => (target ?? PresentationTarget.Local).Platform;

    internal bool NativePresentation { get; init; } =
        (target ?? PresentationTarget.Local).Platform
        is NativePlatform.IOS
            or NativePlatform.Windows
            or NativePlatform.Android
            or NativePlatform.MacOS
            or NativePlatform.Linux;

    // UIKit, AppKit and Android present kind 17 hosts and confirm with events 37/38.
    // GTK and WinUI render the host in-window and never confirm.
    internal bool NativeModalConfirmation { get; init; } =
        (target ?? PresentationTarget.Local).Platform
        is NativePlatform.IOS
            or NativePlatform.Android
            or NativePlatform.MacOS;

    public ScreenOptions DefaultOptions { get; init; } = new();

    /// <summary>Named routes for <see cref="PushRouteAsync(string, object?)"/>, deep links
    /// and <see cref="RestoreAsync"/>.</summary>
    public RouteTable Routes { get; init; } = new();

    /// <summary>
    /// How long a native push, pop, reset, presentation or dismissal waits for the platform
    /// to confirm. After this the logical stack commits anyway, so a lost native callback
    /// cannot leave the navigator permanently "in progress". Infinite disables the fallback.
    /// </summary>
    public TimeSpan NativeConfirmationTimeout { get; init; } = TimeSpan.FromSeconds(5);

    private async Task<int> AwaitNative(
        TaskCompletionSource<int> completion,
        int expected,
        string? operation = null
    )
    {
        using var timer =
            NativeConfirmationTimeout == Timeout.InfiniteTimeSpan
                ? null
                : new Timer(
                    _ =>
                    {
                        try
                        {
                            dispatcher.Post(() =>
                            {
                                if (completion.TrySetResult(expected))
                                    Console.Error.WriteLine(
                                        $"DotNative: native {operation ?? $"navigation to depth {expected}"} was not confirmed within {NativeConfirmationTimeout.TotalMilliseconds:0} ms; committing."
                                    );
                            });
                        }
                        catch (Exception)
                        {
                            // Dispatcher already stopped: the session is shutting down.
                        }
                    },
                    null,
                    NativeConfirmationTimeout,
                    Timeout.InfiniteTimeSpan
                );
        return await completion.Task;
    }

    private ScreenOptions Options(Entry entry, BuildContext context) =>
        entry.Options = (
            entry.Screen is INavigationScreen configured
                ? configured.BuildOptions(context)
                : DefaultOptions
        ).Snapshot(entry.Title);

    private static Func<ValueTask<bool>>? Guard(Entry entry) =>
        entry.Options?.PopGuard ?? (entry.Screen is IPopGuard guard ? guard.CanPopAsync : null);

    private bool Busy => _changing || _nativeInteraction || _guarding;

    private async void HeaderBack()
    {
        if (Busy || !CanPop)
            return;
        try
        {
            await MaybePopAsync();
        }
        catch (Exception error)
        {
            dispatcher.Post(() =>
                throw new InvalidOperationException("Back navigation failed.", error)
            );
        }
    }

    internal Element BuildPresentation(BuildContext context)
    {
        TrackRead();
        if (_entries.Count == 0)
            return new VStack();
        if (!NativePresentation)
            return WithComposedModals(BuildComposed(context), context);
        var top = _entries[^1];
        var topOptions = Options(top, context);
        return new NativeNavigationNode(
            _entries
                .Select(
                    (entry, index) =>
                        (Element)
                            new NativeNavigationPage(
                                Platform != NativePlatform.IOS
                                    ? BuildNativePage(entry, context)
                                    : entry.Screen,
                                Platform != NativePlatform.IOS
                                    ? Options(entry, context) with
                                    {
                                        HeaderVisible = false,
                                    }
                                    : Options(entry, context),
                                // Modal hosts belong to the root page, which every
                                // stack change except a reset keeps mounted.
                                index == 0
                                    ? BuildModalHosts(context)
                                    : null
                            )
                            {
                                Key = entry.Key,
                            }.BackgroundColor(Theme.Of(context).Background)
                )
                .ToArray(),
            _requestedDepth ?? _entries.Count,
            Theme.Of(context).Mode,
            topOptions.Transition,
            OnNativeShown,
            busy => _nativeInteraction = busy
        )
        {
            InterceptBack = _entries.Count > 1 && Guard(top) is not null,
            BackRequested = HeaderBack,
        }.BackgroundColor(Theme.Of(context).Background);
    }

    private Element BuildComposed(BuildContext context)
    {
        var entry = _entries[^1];
        var options = Options(entry, context);
        if (
            !options.HeaderVisible
            && Platform
                is not (
                    NativePlatform.Android
                    or NativePlatform.MacOS
                    or NativePlatform.Windows
                    or NativePlatform.Linux
                )
        )
            return entry.Screen;
        Element header;
        if (
            Platform
            is NativePlatform.Android
                or NativePlatform.MacOS
                or NativePlatform.Windows
                or NativePlatform.Linux
        )
            header = new NativeHeaderNode(
                options with
                {
                    BackButtonVisible = options.BackButtonVisible && CanPop,
                    CanGoBack = CanPop,
                },
                HeaderBack
            ).Height(
                options.HeaderVisible && Platform != NativePlatform.MacOS
                    ? Platform == NativePlatform.Android
                        ? 56
                        : 48
                    : 0
            );
        else
        {
            var actions = new List<Element>();
            if (CanPop && options.BackButtonVisible)
                actions.Add(new Button("Back", HeaderBack).Padding(8));
            actions.AddRange(
                options.Leading.Select(action =>
                    (Element)new Button(action.Title, action.Execute).Padding(8)
                )
            );
            actions.Add(new Text(options.Title!).FontSize(18));
            actions.Add(new Spacer());
            actions.AddRange(
                options.Trailing.Select(action =>
                    (Element)new Button(action.Title, action.Execute).Padding(8)
                )
            );
            header = new HStack(actions.ToArray()).Padding(8).Spacing(8);
        }
        return new VStack(
            header,
            new FillNavigationContent(entry.Screen, entry.Key)
        ).BackgroundColor(Theme.Of(context).Background);
    }

    private Element[] BuildModalHosts(BuildContext context) =>
        _modals
            .Select(modal =>
                (Element)
                    new NativeModalNode(
                        new FillNavigationContent(modal.Screen, modal.Key),
                        modal.Modal!,
                        modal.Presented,
                        (kind, value) => OnModalEvent(modal, kind, value)
                    )
                    {
                        Key = "modal:" + modal.Key,
                    }.BackgroundColor(Theme.Of(context).Background)
            )
            .ToArray();

    // Renderers without native navigation draw modals as in-tree overlays.
    private Element WithComposedModals(Element main, BuildContext context)
    {
        if (_modals.Count == 0)
            return main;
        var layers = new List<Element> { main };
        foreach (var modal in _modals)
        {
            var options = modal.Modal!;
            var content = new VStack(new FillNavigationContent(modal.Screen, modal.Key))
                .BackgroundColor(Theme.Of(context).Background)
                .WidthPercent(100);
            if (options.Style == ModalPresentationStyle.FullScreen)
                content = content.HeightPercent(100);
            else
            {
                var detent = options.Detents[options.SelectedDetent];
                content = detent.Kind switch
                {
                    SheetDetentKind.Medium => content.HeightPercent(50),
                    SheetDetentKind.Large => content.HeightPercent(92),
                    _ => content.Height(detent.Height),
                };
                content = new VStack(new Spacer(), content)
                    .HeightPercent(100)
                    .BackgroundColor(new Color(0, 0, 0, 96));
            }
            layers.Add(
                new VStack(content)
                    .WidthPercent(100)
                    .HeightPercent(100)
                    .Position(PositionMode.Absolute)
                    .Left(0)
                    .Top(0)
                    .WithKey("modal:" + modal.Key)
            );
        }
        return new VStack(layers.ToArray()).WidthPercent(100).HeightPercent(100);
    }

    private Element BuildNativePage(Entry entry, BuildContext context)
    {
        var options = Options(entry, context);
        bool canPop = _entries.IndexOf(entry) > 0;
        return new VStack(
            new NativeHeaderNode(
                options with
                {
                    BackButtonVisible = options.BackButtonVisible && canPop,
                    CanGoBack = canPop,
                },
                HeaderBack
            ).Height(
                !options.HeaderVisible || Platform == NativePlatform.MacOS ? 0
                : Platform == NativePlatform.Android ? 56
                : 48
            ),
            new FillNavigationContent(entry.Screen, entry.Key)
        ).BackgroundColor(Theme.Of(context).Background);
    }

    private async void OnNativeShown(int depth)
    {
        _nativeInteraction = false;
        if (_disposed || depth < 1 || depth > _entries.Count)
            return;
        if (_nativeCompletion is { } completion)
        {
            completion.TrySetResult(depth);
            return;
        }
        if (depth == _entries.Count)
            return; // Includes a cancelled interactive pop.
        var wasChanging = _changing;
        _changing = true;
        try
        {
            while (_entries.Count > depth)
            {
                var entry = _entries[^1];
                _entries.RemoveAt(_entries.Count - 1);
                Complete(entry, null);
                await Release(entry);
            }
            PublishChange();
        }
        catch (Exception error)
        {
            dispatcher.Post(() =>
                throw new InvalidOperationException("Navigation cleanup failed.", error)
            );
        }
        finally
        {
            _changing = wasChanging;
            if (!wasChanging)
                EndChange();
        }
    }

    private bool _disposed;
    private Task? _disposal;

    public int Count
    {
        get
        {
            TrackRead();
            return _entries.Count;
        }
    }

    public bool CanPop => Count > 1;

    /// <summary>Number of presented modal screens.</summary>
    public int ModalCount
    {
        get
        {
            TrackRead();
            return _modals.Count;
        }
    }

    public Component? Current
    {
        get
        {
            TrackRead();
            return _entries.Count == 0 ? null : _entries[^1].Screen;
        }
    }

    /// <summary>The top presented modal screen, if any.</summary>
    public Component? CurrentModal
    {
        get
        {
            TrackRead();
            return _modals.Count == 0 ? null : _modals[^1].Screen;
        }
    }

    // ---- Stack -------------------------------------------------------------

    /// <summary>Pushes a screen; completes once the platform shows it.</summary>
    public async Task PushAsync<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T
    >(string? title = null)
        where T : Component => await PushEntryAsync(typeof(T), title ?? typeof(T).Name, null, null);

    /// <summary>Pushes a screen with typed arguments and completes with the value passed
    /// to <see cref="PopAsync{TResult}(TResult)"/>, or default when it is removed otherwise
    /// (back gesture, unguarded back button, reset, disposal). The arguments are passed to a
    /// matching constructor parameter and are available through <see cref="RouteContext"/>.</summary>
    public async Task<TResult?> PushAsync<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TScreen,
        TResult
    >(object? arguments = null, string? title = null)
        where TScreen : Component
    {
        var entry = await PushEntryAsync(
            typeof(TScreen),
            title ?? typeof(TScreen).Name,
            arguments,
            null
        );
        return Cast<TResult>(await entry.Result.Task);
    }

    /// <summary>Pushes the route matching <paramref name="location"/>; completes once shown.</summary>
    public async Task PushRouteAsync(string location, object? arguments = null)
    {
        var (match, args) = Resolve(location, arguments);
        await PushEntryAsync(match.Route.ScreenType, Title(match), args, match);
    }

    /// <summary>Pushes a route and completes with the pop result (see
    /// <see cref="PushAsync{TScreen, TResult}"/>).</summary>
    public async Task<TResult?> PushRouteAsync<TResult>(string location, object? arguments = null)
    {
        var (match, args) = Resolve(location, arguments);
        var entry = await PushEntryAsync(match.Route.ScreenType, Title(match), args, match);
        return Cast<TResult>(await entry.Result.Task);
    }

    private (RouteMatch Match, object? Arguments) Resolve(string location, object? arguments)
    {
        ArgumentNullException.ThrowIfNull(location);
        if (!Routes.TryMatch(location, out var match))
            throw new ArgumentException($"No route matches '{location}'.", nameof(location));
        return (match, arguments ?? match.Route.Arguments?.Invoke(match));
    }

    private static string Title(RouteMatch match) =>
        match.Route.Title ?? match.Route.ScreenType.Name;

    private static TResult? Cast<TResult>(object? value) =>
        value switch
        {
            null => default,
            TResult typed => typed,
            _ => throw new InvalidCastException(
                $"Navigation result {value.GetType().Name} is not {typeof(TResult).Name}."
            ),
        };

    private async Task<Entry> PushEntryAsync(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type,
        string title,
        object? arguments,
        RouteMatch? route
    )
    {
        BeginChange();
        try
        {
            var entry = await CreateEntryAsync(type, title, arguments, route);
            _entries.Add(entry);
            if (NativePresentation && _entries.Count > 1)
                _nativeCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            PublishChange();
            if (_nativeCompletion is { } completion)
                await AwaitNative(completion, _entries.Count);
            return entry;
        }
        finally
        {
            _nativeCompletion = null;
            _requestedDepth = null;
            EndChange();
        }
    }

    // The stack owns the screen; DI owns its scoped dependencies. Creating it
    // directly avoids resolving a registered singleton as two entries.
    private async Task<Entry> CreateEntryAsync(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type,
        string title,
        object? arguments,
        RouteMatch? route
    )
    {
        var scope = scopes.CreateAsyncScope();
        Component? screen = null;
        try
        {
            if (scope.ServiceProvider.GetService<RouteContextHolder>() is { } holder)
                holder.Context = new RouteContext(route, arguments);
            screen = CreateScreen(scope.ServiceProvider, type, arguments);
            return new Entry
            {
                Screen = screen,
                Scope = scope,
                Title = title,
                Key = (++_nextKey).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ScreenType = type,
                Arguments = arguments,
                Route = route,
            };
        }
        catch (Exception creationError)
        {
            try
            {
                await Release(screen, scope);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(creationError, cleanupError);
            }
            throw;
        }
    }

    private static Component CreateScreen(
        IServiceProvider provider,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type,
        object? arguments
    )
    {
        bool accepts =
            arguments is not null
            && type.GetConstructors()
                .Any(constructor =>
                    constructor
                        .GetParameters()
                        .Any(parameter => parameter.ParameterType.IsInstanceOfType(arguments))
                );
        return (Component)(
            accepts
                ? ActivatorUtilities.CreateInstance(provider, type, arguments!)
                : ActivatorUtilities.CreateInstance(provider, type)
        );
    }

    /// <summary>Pops the top screen without consulting guards.</summary>
    public Task<bool> PopAsync() => PopCoreAsync(null);

    /// <summary>Pops the top screen and completes its pending typed push with <paramref name="result"/>.</summary>
    public Task<bool> PopAsync<TResult>(TResult result) => PopCoreAsync(result);

    private async Task<bool> PopCoreAsync(object? result)
    {
        BeginChange();
        try
        {
            if (_entries.Count <= 1)
                return false;
            if (NativePresentation)
            {
                _requestedDepth = _entries.Count - 1;
                _nativeCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                PublishChange();
                if (await AwaitNative(_nativeCompletion, _requestedDepth.Value) != _requestedDepth)
                    return false;
            }
            var entry = _entries[^1];
            _entries.RemoveAt(_entries.Count - 1);
            // A popped screen never becomes current again, even if cleanup fails.
            try
            {
                PublishChange();
            }
            finally
            {
                Complete(entry, result);
                await Release(entry);
            }
            return true;
        }
        finally
        {
            _nativeCompletion = null;
            _requestedDepth = null;
            EndChange();
        }
    }

    /// <summary>User-initiated back: consults <see cref="ScreenOptions.PopGuard"/> or
    /// <see cref="IPopGuard"/> of the top screen, then pops. Returns false when the guard
    /// refuses, nothing can be popped, or another navigation is in progress.</summary>
    public async Task<bool> MaybePopAsync()
    {
        VerifyCanWrite();
        if (_disposed || Busy || _entries.Count <= 1)
            return false;
        var top = _entries[^1];
        if (Guard(top) is { } guard)
        {
            _guarding = true;
            bool allowed;
            try
            {
                allowed = await guard();
            }
            finally
            {
                _guarding = false;
            }
            if (!allowed || _disposed || Busy || !ReferenceEquals(_entries[^1], top))
            {
                RunDeferred();
                return false;
            }
        }
        return await PopAsync();
    }

    // ---- Modals ------------------------------------------------------------

    /// <summary>Presents a screen modally and completes with the value passed to
    /// <see cref="DismissAsync{TResult}(TResult)"/>, or default after an interactive
    /// dismissal. With native navigation a root screen must already be pushed.</summary>
    public async Task<TResult?> PresentAsync<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TScreen,
        TResult
    >(ModalOptions? options = null, object? arguments = null, string? title = null)
        where TScreen : Component
    {
        var entry = await PresentEntryAsync(
            typeof(TScreen),
            title ?? typeof(TScreen).Name,
            arguments,
            null,
            options
        );
        return Cast<TResult>(await entry.Result.Task);
    }

    /// <summary>Presents the route matching <paramref name="location"/> modally.</summary>
    public async Task<TResult?> PresentRouteAsync<TResult>(
        string location,
        ModalOptions? options = null,
        object? arguments = null
    )
    {
        var (match, args) = Resolve(location, arguments);
        var entry = await PresentEntryAsync(
            match.Route.ScreenType,
            Title(match),
            args,
            match,
            options
        );
        return Cast<TResult>(await entry.Result.Task);
    }

    private async Task<Entry> PresentEntryAsync(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type,
        string title,
        object? arguments,
        RouteMatch? route,
        ModalOptions? options
    )
    {
        options = (options ?? new()).Validate();
        BeginChange();
        try
        {
            if (NativePresentation && _entries.Count == 0)
                throw new InvalidOperationException(
                    "Push a root screen before presenting a modal."
                );
            var entry = await CreateEntryAsync(type, title, arguments, route);
            entry.Modal = options;
            entry.Presented = true;
            _modals.Add(entry);
            if (NativePresentation && NativeModalConfirmation)
                _modalCompletion = (entry, new(TaskCreationOptions.RunContinuationsAsynchronously));
            PublishChange();
            if (_modalCompletion is { } pending)
                await AwaitNative(pending.Completion, 1, "modal presentation");
            return entry;
        }
        finally
        {
            _modalCompletion = null;
            EndChange();
        }
    }

    /// <summary>Dismisses the top modal without consulting <see cref="ModalOptions.CanDismiss"/>.</summary>
    public Task<bool> DismissAsync() => DismissCoreAsync(null);

    /// <summary>Dismisses the top modal and completes its presentation with <paramref name="result"/>.</summary>
    public Task<bool> DismissAsync<TResult>(TResult result) => DismissCoreAsync(result);

    private async Task<bool> DismissCoreAsync(object? result)
    {
        BeginChange();
        try
        {
            if (_modals.Count == 0)
                return false;
            var entry = _modals[^1];
            if (NativePresentation && NativeModalConfirmation)
            {
                // Keep the host mounted while the platform animates it out.
                entry.Presented = false;
                _modalCompletion = (entry, new(TaskCreationOptions.RunContinuationsAsynchronously));
                PublishChange();
                await AwaitNative(_modalCompletion.Value.Completion, 0, "modal dismissal");
            }
            _modals.Remove(entry);
            try
            {
                PublishChange();
            }
            finally
            {
                Complete(entry, result);
                await Release(entry);
            }
            return true;
        }
        finally
        {
            _modalCompletion = null;
            EndChange();
        }
    }

    /// <summary>User-initiated dismissal of the top modal, consulting its
    /// <see cref="ModalOptions.CanDismiss"/>.</summary>
    public async Task<bool> MaybeDismissAsync()
    {
        VerifyCanWrite();
        if (_disposed || Busy || _modals.Count == 0)
            return false;
        var top = _modals[^1];
        if (top.Modal!.CanDismiss is { } guard)
        {
            _guarding = true;
            bool allowed;
            try
            {
                allowed = await guard();
            }
            finally
            {
                _guarding = false;
            }
            if (
                !allowed
                || _disposed
                || Busy
                || _modals.Count == 0
                || !ReferenceEquals(_modals[^1], top)
            )
            {
                RunDeferred();
                return false;
            }
        }
        return await DismissAsync();
    }

    private async void OnModalEvent(Entry modal, NativeEventKind kind, float value)
    {
        if (_disposed)
            return;
        try
        {
            switch (kind)
            {
                case NativeEventKind.ModalPresented:
                    if (_modalCompletion is { } shown && ReferenceEquals(shown.Modal, modal))
                        shown.Completion.TrySetResult(1);
                    break;
                case NativeEventKind.ModalDismissed:
                    if (_modalCompletion is { } hidden && ReferenceEquals(hidden.Modal, modal))
                    {
                        hidden.Completion.TrySetResult(0);
                        break;
                    }
                    if (!_modals.Contains(modal))
                        break;
                    // The platform completed an interactive dismissal.
                    var wasChanging = _changing;
                    _changing = true;
                    try
                    {
                        _modals.Remove(modal);
                        PublishChange();
                        Complete(modal, null);
                        await Release(modal);
                    }
                    finally
                    {
                        _changing = wasChanging;
                        if (!wasChanging)
                            EndChange();
                    }
                    break;
                case NativeEventKind.ModalDismissRequested:
                    if (_modals.Count != 0 && ReferenceEquals(_modals[^1], modal))
                        await MaybeDismissAsync();
                    break;
                case NativeEventKind.ModalDetentChanged:
                    var options = modal.Modal!;
                    if (
                        float.IsFinite(value)
                        && value == MathF.Truncate(value)
                        && value >= 0
                        && value < options.Detents.Count
                    )
                    {
                        // Keep the user's detent on later option updates.
                        modal.Modal = options with
                        {
                            SelectedDetent = (int)value,
                        };
                        options.DetentChanged?.Invoke((int)value);
                    }
                    break;
            }
        }
        catch (Exception error)
        {
            dispatcher.Post(() =>
                throw new InvalidOperationException("Modal navigation failed.", error)
            );
        }
    }

    // ---- Deep links and restoration ---------------------------------------

    /// <summary>Replaces the stack with the routes a deep link resolves to (see
    /// <see cref="RouteTable.TryResolveStack"/>) and dismisses modals. Returns false when
    /// the URI does not match; the current stack is then unchanged.</summary>
    public async Task<bool> OpenUriAsync(string uri)
    {
        if (!Routes.TryResolveStack(uri, out var stack))
            return false;
        await ResetAsync(stack);
        return true;
    }

    /// <summary>Locations of the restorable stack: the route-based entries from the root
    /// up to (excluding) the first entry pushed by type. Arguments that did not come from
    /// a route binder are not persisted; they are rebuilt from the location on restore.</summary>
    public IReadOnlyList<string> SaveState()
    {
        TrackRead();
        return _entries
            .TakeWhile(entry => entry.Route is not null)
            .Select(entry => entry.Route!.Location)
            .ToArray();
    }

    /// <summary>Save the current route prefix. An empty prefix clears the account checkpoint.
    /// Await each write before saving again or signing out.</summary>
    public Task SaveCheckpointAsync(
        INavigationStateStore store,
        string accountId,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        cancellationToken.ThrowIfCancellationRequested();
        VerifyNavigationAccess();
        if (Busy)
            throw new InvalidOperationException("Wait for navigation to finish before saving.");
        var locations = SaveState();
        return store.WriteAsync(
            accountId,
            locations.Count == 0
                ? null
                : new NavigationSnapshot(
                    NavigationSnapshot.CurrentVersion,
                    accountId,
                    [.. locations]
                ),
            cancellationToken
        );
    }

    /// <summary>Try to initialize an empty navigator from an account checkpoint on the UI thread.
    /// A matching OS activation, newer launch attempt or existing navigation takes precedence.
    /// Storage exceptions propagate. Cancel pending reads on logout.</summary>
    public async Task<NavigationRestoreResult> RestoreOnLaunchAsync(
        INavigationStateStore store,
        string accountId,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        cancellationToken.ThrowIfCancellationRequested();
        VerifyNavigationAccess();
        if (!CanRestoreOnLaunch)
            return NavigationRestoreResult.Superseded;
        var request = ++_restoreRequest;
        var snapshot = await store.ReadAsync(accountId, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed || request != _restoreRequest || !CanRestoreOnLaunch)
            return NavigationRestoreResult.Superseded;
        if (snapshot is null)
            return NavigationRestoreResult.Missing;
        if (
            snapshot.Version != NavigationSnapshot.CurrentVersion
            || !string.Equals(accountId, snapshot.AccountId, StringComparison.Ordinal)
            || snapshot.Locations is not { Length: > 0 }
        )
            return NavigationRestoreResult.Invalid;
        return await RestoreAsync(snapshot.Locations)
            ? NavigationRestoreResult.Restored
            : NavigationRestoreResult.Invalid;
    }

    private bool CanRestoreOnLaunch =>
        !_acceptedActivation && !Busy && _entries.Count == 0 && _modals.Count == 0;

    /// <summary>Restores a stack saved by <see cref="SaveState"/>. Returns false (and leaves
    /// the stack unchanged) when any location no longer matches a route.</summary>
    public async Task<bool> RestoreAsync(IEnumerable<string> locations)
    {
        ArgumentNullException.ThrowIfNull(locations);
        var matches = new List<RouteMatch>();
        foreach (var location in locations)
        {
            if (location is null || !Routes.TryMatch(location, out var match))
                return false;
            matches.Add(match);
        }
        if (matches.Count == 0)
            return false;
        await ResetAsync(matches);
        return true;
    }

    private async Task ResetAsync(IReadOnlyList<RouteMatch> stack)
    {
        BeginChange();
        var created = new List<Entry>();
        try
        {
            try
            {
                foreach (var match in stack)
                    created.Add(
                        await CreateEntryAsync(
                            match.Route.ScreenType,
                            Title(match),
                            match.Route.Arguments?.Invoke(match),
                            match
                        )
                    );
            }
            catch (Exception creationError)
            {
                // One failing disposal must not strand earlier screens or hide the cause.
                var failures = new List<Exception> { creationError };
                foreach (var entry in Enumerable.Reverse(created))
                {
                    try
                    {
                        await Release(entry);
                    }
                    catch (Exception cleanupError)
                    {
                        failures.Add(cleanupError);
                    }
                }
                if (failures.Count > 1)
                    throw new AggregateException(failures);
                throw;
            }
            var old = _entries.ToArray();
            var modals = _modals.ToArray();
            _entries.Clear();
            _entries.AddRange(created);
            _modals.Clear();
            var errors = new List<Exception>();
            try
            {
                if (NativePresentation)
                {
                    _nativeCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    PublishChange();
                    await AwaitNative(_nativeCompletion, _entries.Count);
                }
                else
                    PublishChange();
            }
            finally
            {
                foreach (var entry in modals.Reverse().Concat(old.Reverse()))
                {
                    Complete(entry, null);
                    try
                    {
                        await Release(entry);
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }
            }
            if (errors.Count != 0)
                throw new AggregateException(errors);
        }
        finally
        {
            _nativeCompletion = null;
            _requestedDepth = null;
            EndChange();
        }
    }

    /// <summary>Opens matching URI activations (cold start pending and warm) as deep
    /// links. Activations that do not resolve stay available to other consumers.</summary>
    public IDisposable ConnectActivations(IApplicationActivations activations)
    {
        ArgumentNullException.ThrowIfNull(activations);
        if (activations is not ApplicationActivations source)
            throw new ArgumentException(
                "Use the application's activation service.",
                nameof(activations)
            );
        bool Intercept(ApplicationActivation activation)
        {
            if (
                _disposed
                || activation.Kind != ApplicationActivationKind.Uri
                || !Routes.TryResolveStack(activation.Payload, out _)
            )
                return false;
            // A cold link owns startup even before the dispatcher runs OpenDeferred.
            _acceptedActivation = true;
            var uri = activation.Payload;
            dispatcher.Post(() => OpenDeferred(uri));
            return true;
        }
        source.AddInterceptor(Intercept);
        Action disconnect = () => source.RemoveInterceptor(Intercept);
        _disconnectActivations += disconnect;
        return new Disconnect(() =>
        {
            disconnect();
            _disconnectActivations -= disconnect;
        });
    }

    private sealed class Disconnect(Action action) : IDisposable
    {
        private Action? _action = action;

        public void Dispose() => Interlocked.Exchange(ref _action, null)?.Invoke();
    }

    private async void OpenDeferred(string uri)
    {
        if (_disposed)
            return;
        if (Busy)
        {
            // Latest link wins; it runs when the current operation ends.
            _deferredUri = uri;
            return;
        }
        try
        {
            await OpenUriAsync(uri);
        }
        catch (Exception error)
        {
            dispatcher.Post(() => throw new InvalidOperationException("Deep link failed.", error));
        }
    }

    private void RunDeferred()
    {
        if (_deferredUri is not { } uri || _disposed || Busy)
            return;
        _deferredUri = null;
        dispatcher.Post(() => OpenDeferred(uri));
    }

    // ---- Hot reload --------------------------------------------------------

    /// <summary>Recreates screens after a metadata update: entries whose screen type was
    /// updated, and route entries whose location now resolves to another screen type.
    /// Arguments, route context, DI scopes and stack keys survive.</summary>
    internal void ReloadScreens(Type[]? updatedTypes)
    {
        if (_disposed || Busy)
            return;
        bool changed = false;
        foreach (var entry in _entries.Concat(_modals))
        {
            var type = entry.ScreenType;
            if (
                entry.Route is { } route
                && Routes.TryMatch(route.Location, out var rematched)
                && rematched.Route.ScreenType != type
            )
            {
                entry.Route = rematched;
                type = rematched.Route.ScreenType;
            }
            // Metadata updates patch methods on live objects. Keep the original
            // screen (including State<T>, subscriptions and focus) unless the
            // route now explicitly points to a different component type.
            else
                continue;
            if (entry.Scope.ServiceProvider.GetService<RouteContextHolder>() is { } holder)
                holder.Context = new RouteContext(entry.Route, entry.Arguments);
            Component screen;
            try
            {
                screen = CreateScreen(entry.Scope.ServiceProvider, type, entry.Arguments);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(
                    $"DotNative: keeping {type.Name} after reload: {error.Message}"
                );
                continue;
            }
            var previous = entry.Screen;
            entry.Screen = screen;
            entry.ScreenType = type;
            changed = true;
            _ = DisposeScreenAsync(previous);
        }
        if (changed)
            PublishChange();
    }

    private static async Task DisposeScreenAsync(Component screen)
    {
        try
        {
            if (screen is IAsyncDisposable asynchronous)
                await asynchronous.DisposeAsync();
            else
                (screen as IDisposable)?.Dispose();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"DotNative: reloaded screen disposal failed: {error.Message}");
        }
    }

    // ---- Lifetime ----------------------------------------------------------

    private void VerifyNavigationAccess()
    {
        VerifyCanWrite();
        if (!dispatcher.CheckAccess())
            throw new InvalidOperationException("Navigation requires the UI thread.");
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void BeginChange()
    {
        VerifyNavigationAccess();
        if (Busy)
            throw new InvalidOperationException("A navigation operation is already in progress.");
        _changing = true;
    }

    private void EndChange()
    {
        _changing = false;
        _checkpoints?.Capture();
        RunDeferred();
    }

    private static void Complete(Entry entry, object? result) => entry.Result.TrySetResult(result);

    private static Task Release(Entry entry) => Release(entry.Screen, entry.Scope);

    private static async Task Release(Component? screen, AsyncServiceScope scope)
    {
        var errors = new List<Exception>();
        try
        {
            if (screen is IAsyncDisposable asynchronous)
                await asynchronous.DisposeAsync();
            else
                (screen as IDisposable)?.Dispose();
        }
        catch (Exception error)
        {
            errors.Add(error);
        }
        try
        {
            await scope.DisposeAsync();
        }
        catch (Exception error)
        {
            errors.Add(error);
        }
        if (errors.Count != 0)
            throw new AggregateException(errors);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposal is not null)
            return new(_disposal);
        VerifyCanWrite();
        _disposed = true;
        _disconnectActivations?.Invoke();
        _disconnectActivations = null;
        HotReload.Unregister(this);
        _nativeCompletion?.TrySetCanceled();
        _modalCompletion?.Completion.TrySetCanceled();
        _disposal = DisposeCoreAsync();
        return new(_disposal);
    }

    private async Task DisposeCoreAsync()
    {
        var pendingWrites = _checkpoints?.DisposeAsync() ?? default;
        var entries = _modals.ToArray().Reverse().Concat(_entries.ToArray().Reverse()).ToArray();
        _entries.Clear();
        _modals.Clear();
        var errors = new List<Exception>();
        try
        {
            PublishChange();
        }
        catch (Exception error)
        {
            errors.Add(error);
        }
        foreach (var entry in entries)
        {
            Complete(entry, null);
            try
            {
                await Release(entry);
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
        }
        await pendingWrites;
        _changing = false;
        if (errors.Count != 0)
            throw new AggregateException(errors);
    }

    internal void RegisterHotReload() => HotReload.Register(this, dispatcher);
}

// iOS retains each screen in a UIKit navigation controller. Other platforms
// currently render the current screen until their native adapters are connected.
public sealed class NavigationHost(Navigator navigator) : Component
{
    public override Element Build(BuildContext context) => navigator.BuildPresentation(context);
}

/// <summary>Navigation registration options.</summary>
public sealed class NavigationOptions
{
    public ScreenOptions Defaults { get; set; } = new();
    public RouteTable Routes { get; } = new();

    /// <summary>Opens URI activations that resolve against <see cref="Routes"/> (iOS/macOS
    /// openURL, Android VIEW intents). Other activations reach IApplicationActivations as before.</summary>
    public bool HandleDeepLinks { get; set; }

    public TimeSpan NativeConfirmationTimeout { get; set; } = TimeSpan.FromSeconds(5);
}

public static class NavigationServices
{
    public static IServiceCollection AddDotNativeNavigation(
        this IServiceCollection services,
        ScreenOptions? defaults = null
    ) =>
        services.AddDotNativeNavigation(options =>
        {
            if (defaults is not null)
                options.Defaults = defaults;
        });

    public static IServiceCollection AddDotNativeNavigation(
        this IServiceCollection services,
        Action<NavigationOptions> configure
    )
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new NavigationOptions();
        configure(options);
        services.TryAddScoped<RouteContextHolder>();
        services.TryAddScoped(provider =>
            provider.GetRequiredService<RouteContextHolder>().Context
        );
        services.TryAddSingleton(options.Routes);
        services.TryAddSingleton<Navigator>(provider =>
        {
            var navigator = new Navigator(
                provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetRequiredService<IUiDispatcher>(),
                provider.GetService<PresentationTarget>()
            )
            {
                DefaultOptions = options.Defaults,
                Routes = options.Routes,
                NativeConfirmationTimeout = options.NativeConfirmationTimeout,
            };
            navigator.RegisterHotReload();
            if (
                options.HandleDeepLinks
                && provider.GetService<IApplicationActivations>() is { } activations
            )
                navigator.ConnectActivations(activations);
            return navigator;
        });
        return services;
    }
}
