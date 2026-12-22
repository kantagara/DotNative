#!/usr/bin/env bash
# Generate a package-only consumer in a new directory. No install or deployment.
# Usage: mobile-core-consumer.sh <new-directory> <candidate-feed> [installed-cli]
# The template, runtime, plugins and default CLI all come from the candidate feed.
#   DOTNATIVE_APP_ID          application ID, default dev.dotnative.dxtrail
#   ANDROID_RUNTIME           build a debug-signed APK: nativeaot or managed
#   ANDROID_PUBLISH_PROFILE   publish a signed AAB with this absolute profile path
#   IOS_DEVICE, DOTNATIVE_APPLE_TEAM   build a development-signed device app
set -euo pipefail
feed=$(cd "${2:?Pass a local candidate feed}" && pwd -P)
app_id=${DOTNATIVE_APP_ID:-dev.dotnative.dxtrail}
if [[ -n "${3:-}" ]]; then
    cli=$(cd "$(dirname "$3")" && pwd -P)/$(basename "$3")
    test -x "$cli"
fi
only_version() {
    local files=("$feed/$1".[0-9]*.nupkg)
    if [[ ${#files[@]} -ne 1 || ! -f "${files[0]}" ]]; then
        echo "Expected one $1 version in $feed" >&2
        return 1
    fi
    basename "${files[0]#"$feed/$1."}" .nupkg
}
version=$(only_version DotNative)
mkdir "${1:?Pass a new directory}"
cd "$1"
export DOTNET_CLI_HOME="$PWD/user" NUGET_PACKAGES="$PWD/packages" NUGET_HTTP_CACHE_PATH="$PWD/http"
unset NUGET_FALLBACK_PACKAGES
# Bindings builds restore outside the app directory, so configure the user level.
mkdir -p "$DOTNET_CLI_HOME/.nuget/NuGet"
cat >"$DOTNET_CLI_HOME/.nuget/NuGet/NuGet.Config" <<XML
<configuration>
  <packageSources>
    <clear />
    <add key="candidates" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="candidates">
      <package pattern="DotNative" />
      <package pattern="DotNative.*" />
    </packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
dotnet new install "$feed/DotNative.Templates.$version.nupkg"
dotnet new dotnative -n DxTrail
if [[ -z "${cli:-}" ]]; then
    dotnet tool install DotNative.Cli --version "$version" --tool-path "$PWD/bin"
    cli="$PWD/bin/dotnative"
fi
mkdir lib
cat >lib/Cargo.toml <<'TOML'
[package]
name = "trail"
version = "0.1.0"
edition = "2021"
[lib]
path = "trail.rs"
TOML
echo 'int trail_score(int count);' > lib/trail.h
echo '#[no_mangle] pub extern "C" fn trail_score(count: i32) -> i32 { count.saturating_mul(7) }' > lib/trail.rs
cd DxTrail
for plugin in Camera Geolocator Permissions SecureStorage; do
    plugin_version=$(only_version "DotNative.$plugin")
    dotnet package add "DotNative.$plugin" --version "$plugin_version"
done
if grep -q ProjectReference DxTrail.csproj; then exit 1; fi
# Standard NuGet leaves application startup to the developer.
python3 - <<'DI'
from pathlib import Path
app = Path("App.cs")
text = app.read_text()
marker = "var builder = DotNativeApplication.CreateBuilder();"
assert text.count(marker) == 1
app.write_text("""using DotNative.Camera;
using DotNative.Geolocator;
using DotNative.Permissions;
using DotNative.SecureStorage;
""" + text.replace(marker, marker + """
        builder.Services.AddCamera();
        builder.Services.AddGeolocator();
        builder.Services.AddPermissions();
        builder.Services.AddSecureStorage();"""))
DI
dotnet build
if "$cli" plugin plan --project . --platform ios >../missing.log 2>&1; then
    echo "Expected missing iOS purpose validation" >&2
    exit 1
fi
grep -F DNNATIVE002 ../missing.log
mkdir Configuration
cat >Configuration/Privacy.cs <<'CS'
using DotNative.Plugins;
[assembly: CameraUsage("Attach a photo to a trail report.")]
[assembly: LocationUsage("Show trails near your location.")]
CS
"$cli" core add ../lib/trail.h --class TrailApi
"$cli" plugin plan --project . --platform ios >../ios.plan
"$cli" plugin plan --project . --platform android >../android.plan
grep -Fq NSCameraUsageDescription ../ios.plan
grep -Fq NSLocationWhenInUseUsageDescription ../ios.plan
grep -Fq ACCESS_FINE_LOCATION ../android.plan
# Preserve the application registrations. Exercise the actual channel and linked core.
python3 - <<'PY'
from pathlib import Path
app = Path("App.cs")
text = app.read_text().replace('new Text("Hello, DotNative!")', 'new Text(Status.Value).Semantics(label: "Storage check " + Status.Value)')
entry = "builder.Build().Run<App>();"
assert text.count(entry) == 1
app.write_text(text.replace(entry, """var app = builder.Build();
        var lifecycle = app.Services.GetRequiredService<IApplicationLifecycle>();
        lifecycle.Changed += activity => System.Console.WriteLine("DX_ACTIVITY " + activity);
        app.Run<App>();
        _ = Probe(app.Services);""").replace("    public override Element Build()", """
    private static readonly State<string> Status = new("Pending");

    private static async System.Threading.Tasks.Task Probe(System.IServiceProvider services)
    {
        try
        {
            _ = services.Camera;
            _ = services.Geolocator;
            _ = services.Permissions;
            var store = services.SecureStorage;
            var result = TrailApi.trail_score(6);
            var key = "probe-" + System.Guid.NewGuid().ToString("N");
            await store.WriteAsync(key, result.ToString());
            var saved = await store.ReadAsync(key);
            await store.DeleteAsync(key);
            if (saved != "42" || await store.ReadAsync(key) != null)
                throw new System.InvalidOperationException("Unexpected storage result");
            System.Console.WriteLine("DX_OK");
            // iOS keeps Keychain items when an app is removed. Report when the
            // previous process wrote the value instead of only that it exists.
            var previous = await store.ReadAsync("restart-probe");
            if (previous is not null && !previous.StartsWith("42|", System.StringComparison.Ordinal))
                throw new System.InvalidOperationException("Unexpected value after restart");
            await store.WriteAsync("restart-probe", result + "|" + System.DateTime.UtcNow.ToString("O"));
            Status.Value = previous is null ? "DX_OK first launch" : "DX_OK restart " + previous[3..];
            System.Console.WriteLine(previous is null ? "DX_FIRST_LAUNCH" : "DX_RESTART_OK previous=" + previous[3..]);
        }
        catch (System.Exception error)
        {
            Status.Value = "DX_FAIL";
            System.Console.WriteLine("DX_FAIL " + error.GetType().Name);
        }
    }

    public override Element Build()"""))
PY
if [[ -n "${ANDROID_RUNTIME:-}" ]]; then
    release=()
    if [[ "$ANDROID_RUNTIME" == nativeaot ]]; then release=(--release); fi
    "$cli" run android --project . --bindings --build-only --runtime "$ANDROID_RUNTIME" \
        --application-id "$app_id" ${release[@]+"${release[@]}"}
fi
if [[ -n "${ANDROID_PUBLISH_PROFILE:-}" ]]; then
    "$cli" publish android --project . --application-id "$app_id" \
        --publish-profile "$ANDROID_PUBLISH_PROFILE"
fi
if [[ -n "${IOS_DEVICE:-}" ]]; then
    "$cli" run ios --project . --bindings --build-only --application-id "$app_id" \
        --device "$IOS_DEVICE" --team "${DOTNATIVE_APPLE_TEAM:?Specify a development team}"
fi
echo "Consumer ready in $PWD. Run on each device and require DX_OK,"
echo "then stop and launch it again and require DX_RESTART_OK with the time of the first launch."
