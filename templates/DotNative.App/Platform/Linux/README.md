# Linux desktop

Use a graphical session with .NET 10 and GTK 4.8 or later. On Ubuntu,
run these commands from the project root:

```sh
sudo apt-get install libgtk-4-1
dotnet run
```

`dotnet run` is the development mode: the native GTK 4 renderer connects to a
managed hot-reload host running as a second process.

## Publish

To build a standalone application folder and `.tar.gz` that runs in one process:

```sh
dotnet tool exec DotNative.Cli@0.1.0-rc.7 -- publish linux --project .
```

The output is in `artifacts/publish/<rid>/`: ship the `<App>` folder (the
executable and `libcore.so`) or the archive, not `symbols/`. For NativeAOT install clang and zlib1g-dev.
Use `--runtime managed` for a self-contained publish without NativeAOT.
Static C++ plugins also need Rust 1.94, pkg-config and GTK development files. The target machine needs GTK 4.8 or later,
`libicu` (unless the app sets `InvariantGlobalization=true`) and a glibc at least
as new as the build machine's. There is no AppImage, Flatpak, deb or `.desktop`
file. CI uses X11. Wayland has also been exercised on Hyprland.

See the
[desktop guide](https://github.com/kantagara/DotNative/blob/main/docs/desktop-preview.md)
for other distributions and publish limits.
