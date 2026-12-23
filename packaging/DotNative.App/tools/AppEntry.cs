using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotNative;

namespace DotNative.Generated;

internal static partial class AppEntry
{
    private static void ReportError(Exception error, [CallerMemberName] string boundary = "")
    {
        // Capture the managed stack before returning an error to the native runner.
        var message = $"DotNative {boundary} [{typeof(AppEntry).Assembly.GetName().Name}] {error}";
#if DOTNATIVE_ANDROID
        AndroidLog(6, "DotNative", message);
#elif DOTNATIVE_DESKTOP
        Console.Error.WriteLine(message);
        DesktopLog(message);
#else
        Console.Error.WriteLine(message);
        if (OperatingSystem.IsMacOS())
            DesktopLog(message);
#endif
    }

#if !DOTNATIVE_ANDROID
    private static readonly object _logGate = new();

    /// <summary>
    /// A windowed application has no console on Windows, so errors also go to
    /// <c>%LOCALAPPDATA%\DotNative\Logs</c> (Windows) or
    /// <c>$XDG_STATE_HOME/dotnative/logs</c> (Linux), next to the native runner's log.
    /// </summary>
    private static void DesktopLog(string message)
    {
        try
        {
            string? directory;
            if (OperatingSystem.IsMacOS())
                directory = Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } macHome
                    ? Path.Combine(macHome, "Library/Logs/DotNative")
                    : null;
            else if (OperatingSystem.IsWindows())
                directory = Environment.GetEnvironmentVariable("LOCALAPPDATA")
                    is { Length: > 0 } local
                    ? Path.Combine(local, "DotNative", "Logs")
                    : null;
            else
            {
                var state = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
                if (string.IsNullOrEmpty(state))
                    state = Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } home
                        ? Path.Combine(home, ".local/state")
                        : null;
                directory = state is null ? null : Path.Combine(state, "dotnative", "logs");
            }
            if (directory is null)
                return;
            Directory.CreateDirectory(directory);
            var file = Path.Combine(
                directory,
                (typeof(AppEntry).Assembly.GetName().Name ?? "application") + ".log"
            );
            lock (_logGate)
            {
                // Bound the file: start over once it exceeds 1 MiB.
                if (File.Exists(file) && new FileInfo(file).Length > 1024 * 1024)
                    File.Delete(file);
                File.AppendAllText(
                    file,
                    $"[{DateTimeOffset.UtcNow:O} pid {Environment.ProcessId}] {message}{Environment.NewLine}"
                );
            }
        }
        catch (Exception logging) when (logging is IOException or UnauthorizedAccessException)
        {
            // Diagnostics must never take the application down.
        }
    }

    internal static void ReportStartupFailure(Exception error) => ReportError(error);
#endif

#if DOTNATIVE_ANDROID
    [LibraryImport(
        "liblog.so",
        EntryPoint = "__android_log_write",
        StringMarshalling = StringMarshalling.Utf8
    )]
    private static partial int AndroidLog(int priority, string tag, string message);
