#!/usr/bin/env python3
"""Measure the FNI slice in all four frameworks under the same conditions.

Runs sequentially on one machine: lines of code, clean and incremental Release
build time, app size, cold startup and memory on the booted iOS Simulator and
the running Android emulator. Results go to results/<date>.json and are printed.

Usage: python3 comparisons/fni-slice/measure.py [--skip-build] [--runs N] [--only maui,uno]
(--only dotnative-full measures the complete FaliNamIgrac app with its plugins; it is not in the default set.)
"""

import argparse, signal, datetime, tempfile, json, os, pathlib, re, shutil, statistics, subprocess, time

ROOT = pathlib.Path(__file__).resolve().parents[2]
SLICE = ROOT / "comparisons/fni-slice"
DOTNET = str(pathlib.Path.home() / ".dotnet/dotnet")
ENV = dict(os.environ, DOTNET_ROOT=str(pathlib.Path.home() / ".dotnet"),
           PATH=f"{pathlib.Path.home()}/.dotnet:{pathlib.Path.home()}/Library/Android/sdk/platform-tools:{os.environ['PATH']}",
           DOTNET_CLI_TELEMETRY_OPTOUT="1")
# One dedicated emulator: every adb call (here and in child processes) goes to it.
ANDROID = os.environ.get("ANDROID_SERIAL", "emulator-5556")
ENV["ANDROID_SERIAL"] = ANDROID
os.environ["ANDROID_SERIAL"] = ANDROID
CLI = [DOTNET, "run", "--project", str(ROOT / "tools/DotNative.Cli"), "--"]
# One dedicated simulator for every measurement (others may be booted for development).
SIM = os.environ.get("FNI_SIM", "48B177A2-ABDF-40C5-A138-27AD48E213F0")
BINDINGS = ROOT / "artifacts/bindings-integration"


FNI = ROOT / "Samples/FaliNamIgrac"
# Only the screens in the slice (PARITY.md) plus the theme/chrome they use, so the
# line count compares the same screens; FNI's other features are not counted.
FNI_SLICE_FILES = [FNI / f for f in (
    "Core/Ui/FniTheme.cs", "Core/Ui/FniChrome.cs",
    "Features/Landing/Ui/LandingScreen.cs", "Features/Landing/Ui/OrbitMotion.cs",
    "Features/Auth/Ui/LoginScreen.cs", "Features/Auth/Ui/LoginMotion.cs",
    "Features/Catalog/Ui/HomeScreen.cs", "Features/Catalog/Ui/HomeGameCard.cs",
    "Features/Catalog/Ui/HomeFilters.cs", "Features/Catalog/Ui/HomeTabBar.cs",
    "Features/Catalog/Ui/HomeMyGames.cs", "Features/Catalog/Ui/GameDetailsScreen.cs",
    "Features/Catalog/Ui/GameDetailsProfiles.cs", "Features/Catalog/Ui/HomeChats.cs",
    "Features/Catalog/Ui/HomeProfile.cs")]


