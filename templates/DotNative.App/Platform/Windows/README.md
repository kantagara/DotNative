# Windows desktop

Install .NET 10, Visual Studio Build Tools
with **Desktop development with C++**, and a Windows SDK. In the project root:

```powershell
dotnet run
```

`Platform/Windows/run.cmd` uses the active x64 developer environment or finds
Visual Studio with `vswhere`. If the linker cannot find `msvcrt.lib`, check
the C++ workload and SDK, then retry in x64 Developer PowerShell.

WinUI 3 renders the controls. `dotnet run` is the development mode: a managed development host runs C# in a
second process and supports hot reload.

## Publish

To build a standalone, unpackaged application folder and zip (no .NET or Windows
App SDK install needed on the target; Windows 10 1809 or later):

```powershell
dotnet tool exec DotNative.Cli@0.1.0-rc.7 -- publish windows --project .
```

The output is in `artifacts/publish/<rid>/`: ship the `<App>` folder or the zip,
not `symbols/`. Build on Windows; the C++ build tools above are
required. There is no installer, MSIX or code signing. Put an icon at
`Platform/Windows/app.ico` to use it for the executable. The app carries two
NativeAOT runtimes (application and WinUI renderer) and the self-contained
Windows App SDK, so the folder is large (about 117 MB for Counter).

See the [desktop guide](https://github.com/kantagara/DotNative/blob/main/docs/desktop-preview.md)
for publish requirements and limits.
