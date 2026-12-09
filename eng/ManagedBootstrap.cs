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
            Insets;
    }

#if !DOTNATIVE_ANDROID
    [System.Diagnostics.CodeAnalysis.DynamicDependency(
        System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All,
        typeof(NativeExportRoots)
    )]
#endif
    internal static void Initialize()
    {
#if !DOTNATIVE_ANDROID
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
        };
        if (Register(2, (nuint)sizeof(Callbacks), &callbacks) != 0)
            throw new InvalidOperationException(
                "Could not register the DotNative managed runtime bridge."
            );
    }

#if DOTNATIVE_ANDROID
    [LibraryImport("core", EntryPoint = "dotnative_register_managed_host")]
#else
    [LibraryImport("__Internal", EntryPoint = "dotnative_register_managed_host")]
#endif
    private static partial int Register(uint version, nuint size, Callbacks* callbacks);

#if !DOTNATIVE_ANDROID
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
