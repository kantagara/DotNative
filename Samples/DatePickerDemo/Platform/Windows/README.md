# Windows desktop

The sample uses WinUI 3 controls, scrolling, form controls and a
retained navigation stack with push/Back transitions. Rust owns the native host
window and calls the NativeAOT WinUI renderer through its C ABI.
Install .NET 10, Rust 1.94 (MSVC), C++ Build Tools and Windows SDK, then run:

```sh
dotnet run --project tools/DotNative.Cli -- run windows --hot-reload --project Samples/WidgetSamples
```

The runner builds in Release; the managed host supports UI Hot Reload.
Platform/Windows/*.cs and DOTNATIVE_WINDOWS select platform-specific C# code.
`--hot-reload` runs C# in a separate development host process. For a standalone
one-process application use `dotnative publish windows --project <dir>` (or
`--bindings --build-only` to build it without packaging). The result is unpackaged:
no installer, MSIX or code signing. Native plugin handler support has the limits
documented in the desktop guide.
See docs/desktop-preview.md in the framework repository for limits and verification.
