# Optional platform code

Shared C# components live at the project root. Native platform code lives under
iOS/, Android/, Mac/, Windows/ and Linux/. Use DOTNATIVE_IOS, DOTNATIVE_ANDROID,
DOTNATIVE_MACOS, DOTNATIVE_WINDOWS, DOTNATIVE_LINUX and DOTNATIVE_SIMULATOR for
conditional branches.

Windows (WinUI 3) and Linux (GTK 4) support controls, scrolling and navigation.
`dotnet run` uses a two-process development host for hot reload and selects the
matching platform C# files; `dotnative publish windows|linux` builds a standalone
one-process application folder. Publishing is unpackaged: no installer, MSIX,
AppImage or code signing.
See docs/desktop-preview.md in the framework repository.
