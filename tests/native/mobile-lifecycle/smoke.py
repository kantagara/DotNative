"""Build an isolated template consumer and check native application lifecycle transitions."""

import argparse
import json
import os
import plistlib
from pathlib import Path
import subprocess
import tempfile
import time
import uuid
from xml.sax.saxutils import quoteattr

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]


def run(*args):
    subprocess.run(args, check=True, timeout=120)


def build(root, feed, platform, bundle, trace, team=None, resources=False):
    packages = list(feed.glob("DotNative.Templates.[0-9]*.nupkg"))
    if len(packages) != 1:
        raise ValueError("Expected one DotNative.Templates package in the feed")
    app = root / "MobileProbe"
    hive = ["--debug:custom-hive", root / "hive"]
    run("dotnet", "new", "install", packages[0], *hive)
    run("dotnet", "new", "dotnative", "-n", app.name, "-o", app, "--bundleId", bundle, *hive)
    source = (HERE / ("Resources.cs" if resources else "App.cs")).read_text()
    source = source.replace("probe-scheme", bundle)
    if platform == "android":
        manifest = app / "Platform/Android/app/src/main/AndroidManifest.xml"
        manifest.write_text(manifest.read_text().replace("</activity>", f"""
            <intent-filter>
                <action android:name="android.intent.action.VIEW" />
                <category android:name="android.intent.category.DEFAULT" />
                <category android:name="android.intent.category.BROWSABLE" />
                <data android:scheme="{bundle}" />
            </intent-filter>
        </activity>"""))
    else:
        ios = app / "Platform/iOS"
        (ios / "Probe.plist").write_bytes(plistlib.dumps({
            "CFBundleURLTypes": [{"CFBundleURLSchemes": [bundle]}]
        }))
        with (ios / "Runner.xcconfig").open("a") as config:
            config.write("\nINFOPLIST_FILE = Probe.plist\n")
    if trace:
        source = source.replace("traceOverride = null", "traceOverride = " + json.dumps(trace))
    (app / "App.cs").write_text(source)
    (root / "NuGet.Config").write_text(f"""<configuration>
  <packageSources>
    <clear/>
    <add key="local" value={quoteattr(str(feed))}/>
    <add key="nuget" value="https://api.nuget.org/v3/index.json"/>
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="DotNative"/><package pattern="DotNative.*"/></packageSource>
    <packageSource key="nuget"><package pattern="*"/></packageSource>
  </packageSourceMapping>
</configuration>""")
    if platform == "iphone":
        subprocess.run(["xcodebuild", "-project", app / "Platform/iOS/Runner.xcodeproj",
                        "-scheme", "Runner", "-configuration", "Debug", "-sdk", "iphoneos",
                        "-destination", "generic/platform=iOS", "-derivedDataPath", root / "build",
                        "DEVELOPMENT_TEAM=" + team, "CODE_SIGN_STYLE=Automatic", "build"],
                       check=True, env=dict(os.environ, NUGET_PACKAGES=str(root / "packages")))
        return root / "build/Build/Products/Debug-iphoneos/MobileProbe.app"
    subprocess.run(["bash", REPO / "scripts/ci/build-mobile-app.sh", platform, app],
                   check=True, env=dict(os.environ, DOTNATIVE_MOBILE_OUTPUT=str(root / "build"),
                                        NUGET_PACKAGES=str(root / "packages")))
    if platform == "android":
        return app / "Platform/Android/app/build/outputs/apk/debug/app-debug.apk"
    return root / "build/xcode/Build/Products/Debug-iphonesimulator/MobileProbe.app"


