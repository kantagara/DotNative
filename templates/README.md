# DotNative app template

## Build a local template package

From the repository root, use the .NET 10 SDK. This command creates a
template package locally. It does not publish to NuGet.

```sh
dotnet pack templates/DotNative.Templates.csproj -c Release -o bin/desktop-test -p:PackageVersion=0.1.0-desktop.4
dotnet new install ./bin/desktop-test/DotNative.Templates.0.1.0-desktop.4.nupkg
cd ..
dotnet new dotnative -n MyApp
cd MyApp
dotnet run
```

If a previous template has the same identity, check `dotnet new uninstall`
and uninstall the old template using the command shown there. Use a new
local package version when rebuilding to avoid cached copies.

## Windows and Linux

Install .NET 10. Windows x64 needs Visual Studio C++ Build Tools and a Windows SDK.
Linux needs a graphical desktop with GTK 4.8+. The release CLI restores its
matching renderer from NuGet. Local source-only packs require Rust 1.94.0.
Edit `App.cs` to try hot reload.

## Apple and Android

On Apple Silicon, `dotnet run` targets a booted iOS simulator.
Use `dotnet run -r osx-arm64` for AppKit or
`dotnet run -r linux-bionic-arm64 -p:DisableUnsupportedError=true` for Android.
See the [app guide](https://github.com/kantagara/DotNative/blob/main/templates/DotNative.App/README.md)
for the required platform tools.
