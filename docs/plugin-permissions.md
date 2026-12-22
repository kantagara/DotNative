# Plugin permission contract

## App configuration in C#

Use the DotNative CLI and SDK 0.1.0-rc.6 or later. For a location plugin that declares location
access, put the following in `Configuration/Privacy.cs` in the app project.

```csharp
using DotNative.Plugins;

[assembly: LocationUsage("Show nearby restaurants on the map.")]
```

Any compiled app file works. Put assembly attributes after imports and before
namespace or type declarations. Use constant strings. Keep this file outside
excluded folders such as `Platform`. No change to `Program.cs` is necessary.

Inspect the requirements from the application directory.

```sh
dotnative plugin plan --project . --platform ios
dotnative plugin plan --project . --platform android
```

The CLI restores packages, reads evaluated C# source items and inspects managed
plugin assembly metadata. The JSON report shows declarations and their origins.
You do not maintain it. The plan does not compile the app, resolve the entire
Gradle graph or verify the installed Apple SDK. Use unconditional declarations
in regular source files. The scanner runs before source generators and uses
the project's Release evaluation.

DotNative mobile preview and bindings builds use this plan. An independent
`dotnet build` does not invoke the CLI validation. On iOS the example supplies
`NSLocationWhenInUseUsageDescription`. The Android plugin declaration adds coarse
and fine location permissions. The CLI stages generated files in build output.

## Plugin authors

In a compiled plugin file, declare only the capabilities the implementation uses.

```csharp
using DotNative.Plugins;

[assembly: AndroidPermission("location")]
[assembly: IosPermission("location")]
[assembly: IosFramework("CoreLocation")]
```

For a plugin targeting an older SDK, the equivalent metadata for the first line
is `[assembly: System.Reflection.AssemblyMetadata("DotNative.AndroidPermission", "location")]`.
The same naming convention applies to `IosPermission`, `IosFramework` and
`MavenDependency`. Keep the purpose text in the app so it describes the user's action.

Android accepts `camera`, `microphone`, `location`, `approximateLocation`,
`notifications`, `internet`, `biometrics` and `vibration`. The iOS requirement
names are `camera`, `microphone`, `location`, `faceId`, `tracking`, `photos`,
`addPhotos`, `localNetwork`, `bluetooth`, `motion` and `contacts`. Capitalize the
first letter and append `Usage` for the matching app attribute, such as
`FaceIdUsage` or `CameraUsage`.

A plugin can pin a Gradle dependency with
`[assembly: MavenDependency("androidx.annotation:annotation-jvm:1.9.1")]`.
Identical pins coalesce. Dynamic versions, snapshots and conflicting pins fail.
Use `IosFramework` for Apple system frameworks. Existing pinned XCFramework
manifests in `Platform/iOS/apple-dependencies.json` remain supported. The C#
attribute does not fetch Swift packages from source.

## Build diagnostics

- `DNNATIVE001` identifies an invalid declaration, duplicate app purpose or conflicting dependency versions.
- `DNNATIVE002` names the plugin, missing iOS key and C# attribute to add.
- `DNNATIVE003` reports a conflict with an existing plist or a restricted Android permission. A matching nonempty app plist purpose can satisfy a requirement.

## Runtime consent

Build declarations do not grant access. Ask for consent when the user invokes
the feature and recheck it before use. Handle denial, restrictions, cancellation,
device unavailability and settings changes explicitly. Never broaden access
after denial. Use the OS picker for user-selected files and honor its URI or
security scope. Private storage and ordinary playback need no extra prompts.