def exercise(launch, background, stop, read, link):
    expected = []

    def expect(*states):
        expected.extend(states)
        deadline = time.monotonic() + 20
        while time.monotonic() < deadline:
            rows = [line.split() for line in read().splitlines()]
            if len(rows) >= len(expected):
                if any(len(row) != 3 for row in rows):
                    raise RuntimeError(f"Invalid probe output {rows}")
                sessions, actual, results = zip(*rows)
                if any(result != ("Superseded" if state == "Linked" else "Missing" if session == sessions[0] or state == "CleanLogin" else "Restored")
                       for session, state, result in rows):
                    raise RuntimeError(f"Unexpected restoration status {rows}")
                if list(actual) != expected or len(set(sessions[:8])) != 1:
                    raise RuntimeError(f"Expected {expected}, got {rows}")
                print("Observed", rows[-2:], flush=True)
                return sessions
            time.sleep(.25)
        raise TimeoutError(f"Expected {expected}, got {rows}")

    launch()
    expect("Inactive", "Active")
    background()
    expect("Inactive", "Background")
    launch()
    expect("Inactive", "Active")
    background()
    expect("Inactive", "Background")
    stop()
    if read().splitlines()[-1].split()[1] == "Stopping":
        expected.append("Stopping")
    launch()
    sessions = expect("Inactive", "Active", "InterruptedWrite")
    if sessions[-1] == sessions[0] or len(set(sessions[-3:])) != 1:
        raise RuntimeError("Relaunch did not create a fresh application session")
    for stage in ("RecoveredAndSwitched", "CleanLogin"):
        stop()
        launch()
        previous = sessions
        sessions = expect(stage)
        if sessions[-1] in previous:
            raise RuntimeError(f"Expected a fresh session for {stage}")


    stop()
    link()
    if expect("Linked")[-1] in sessions:
        raise RuntimeError("Link was not a cold launch")


def exercise_resources(launch, background, read, pressure=None):
    def expect(*events):
        deadline = time.monotonic() + 15
        while time.monotonic() < deadline:
            rows = read().splitlines()
            if all(event in rows for event in events):
                print("Observed", rows, flush=True)
                return rows
            time.sleep(.25)
        raise TimeoutError(f"Expected {events}, got {rows}")

    launch()
    expect("Active")
    background()
    rows = expect("Background", "Worker")
    if any(row.startswith("Pressure") or row == "Expired" for row in rows):
        raise RuntimeError(f"Background alone expired the worker or emitted pressure: {rows}")
    if pressure:
        pressure()
        expect("Pressure Critical Background", "Expired")
    launch()
    rows = expect("Cancelled", "Expired")
    if rows.count("Worker") != 1 or rows.count("Expired") != 1:
        raise RuntimeError(f"Unexpected worker lifetime: {rows}")


def iphone(root, device, bundle, product, resources):
    tool = ["xcrun", "devicectl", "device"]
    target = ["--device", device]
    launch_info = root / "launch.json"
    log = root / "lifecycle.log"

    def launch():
        run(*tool, "process", "launch", *target, "--json-output", launch_info, bundle)

    def read():
        result = subprocess.run([*tool, "copy", "from", *target, "--source", "Documents/lifecycle.log",
                                 "--domain-type", "appDataContainer", "--domain-identifier", bundle,
                                 "--destination", log], capture_output=True, timeout=15)
        return log.read_text() if result.returncode == 0 else ""

    def stop():
        proc = json.loads(launch_info.read_text())["result"]["process"]
        pid = str(proc["processIdentifier"])
        processes = subprocess.check_output([*tool, "info", "processes", *target], text=True, timeout=20)
        if not any(line.split() == [pid, proc["executable"].removeprefix("file://")]
                   for line in processes.splitlines()):
            raise RuntimeError("The probe process is no longer running")
        run(*tool, "process", "terminate", *target, "--pid", pid, "--kill")

    run(*tool, "install", "app", *target, product)
    try:
        if resources:
            return exercise_resources(
                launch, lambda: run(*tool, "process", "launch", *target, "com.apple.Preferences"), read)
        exercise(launch, lambda: run(*tool, "process", "launch", *target, "com.apple.Preferences"),
                 stop, read, lambda: run(*tool, "process", "launch", *target,
                                         "--payload-url", bundle + "://inbox", bundle))
    finally:
        run(*tool, "uninstall", "app", *target, bundle)