def frameworks():
    m, a, u, d = SLICE / "Maui", SLICE / "Avalonia", SLICE / "Uno", SLICE / "DotNativeSlice"
    rel = "bin/Release"

    def dotnative(project, name, app_id, touch):
        # Android uses the Gradle release variant (--release): the debug variant is debuggable,
        # which turns on CheckJNI and keeps ART from compiling the Java runner, so it started
        # about three times slower than the same code built as release.
        return dict(
            dir=project, id=app_id, files=FNI_SLICE_FILES, lines_dir=FNI,
            build={p: CLI + ["run", p, "--bindings", "--project", str(project), "--dotnet", DOTNET, "--build-only"]
                   + (["--release"] if p == "android" else [])
                   for p in ("ios", "android")},
            clean=[project / "bin", project / "obj", BINDINGS / f"build/ios/{name}", BINDINGS / f"build/android/{name}",
                   BINDINGS / f"plugins/android/{name}"],
            touch=touch,
            ios_app=BINDINGS / f"build/ios/{name}/bin/Release/net10.0-ios/iossimulator-arm64/{name}.app",
            apk=BINDINGS / f"plugins/android/{name}/Android/app/build/outputs/apk/release/app-release.apk")

    return {
        # DotNative is measured with FaliNamIgrac's own screens and demo services, built by
        # DotNativeSlice without any plugin package or native SDK, like the other three slices.
        "dotnative": dotnative(d, "FniSlice", "com.fnislice.dotnative", FNI / "App.cs"),
        # The full app (Firebase, AdMob, Cognito and the other plugins linked). Not part of the
        # comparison: run it explicitly with --only dotnative-full.
        "dotnative-full": dict(dotnative(FNI, "FaliNamIgrac", "com.dotnative.falinamigrac", FNI / "App.cs"),
                               explicit=True),
        "maui": dict(
            dir=m, id="com.fnislice.maui",
            build={"ios": [DOTNET, "build", str(m), "-c", "Release", "-f", "net10.0-ios", "-p:RuntimeIdentifier=iossimulator-arm64"],
                   "android": [DOTNET, "build", str(m), "-c", "Release", "-f", "net10.0-android", "-p:RuntimeIdentifier=android-arm64"]},
            clean=[m / "bin", m / "obj"], touch=m / "App.xaml.cs",
            ios_app=m / rel / "net10.0-ios/iossimulator-arm64/FniSlice.Maui.app",
            apk=m / rel / "net10.0-android/android-arm64/com.fnislice.maui-Signed.apk"),
        "avalonia": dict(
            dir=a, id="com.fnislice.avalonia",
            build={"ios": [DOTNET, "build", str(a / "FniSlice.Avalonia.iOS"), "-c", "Release", "-p:RuntimeIdentifier=iossimulator-arm64"],
                   "android": [DOTNET, "build", str(a / "FniSlice.Avalonia.Android"), "-c", "Release", "-p:RuntimeIdentifier=android-arm64"]},
            clean=[p for sub in ("FniSlice.Avalonia", "FniSlice.Avalonia.iOS", "FniSlice.Avalonia.Android")
                   for p in (a / sub / "bin", a / sub / "obj")],
            touch=a / "FniSlice.Avalonia/App.axaml.cs",
            ios_app=a / "FniSlice.Avalonia.iOS" / rel / "net10.0-ios/iossimulator-arm64/FniSlice.Avalonia.iOS.app",
            apk=a / "FniSlice.Avalonia.Android" / rel / "net10.0-android/android-arm64/com.fnislice.avalonia-Signed.apk"),
        "uno": dict(
            dir=u, id="com.fnislice.uno",
            build={"ios": [DOTNET, "build", str(u), "-c", "Release", "-f", "net10.0-ios", "-p:RuntimeIdentifier=iossimulator-arm64"],
                   "android": [DOTNET, "build", str(u), "-c", "Release", "-f", "net10.0-android", "-p:RuntimeIdentifier=android-arm64"]},
            clean=[u / "bin", u / "obj"], touch=u / "App.xaml.cs",
            ios_app=u / rel / "net10.0-ios/iossimulator-arm64/FniSlice.Uno.app",
            apk=u / rel / "net10.0-android/android-arm64/com.fnislice.uno-Signed.apk"),
    }


def run(cmd, timeout=3600, check=True):
    # Output goes to files, not pipes: dotnet leaves build servers (VBCSCompiler, node reuse) running
    # that inherit a pipe and keep communicate() waiting for EOF long after the build finished.
    with tempfile.TemporaryFile("w+") as out, tempfile.TemporaryFile("w+") as err:
        r = subprocess.run(cmd, cwd=ROOT, env=ENV, stdin=subprocess.DEVNULL, stdout=out, stderr=err, text=True,
                           timeout=timeout)
        out.seek(0)
        err.seek(0)
        r.stdout, r.stderr = out.read(), err.read()
    if check and r.returncode:
        raise RuntimeError(f"{' '.join(map(str, cmd))} failed:\n{r.stdout[-3000:]}\n{r.stderr[-2000:]}")
    return r


