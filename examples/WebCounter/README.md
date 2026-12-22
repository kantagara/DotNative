# DotNative.Web experiment

From the repository root with .NET 10, Rust and Python 3:

```sh
rustup target add wasm32-unknown-unknown
cargo build --locked --release --target wasm32-unknown-unknown --manifest-path native/web-layout/Cargo.toml
dotnet publish examples/WebCounter -c Release -o artifacts/browser
python3 -m http.server 8142 --bind 127.0.0.1 --directory artifacts/browser/wwwroot
```

Open http://127.0.0.1:8142. The project links the existing Counter source.
A single browser UI thread runs the C# RenderHost under .NET WebAssembly.
Each binary command batch crosses into a second WASM instance running the
shared Rust engine. Layout uses browser text measurements. The adapter visits
the visible tree after each flush and reuses DOM elements by node ID.

Only stack layout, plain text and buttons are supported. Other control kinds
throw. Advanced styling, navigation, scrolling, IME and animation are outside
this preview. One mount per page. No workload or server-side .NET process
is required to serve the published directory.

For the browser test, install Playwright as in .github/workflows/web-wasm.yml
and run `node tests/web/smoke.cjs` with the server running.

The demo also resolves IFilePicker through DI. Choose a file to compute a
local FNV-1a checksum with bounded reads. No file is sent to the server.
The project imports the plugin target directly because it uses a project
reference. See plugins/DotNative.FilePicker for the packaged equivalent.