def recreate(root, adb, bundle):
    runner = root / "MobileProbe/Platform/Android"
    tests = runner / "app/src/androidTest/java/com/dotnative/runtime"
    tests.mkdir(parents=True, exist_ok=True)
    for source in (HERE / "RecreationTest.java", HERE.parent / "ViewText.java"):
        (tests / source.name).write_text(source.read_text())
    subprocess.run(["bash", "gradlew", "--no-daemon", "assembleDebugAndroidTest"],
                   cwd=runner, check=True, timeout=180)
    run(*adb, "install", runner / "app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk")
    try:
        result = subprocess.check_output([*adb, "shell", "am", "instrument", "-w",
                                          bundle + ".test/android.test.InstrumentationTestRunner"],
                                         timeout=60, text=True)
        print(result)
        if "OK (1 test)" not in result:
            raise RuntimeError("Android recreation instrumentation failed")
        rows = subprocess.check_output([*adb, "shell", "run-as", bundle, "cat", "lifecycle.log"],
                                       timeout=10, text=True).splitlines()
        print(rows)
        active = [line.split() for line in rows if " Active " in line]
        if (len(active) != 2 or active[0][0] == active[1][0]
                or [row[2] for row in active] != ["Missing", "Restored"]):
            raise RuntimeError("Expected one activation per session and restored room")
    finally:
        run(*adb, "uninstall", bundle + ".test")


def smoke(root, args):
    bundle = "com.example.lifecycle" + uuid.uuid4().hex
    print("Probe ID", bundle, flush=True)
    if args.platform == "iphone":
        product = build(root, args.feed, "iphone", bundle, None, args.team, args.resources)
        iphone(root, args.device, bundle, product, args.resources)
    elif args.platform in ("android", "recreate"):
        adb = ["adb", "-s", args.device]
        apk = build(root, args.feed, "android", bundle, f"/data/data/{bundle}/lifecycle.log",
                    resources=args.resources)

        def read():
            result = subprocess.run([*adb, "shell", "run-as", bundle, "cat", "lifecycle.log"],
                                    capture_output=True, text=True, timeout=10)
            return result.stdout if result.returncode == 0 else ""

        run(*adb, "install", apk)
        try:
            if args.resources:
                return exercise_resources(
                    lambda: run(*adb, "shell", "am", "start", "-W", "-f", "0x10200000",
                                "-n", bundle + "/com.dotnative.runtime.NativeHost"),
                    lambda: run(*adb, "shell", "input", "keyevent", "KEYCODE_HOME"),
                    read, lambda: run(*adb, "shell", "am", "send-trim-memory", bundle, "COMPLETE"))
            if args.platform == "recreate":
                return recreate(root, adb, bundle)
            exercise(lambda: run(*adb, "shell", "am", "start", "-W", "-a", "android.intent.action.MAIN",
                                 "-c", "android.intent.category.LAUNCHER", "-f", "0x10200000",
                                 "-n", bundle + "/com.dotnative.runtime.NativeHost"),
                     lambda: run(*adb, "shell", "input", "keyevent", "KEYCODE_HOME"),
                     lambda: run(*adb, "shell", "am", "force-stop", bundle), read,
                     lambda: run(*adb, "shell", "am", "start", "-W", "-a", "android.intent.action.VIEW",
                                 "-d", bundle + "://inbox", "-p", bundle))
        finally:
            run(*adb, "uninstall", bundle)
    else:
        trace = root / "lifecycle.log"
        product = build(root, args.feed, "ios", bundle, str(trace))

        def simctl(command, target):
            run("xcrun", "simctl", command, args.device, target)

        simctl("install", product)
        try:
            exercise(lambda: simctl("launch", bundle),
                     lambda: simctl("launch", "com.apple.Preferences"),
                     lambda: simctl("terminate", bundle),
                     lambda: trace.read_text() if trace.exists() else "",
                     lambda: simctl("openurl", bundle + "://inbox"))
        finally:
            simctl("uninstall", bundle)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("platform", choices=["ios", "android", "iphone", "recreate"])
    parser.add_argument("device", help="iPhone UDID, booted simulator UDID or adb serial")
    parser.add_argument("feed", type=Path, help="Local RC package feed")
    parser.add_argument("--resources", action="store_true", help="Exercise background cancellation on Android or iPhone")
    parser.add_argument("--team", help="Development team for an existing wildcard iOS profile")
    with tempfile.TemporaryDirectory() as temp:
        opts = parser.parse_args()
        if opts.resources and opts.platform not in ("android", "iphone"):
            parser.error("--resources requires android or iphone")
        if opts.platform == "iphone" and not opts.team:
            parser.error("iphone requires --team")
        opts.feed = opts.feed.resolve()
        smoke(Path(temp).resolve(), opts)
    print("PASS", opts.platform)