def count_lines(folder, files=None):
    """Non-blank lines of hand-written source, split into UI/app code and platform glue."""
    out = {"code": 0, "markup": 0, "platform": 0, "files": 0}
    for path in files or folder.rglob("*"):
        parts = set(path.parts)
        if not path.is_file() or parts & {"bin", "obj", "Resources", "Assets"}:
            continue
        if path.suffix not in (".cs", ".xaml", ".axaml", ".java", ".kt", ".m", ".swift"):
            continue
        lines = sum(1 for l in path.read_text(errors="ignore").splitlines() if l.strip())
        platform = bool(parts & {"Platform", "Platforms", "FniSlice.Avalonia.iOS", "FniSlice.Avalonia.Android"})
        # DotNative's Platform/ runner is copied unchanged from the app template; skip
        # files that still match it (generated scaffolding, like other frameworks' templates).
        rel = path.relative_to(folder)
        template = ROOT / "templates/DotNative.App" / rel
        if "Platform" in rel.parts and template.is_file() and template.read_bytes() == path.read_bytes():
            continue
        key = "platform" if platform else ("markup" if path.suffix in (".xaml", ".axaml") else "code")
        out[key] += lines
        out["files"] += 1
    return out


def size_mb(path):
    if path.is_dir():
        return round(sum(f.stat().st_size for f in path.rglob("*") if f.is_file()) / 1e6, 1)
    return round(path.stat().st_size / 1e6, 1)


def apk_download_mb(path):
    """Compressed size as delivered by a store (apkanalyzer). File size alone misleads: Gradle
    stores native libraries and dex uncompressed, the .NET Android SDK compresses them."""
    tools = sorted((pathlib.Path.home() / "Library/Android/sdk/cmdline-tools").glob("*/bin/apkanalyzer"))
    if not tools:
        return None
    r = run([str(tools[-1]), "apk", "download-size", str(path)], check=False)
    return round(int(r.stdout.strip()) / 1e6, 1) if r.stdout.strip().isdigit() else None


def timed_build(cmd):
    start = time.monotonic()
    run(cmd)
    return round(time.monotonic() - start, 1)


def ios_cold_start(fw, runs):
    """Launch with --console-pty and read FNI_FIRST_FRAME from the app's stdout; ms from launch call."""
    run(["xcrun", "simctl", "uninstall", SIM, fw["id"]], check=False)
    run(["xcrun", "simctl", "install", SIM, str(fw["ios_app"])])
    time.sleep(2)
    results, memory = [], []
    for i in range(runs + 1):  # first launch warms the simulator's caches and is discarded
        run(["xcrun", "simctl", "terminate", SIM, fw["id"]], check=False)
        time.sleep(2)
        t0 = time.time() * 1000
        proc = subprocess.Popen(["xcrun", "simctl", "launch", "--console-pty", SIM, fw["id"]],
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, env=ENV)
        pid, frame, deadline = None, None, time.time() + 40
        while time.time() < deadline:
            line = proc.stdout.readline()
            if not line:
                break
            if pid is None and fw["id"] + ":" in line:
                pid = line.split(":")[-1].strip()
            m = re.search(r"FNI_FIRST_FRAME unix_ms=(\d+)", line)
            if m:
                frame = int(m.group(1))
                break
        if frame and i > 0:
            results.append(frame - t0)
        time.sleep(3)
        listing = run(["xcrun", "simctl", "spawn", SIM, "launchctl", "list"], check=False).stdout
        found = re.search(r"^(\d+)\s+\S+\s+UIKitApplication:" + re.escape(fw["id"]) + r"\[", listing, re.M)
        pid = found.group(1) if found else pid
        if i > 0 and pid and pid.isdigit():
            # phys_footprint is what iOS jetsam counts; RSS includes shared simulator frameworks.
            fp = re.search(r"phys_footprint:\s+([\d.]+)\s*(KB|MB|GB)", run(["footprint", pid], check=False).stdout)
            if fp:
                memory.append(float(fp.group(1)) * {"KB": 1 / 1024, "MB": 1, "GB": 1024}[fp.group(2)])
        run(["xcrun", "simctl", "terminate", SIM, fw["id"]], check=False)
        proc.kill()
    return summarize(results), summarize(memory)


def android_cold_start(fw, runs):
    """am start -W TotalTime (launch to first frame drawn by the OS) and PSS after 3 s."""
    run(["adb", "uninstall", fw["id"]], check=False)
    run(["adb", "install", "-r", str(fw["apk"])])
    activity = run(["adb", "shell", "cmd", "package", "resolve-activity", "--brief", fw["id"]]).stdout.strip().splitlines()[-1]
    results, memory = [], []
    for i in range(runs + 1):
        run(["adb", "shell", "am", "force-stop", fw["id"]])
        time.sleep(2)
        r = run(["adb", "shell", "am", "start", "-W", "-n", activity])
        total = re.search(r"TotalTime: (\d+)", r.stdout)
        time.sleep(3)
        pss = re.search(r"TOTAL PSS:\s+(\d+)", run(["adb", "shell", "dumpsys", "meminfo", fw["id"]]).stdout) \
            or re.search(r"TOTAL\s+(\d+)", run(["adb", "shell", "dumpsys", "meminfo", fw["id"]]).stdout)
        if i > 0 and total:
            results.append(int(total.group(1)))
        if i > 0 and pss:
            memory.append(int(pss.group(1)) / 1024)
    run(["adb", "shell", "am", "force-stop", fw["id"]])
    return summarize(results), summarize(memory)


