Native AppKit runner. Run `dotnet run -r osx-arm64` from the app directory.
The runner builds and opens an ad-hoc-signed .app in obj/DotNative/Mac.

With the matching DotNative CLI installed, run `dotnative publish mac` from the
project directory for a standalone Apple Silicon executable in
`artifacts/publish/osx-arm64/`. It is ad-hoc signed for local use. Run
`dotnative publish --bundle --icon AppIcon.png` to create a Finder app.
Both modes support static plugins without separate framework or resource bundles.
