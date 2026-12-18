using System.Runtime.InteropServices;
using DotNative;

namespace DotNative.Generated;

internal static unsafe partial class ManagedBootstrap
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Callbacks
    {
        public nint Start,
            Resize,
            Tick,
            Stop,
            Activity,
            Theme,
            Accessibility,
            Insets,
            Pump;
    }

#if !DOTNATIVE_ANDROID && !DOTNATIVE_DESKTOP
    [System.Diagnostics.CodeAnalysis.DynamicDependency(
        System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All,
        typeof(NativeExportRoots)
    )]
#endif
    internal static void Initialize()
    {
#if DOTNATIVE_DESKTOP
        // Windows and Linux ship the Rust core as a shared library in the
        // application directory. Resolve it there for every assembly that
        // imports "core": the search never falls back to PATH or the working
        // directory.
        NativeLibrary.SetDllImportResolver(typeof(NativeTransport).Assembly, ResolveCore);
        NativeLibrary.SetDllImportResolver(typeof(ManagedBootstrap).Assembly, ResolveCore);
#elif !DOTNATIVE_ANDROID
        // The Apple SDK links Rust into its runtime-owned native executable.
        NativeLibrary.SetDllImportResolver(typeof(NativeTransport).Assembly, ResolveCore);
#if DOTNATIVE_SKIA
        NativeLibrary.SetDllImportResolver(
            typeof(DotNative.Skia.SkiaRenderer).Assembly,
            (name, _, _) =>
                name == "dotnative_skia_layout" ? NativeLibrary.GetMainProgramHandle() : 0
        );
#endif
#endif
        var callbacks = new Callbacks
        {
            Start = (nint)(delegate* unmanaged[Cdecl]<float, float, int>)&AppEntry.Start,
            Resize = (nint)(delegate* unmanaged[Cdecl]<float, float, int>)&AppEntry.Resize,
            Tick = (nint)(delegate* unmanaged[Cdecl]<int>)&AppEntry.Tick,
            Stop = (nint)(delegate* unmanaged[Cdecl]<int>)&AppEntry.Stop,
            Activity = (nint)(delegate* unmanaged[Cdecl]<int, int>)&AppEntry.Activity,
            Theme = (nint)(delegate* unmanaged[Cdecl]<int, int>)&AppEntry.SystemTheme,
            Accessibility = (nint)
                (delegate* unmanaged[Cdecl]<int, float, int, int>)&AppEntry.Accessibility,
            Insets = (nint)(delegate* unmanaged[Cdecl]<float, float, float, int>)&AppEntry.Insets,
            Pump = (nint)(delegate* unmanaged[Cdecl]<int>)&AppEntry.Pump,
        };
        if (Register(3, (nuint)sizeof(Callbacks), &callbacks) != 0)
            throw new InvalidOperationException(
                "Could not register the DotNative managed runtime bridge."
            );
    }

#if DOTNATIVE_ANDROID || DOTNATIVE_DESKTOP
    [LibraryImport("core", EntryPoint = "dotnative_register_managed_host")]
#else
    [LibraryImport("__Internal", EntryPoint = "dotnative_register_managed_host")]
#endif
    private static partial int Register(uint version, nuint size, Callbacks* callbacks);

#if DOTNATIVE_DESKTOP
    private static nint _core;

    private static nint ResolveCore(
        string name,
        System.Reflection.Assembly assembly,
        DllImportSearchPath? path
    )
    {
        if (name != "core")
            return 0;
        if (_core == 0)
            _core = NativeLibrary.Load(
                Path.Combine(
                    AppContext.BaseDirectory,
                    OperatingSystem.IsWindows() ? "core.dll" : "libcore.so"
                )
            );
        return _core;
    }

    // WinUI requires a single-threaded apartment on the thread that owns the window.
#if DOTNATIVE_WINDOWS
    [STAThread]
#endif
    private static int Main()
    {
        try
        {
            Initialize();
            var title = System.Text.Encoding.UTF8.GetBytes(
                System.Reflection.CustomAttributeExtensions
                    .GetCustomAttribute<System.Reflection.AssemblyTitleAttribute>(
                        typeof(ManagedBootstrap).Assembly
                    )
                    ?.Title
                    ?? ""
            );
            fixed (byte* text = title)
                if (Configure(text, (nuint)title.Length, 0, 0) != 0)
                    throw new InvalidOperationException(
                        "Could not configure the DotNative window."
                    );
        }
        catch (Exception error)
        {
            AppEntry.ReportStartupFailure(error);
            return 1;
        }
        return RunNativeRunner(0, 0);
    }

    [LibraryImport("core", EntryPoint = "dotnative_desktop_configure")]
    private static partial int Configure(byte* title, nuint length, float width, float height);

    [LibraryImport("core", EntryPoint = "dotnative_runner_main")]
    private static partial int RunNativeRunner(int argc, nint argv);
#elif !DOTNATIVE_ANDROID
    private static nint ResolveCore(
        string name,
        System.Reflection.Assembly assembly,
        DllImportSearchPath? path
    ) => name == "core" ? NativeLibrary.GetMainProgramHandle() : 0;

    private static int Main()
    {
        Initialize();
        return RunNativeRunner(0, 0);
    }

    [LibraryImport("__Internal", EntryPoint = "dotnative_runner_main")]
    private static partial int RunNativeRunner(int argc, nint argv);
#endif
}

#if DOTNATIVE_ANDROID
[Android.App.Application]
public sealed class ManagedApplication : Android.App.Application
{
    public ManagedApplication(nint handle, Android.Runtime.JniHandleOwnership ownership)
        : base(handle, ownership) { }

#if DOTNATIVE_SKIA
    internal static Android.App.Activity? CurrentActivity;

    private sealed class Activities
        : Java.Lang.Object,
            Android.App.Application.IActivityLifecycleCallbacks
    {
        public void OnActivityCreated(Android.App.Activity activity, Android.OS.Bundle? state) =>
            CurrentActivity = activity;

        public void OnActivityDestroyed(Android.App.Activity activity)
        {
            if (ReferenceEquals(CurrentActivity, activity))
                CurrentActivity = null;
        }

        public void OnActivityPaused(Android.App.Activity activity) { }

        public void OnActivityResumed(Android.App.Activity activity) => CurrentActivity = activity;

        public void OnActivitySaveInstanceState(
            Android.App.Activity activity,
            Android.OS.Bundle state
        ) { }

        public void OnActivityStarted(Android.App.Activity activity) { }

        public void OnActivityStopped(Android.App.Activity activity) { }
    }
#endif

    public override void OnCreate()
    {
        base.OnCreate();
#if DOTNATIVE_SKIA
        RegisterActivityLifecycleCallbacks(new Activities());
#endif
        ManagedBootstrap.Initialize();
    }
}
#endif