def video_frames(path):
    """Presented-frame stats from a simulator screen recording: the recorder only stores
    frames that changed on screen, so frame gaps are what the user saw. Uses the longest run
    of gaps under 500 ms (the scroll), not the idle time around it."""
    out = run(["ffprobe", "-v", "error", "-select_streams", "v", "-show_entries", "frame=pts_time",
               "-of", "csv=p=0", path]).stdout
    ts = [float(x) for x in out.replace(",", "").split()]
    gaps = [(b - a) * 1000 for a, b in zip(ts, ts[1:])]
    best, start = (0, 0), 0
    for i, g in enumerate(gaps + [1e9]):
        if g >= 500:
            if i - start > best[1] - best[0]:
                best = (start, i)
            start = i + 1
    a = sorted(gaps[best[0]:best[1]])
    if len(a) < 30:
        return None
    dur = sum(a) / 1000
    return {"fps": len(a) / dur, "p50_ms": a[len(a) // 2], "p95_ms": a[int(len(a) * .95)],
            "max_ms": a[-1], "slow_frames": sum(x > 25 for x in a), "seconds": dur}


def ios_scroll(fw, runs):
    """Launch with FNI_BENCH=scroll: the app opens Home signed in and scrolls the 2,000-game
    list at a constant 2,400 pt/s for 10 s by driving the native scroll view. Measured from a
    screen recording, because Avalonia and Uno render on their own thread, which an in-app
    display-link probe on the main thread cannot see."""
    out = []
    video = os.path.join(tempfile.gettempdir(), f"fni-scroll-{fw['id']}.mp4")
    for _ in range(runs):
        run(["xcrun", "simctl", "terminate", SIM, fw["id"]], check=False)
        time.sleep(2)
        app = subprocess.Popen(["xcrun", "simctl", "launch", "--console-pty", SIM, fw["id"]],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                               env=dict(ENV, SIMCTL_CHILD_FNI_BENCH="scroll"))
        time.sleep(2)
        if os.path.exists(video):
            os.remove(video)
        rec = subprocess.Popen(["xcrun", "simctl", "io", SIM, "recordVideo", "--codec", "h264", "--force", video],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(16)
        rec.send_signal(signal.SIGINT)
        rec.wait(timeout=30)
        app.kill()
        run(["xcrun", "simctl", "terminate", SIM, fw["id"]], check=False)
        stats = video_frames(video)
        if stats:
            out.append(stats)
    if not out:
        return None
    return {k: round(statistics.median(o[k] for o in out), 1) for k in out[0]} | {"n": len(out)}


def android_scroll(fw, runs):
    """Bench flag file -> app opens Home signed in; adb swipes for 10 s; dumpsys gfxinfo
    frame stats (HWUI frames only, so Avalonia's own GL surface is reported separately)."""
    flag = f"/sdcard/Android/data/{fw['id']}/files/fni-bench"
    out = []
    for _ in range(runs):
        run(["adb", "shell", "am", "force-stop", fw["id"]])
        run(["adb", "shell", "mkdir", "-p", flag.rsplit("/", 1)[0]], check=False)
        run(["adb", "shell", "touch", flag], check=False)
        activity = run(["adb", "shell", "cmd", "package", "resolve-activity", "--brief", fw["id"]]).stdout.strip().splitlines()[-1]
        run(["adb", "shell", "am", "start", "-W", "-n", activity])
        time.sleep(4)
        run(["adb", "shell", "dumpsys", "gfxinfo", fw["id"], "reset"], check=False)
        end = time.time() + 10
        while time.time() < end:
            run(["adb", "shell", "input", "swipe", "540", "1800", "540", "500", "150"], check=False)
        info = run(["adb", "shell", "dumpsys", "gfxinfo", fw["id"]], check=False).stdout
        row = {}
        for key, pat in (("frames", r"Total frames rendered: (\d+)"),
                         ("p50_ms", r"50th percentile: (\d+)ms"), ("p95_ms", r"95th percentile: (\d+)ms"),
                         ("p99_ms", r"99th percentile: (\d+)ms")):
            m = re.search(pat, info)
            if m:
                row[key] = float(m.group(1))
        if row:
            out.append(row)
        run(["adb", "shell", "rm", "-f", flag], check=False)
    run(["adb", "shell", "am", "force-stop", fw["id"]])
    if not out:
        return None
    res = {k: round(statistics.median(o[k] for o in out if k in o), 2) for k in out[0]} | {"n": len(out)}
    # A 10 s swipe on a UI-thread/HWUI app renders ~600 frames. Frameworks that draw on their own
    # GL/Skia surface present few or no HWUI frames, so gfxinfo percentiles describe something else.
    if res.get("frames", 0) < 300:
        res["comparable"] = False
        res["note"] = "gfxinfo sees too few frames: the framework draws on its own surface; p95/p99 not comparable"
    else:
        res["comparable"] = True
    return res


def wait_for(probe, seconds):
    end = time.time() + seconds
    while time.time() < end:
        found = probe()
        if found:
            return found
        time.sleep(0.05)
    return None


def summarize(values):
    if not values:
        return None
    return {"median": round(statistics.median(values), 1), "min": round(min(values), 1),
            "max": round(max(values), 1), "n": len(values)}


def write_report(report, path):
    """Merge into an existing results file so --only reruns replace just their framework."""
    path = pathlib.Path(path)
    merged = json.loads(path.read_text()) if path.exists() else {"frameworks": {}}
    merged.update({k: v for k, v in report.items() if k != "frameworks"})
    merged["frameworks"].update(report["frameworks"])
    path.write_text(json.dumps(merged, indent=2))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--skip-build", action="store_true")
    ap.add_argument("--runs", type=int, default=5)
    ap.add_argument("--only", default="")
    ap.add_argument("--out", default=str(SLICE / "results/2026-12-11-parity.json"))
    args = ap.parse_args()
    (SLICE / "results").mkdir(exist_ok=True)
    report = {"android_device": ANDROID, "ios_device": SIM, "date": datetime.datetime.now().isoformat(timespec="seconds"),
              "machine": run(["sysctl", "-n", "machdep.cpu.brand_string"]).stdout.strip(),
              "dotnet": run([DOTNET, "--version"]).stdout.strip(),
              "xcode": run(["xcodebuild", "-version"]).stdout.split("\n")[0],
              "frameworks": {}}
    selected = [s for s in args.only.split(",") if s]
    for name, fw in frameworks().items():
        if (selected and name not in selected) or (not selected and fw.get("explicit")):
            continue
        print(f"== {name}", flush=True)
        r = report["frameworks"][name] = {"lines": count_lines(fw.get("lines_dir", fw["dir"]), fw.get("files"))}
        if not args.skip_build:
            for p in ("ios", "android"):
                for c in fw["clean"]:
                    shutil.rmtree(c, ignore_errors=True)
                clean = timed_build(fw["build"][p])
                fw["touch"].touch()
                incremental = timed_build(fw["build"][p])
                r[f"build_{p}_s"] = {"clean": clean, "incremental": incremental}
                print(f"   build {p}: clean {clean}s, incremental {incremental}s", flush=True)
            # the clean Android build removed the iOS output of single-project apps; rebuild it
            run(fw["build"]["ios"])
        r["ios_app_mb"] = size_mb(fw["ios_app"])
        r["apk_mb"] = size_mb(fw["apk"])
        r["apk_download_mb"] = apk_download_mb(fw["apk"])
        r["ios_start_ms"], r["ios_footprint_mb"] = ios_cold_start(fw, args.runs)
        r["android_start_ms"], r["android_pss_mb"] = android_cold_start(fw, args.runs)
        r["ios_scroll"] = ios_scroll(fw, 3)
        r["android_scroll"] = android_scroll(fw, 3)
        print(json.dumps(r, indent=1), flush=True)
        write_report(report, args.out)
    print(f"wrote {args.out}")


if __name__ == "__main__":
    main()