#endif

    private static partial Task InvokeMain();

    private static DotNative.Hosting.ApplicationSession? _session;
    private static NativeTransport? _transport;
    private static MainDispatcher? _dispatcher;
    private static DotNative.Hosting.DispatcherSynchronizationContext? _context;
    private static Task? _shutdown;
    private static bool _resizeQueued;
    private static float _resizeWidth,
        _resizeHeight;
    private static bool _insetsQueued;
    private static float _insetTop,
        _insetBottom,
        _insetKeyboard;
    private static AccessibilityPreferences _accessibility = AccessibilityPreferences.Default;
    private static ThemeMode _systemTheme = ThemeMode.Light;

    [UnmanagedCallersOnly(
        EntryPoint = "dotnative_app_accessibility",
        CallConvs = [typeof(CallConvCdecl)]
    )]
    public static int Accessibility(int reduceMotion, float fontScale, int highContrast)
    {
        try
        {
            if (
                reduceMotion is not (0 or 1)
                || highContrast is not (0 or 1)
                || !float.IsFinite(fontScale)
                || fontScale < .5f
                || fontScale > 5
            )
                return -1;
            _accessibility = new(reduceMotion != 0, fontScale, highContrast != 0);
            _session?.SetSystemAccessibility(_accessibility);
            return 0;
        }
        catch (Exception error)
        {
            ReportError(error);
            return -1;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "dotnative_app_start", CallConvs = [typeof(CallConvCdecl)])]
    public static int Start(float width, float height)
    {
        try
        {
            if (_session is not null)
                return -1;
            _dispatcher = new MainDispatcher();
            _context = new(_dispatcher);
            _transport = new NativeTransport();
            _session = DotNative.Hosting.ApplicationSession.Begin(
                InvokeMain,
                _dispatcher,
#if DOTNATIVE_SKIA
                CreateSkiaTransport(_transport),
#else
                _transport,
#endif
                width,
                height,
                _systemTheme,
                _accessibility
            );
            _session.SetSystemTheme(_systemTheme);
            return 0; // Accepted: Main may still be awaiting initialization.
        }
        catch (Exception error)
        {
            ReportError(error);
            return -1;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "dotnative_app_resize", CallConvs = [typeof(CallConvCdecl)])]
    public static int Resize(float width, float height)
    {
        try
        {
            if (_session is null)
                return -1;
            // AppKit can report layout synchronously while a native tree is being
            // committed. Apply the viewport on the next dispatcher turn.
            if (!float.IsFinite(width) || !float.IsFinite(height) || width < 0 || height < 0)
                return -1;
            _resizeWidth = width;
            _resizeHeight = height;
            if (_resizeQueued)
                return 0;
            var session = _session;
            _resizeQueued = true;
            _dispatcher!.Post(() =>
            {
                _resizeQueued = false;
                if (ReferenceEquals(_session, session))
                    session.Resize(_resizeWidth, _resizeHeight);
            });
            return 0;
        }
        catch (Exception error)
        {
            ReportError(error);
            return -1;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "dotnative_app_insets", CallConvs = [typeof(CallConvCdecl)])]
    public static int Insets(float top, float bottom, float keyboard)
    {
        try
        {
            if (_session is null)
                return -1;
            if (
                !float.IsFinite(top)
                || !float.IsFinite(bottom)
                || !float.IsFinite(keyboard)
                || top < 0
                || bottom < 0
                || keyboard < 0
            )
                return -1;
            _insetTop = top;
            _insetBottom = bottom;
            _insetKeyboard = keyboard;
            if (_insetsQueued)
                return 0;
            var session = _session;
            _insetsQueued = true;
            _dispatcher!.Post(() =>
            {
                _insetsQueued = false;
                if (ReferenceEquals(_session, session))
                    session.SetWindowInsets(_insetTop, _insetBottom, _insetKeyboard);
            });
            return 0;
        }
        catch (Exception error)
        {
            ReportError(error);
            return -1;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "dotnative_app_tick", CallConvs = [typeof(CallConvCdecl)])]
    public static int Tick() => TickCore(frame: true);

    // Callback table version 3 only (no C export): a UI-thread turn between
    // display frames. Desktop loops call it for input and timer wake-ups, so
    // animations advance once per display frame rather than once per message.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int Pump() => TickCore(frame: false);

    private static int TickCore(bool frame)
    {
        try
        {
            _context?.Run(() => _dispatcher?.Drain());
            if (_session is null)
                return 0;
            _context?.Run(() => _transport?.DispatchPluginReplies(_session.Channels));
            if (_shutdown is not null)
            {
                int stopped = StopCore();
                return stopped == 1 ? 0 : stopped;
            }
            if (_session.Startup.IsFaulted || _session.Startup.IsCanceled)
            {
                int result = StopCore();
                return result == 1 ? 0 : result;
            }
            if (_session.MountedHost is { } host)
                _context?.Run(() =>
                {
#if DOTNATIVE_SKIA
                    TickSkia(host);
#else
                    _transport?.DispatchPendingEvents(host);
#endif
                    if (frame)
                        host.AdvanceAnimationFrame();
                    host.RenderPending();
                });
            return 0;
        }
        catch (Exception error)
        {
            ReportError(error);
            return -1;
        }
    }

    [UnmanagedCallersOnly(
        EntryPoint = "dotnative_app_activity",
        CallConvs = [typeof(CallConvCdecl)]
    )]
    public static int Activity(int activity)
    {
        try
        {
            if (_session is null)
                return 0;
            _session.HandleLifecycleSignal(activity);
            return 0;
        }
        catch (Exception error)
        {
            ReportError(error);
            return -1;
        }
    }

    [UnmanagedCallersOnly(
        EntryPoint = "dotnative_app_system_theme",
        CallConvs = [typeof(CallConvCdecl)]
    )]
    public static int SystemTheme(int theme)
    {
        try
        {
            if (theme is not (1 or 2))
                return -1;
            _systemTheme = (ThemeMode)theme;
            _session?.SetSystemTheme(_systemTheme);
            return 0;
        }
        catch (Exception error)
        {
            ReportError(error);
            return -1;
        }
    }

    // 0 = stopped, 1 = pending (poll again on the UI thread), -1 = failed.
    // Never block UIKit/Android while awaited cleanup needs their dispatcher.
    [UnmanagedCallersOnly(EntryPoint = "dotnative_app_stop", CallConvs = [typeof(CallConvCdecl)])]
    public static int Stop() => StopCore();

    private static int StopCore()
    {
        try
        {
            if (_session is null)
                return 0;
            _shutdown ??= _session.DisposeAsync().AsTask();
            _context?.Run(() => _dispatcher?.Drain());
            if (!_shutdown.IsCompleted)
                return 1;
            _shutdown.GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception error)
        {
            ReportError(error);
            return -1;
        }
        finally
        {
            if (_shutdown?.IsCompleted == true)
            {
#if DOTNATIVE_SKIA
                StopSkia();
#endif
                _transport?.ResetPlugins();
                _session = null;
                _transport = null;
                _dispatcher = null;
                _context = null;
                _shutdown = null;
            }
        }
    }

    private sealed class MainDispatcher : IUiDispatcher
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private readonly ConcurrentQueue<Action> _pending = new();

        public bool CheckAccess() => Environment.CurrentManagedThreadId == _thread;

        public void Post(Action action) => _pending.Enqueue(action);

        public void Drain()
        {
            if (!CheckAccess())
                throw new InvalidOperationException(
                    "UI dispatcher requires the thread that started the application."
                );
            // Work posted while draining waits for the next display tick. A render does not: see RenderPending.
            int count = _pending.Count;
            while (count-- > 0 && _pending.TryDequeue(out var action))
                action();
        }
    }
}
