#!/usr/bin/env python3
"""Build and run tests/native/ContractApp against the real DotNative.ContractSample plugin.

    python3 tests/native/contracts/run-contract-app.py --platform mac
    python3 tests/native/contracts/run-contract-app.py --platform ios [--device <simulator UDID>]
    python3 tests/native/contracts/run-contract-app.py --platform android [--device emulator-5554] [--app-thread]
    python3 tests/native/contracts/run-contract-app.py --platform mac --preview

Release builds are the NativeAOT in-process apps (the Platform/ runner scripts of the app template,
staged next to the app on demand). --preview runs the same app under the hot-reload preview through
the repo CLI ('dotnative run <platform> --hot-reload'): C# in the DevHost process, natives in the
native preview runner, sync calls crossing the preview connection.

The app prints one JSON document between CONTRACT_APP_RESULT_BEGIN / CONTRACT_APP_RESULT_END lines.
It is written to tests/native/contracts/results/<platform>-<release|preview>-<YYYY-MM-DD>.json.
The exit code is non-zero on any failed scenario, a timeout, or a missing result.
"""
import argparse
import datetime
import json
import os
import pathlib
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import time

ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tests/native"))
from android_manifest import set_app_thread  # noqa: E402

APP = ROOT / "tests/native/ContractApp"
TEMPLATE = ROOT / "templates/DotNative.App/Platform"
RESULTS = ROOT / "tests/native/contracts/results"
BUNDLE_ID = "com.dotnative.contractapp"
BEGIN, END = "CONTRACT_APP_RESULT_BEGIN", "CONTRACT_APP_RESULT_END"
DEFAULT_SIMULATOR = "48B177A2-ABDF-40C5-A138-27AD48E213F0"

parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
parser.add_argument("--platform", required=True, choices=("mac", "ios", "android"))
parser.add_argument("--preview", action="store_true", help="run under the hot-reload preview instead of the release app")
parser.add_argument("--app-thread", action="store_true", help="Android release: run the app on a thread of its own")
parser.add_argument("--device", help="iOS simulator UDID or Android serial")
parser.add_argument("--timeout", type=int, default=240, help="seconds to wait for the result after launch")
parser.add_argument("--build-timeout", type=int, default=1800)
parser.add_argument("--skip-build", action="store_true", help="reuse the previous build output")
parser.add_argument("--output", type=pathlib.Path, help="result file (default: results/<platform>-<mode>-<date>.json)")
args = parser.parse_args()

env = os.environ.copy()
env["DOTNET_ROOT"] = os.environ.get("DOTNATIVE_DOTNET_ROOT", str(pathlib.Path.home() / ".dotnet"))
env["PATH"] = str(pathlib.Path.home() / ".dotnet") + os.pathsep + env["PATH"]
env.setdefault("JAVA_HOME", "/opt/homebrew/opt/openjdk@17")
env.setdefault("ANDROID_HOME", str(pathlib.Path.home() / "Library/Android/sdk"))
mode = "preview" if args.preview else "release"


def log(message):
    print(f"[contract-app] {message}", flush=True)


def run(command, **kwargs):
    log("$ " + " ".join(str(c) for c in command))
    kwargs.setdefault("cwd", ROOT)
    kwargs.setdefault("env", env)
    kwargs.setdefault("timeout", args.build_timeout)
    subprocess.run([str(c) for c in command], check=True, **kwargs)


def stage_platform(*platforms):
    """Copy the app template's runner projects next to the app (git-ignored) for this app's name."""
    for platform in platforms:
        source, target = TEMPLATE / platform, APP / "Platform" / platform
        if target.exists() and (target / ".staged").exists():
            continue
        if target.exists():
            shutil.rmtree(target)
        shutil.copytree(source, target, ignore=shutil.ignore_patterns("bin", "obj", "build", ".gradle", "artifacts", "xcuserdata"))
        for path in target.rglob("*"):
            if not path.is_file():
                continue
            try:
                text = path.read_text()
            except UnicodeDecodeError:
                continue
            fixed = text.replace("com.example.dotnativeapp", BUNDLE_ID).replace("AppName", "ContractApp")
            if path.name == "run.sh" and platform == "Mac":
                fixed = re.sub(r'^open .*\n?', "", fixed, flags=re.M)  # build only, the runner launches it
            if fixed != text:
                path.write_text(fixed)
        (target / ".staged").write_text("staged by run-contract-app.py\n")


def extract(text):
    """The JSON between the last BEGIN/END marker lines, or None."""
    found = None
    # iOS routes Console output through NSLog ("2026-12-12 21:07:26.052 ContractApp[10746:46590775] ").
    prefix = re.compile(r"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d+ \S+\[\d+:\d+\] ")
    lines = [prefix.sub("", line) for line in text.splitlines()]
    for index, line in enumerate(lines):
        if line.strip().endswith(BEGIN):
            for follow in range(index + 1, len(lines)):
                if lines[follow].strip().endswith(END):
                    found = "".join(l.strip() for l in lines[index + 1 : follow])
                    break
    return found


def finish(text, source_note):
    payload = extract(text)
    if payload is None:
        log(f"no result JSON found ({source_note}). Tail of the output:")
        print("\n".join(text.splitlines()[-40:]))
        return 2
    try:
        document = json.loads(payload)
    except json.JSONDecodeError as error:
        log(f"result JSON is invalid: {error}")
        print(payload[:2000])
        return 2
    RESULTS.mkdir(parents=True, exist_ok=True)
    target = args.output or RESULTS / f"{document.get('platform', args.platform)}-{document.get('mode', mode)}-{datetime.date.today():%Y-%m-%d}.json"
    target.write_text(json.dumps(document, indent=2) + "\n")
    failed = [s for s in document["scenarios"] if not s["pass"]]
    for scenario in document["scenarios"]:
        label = "SKIP" if scenario.get("skipped") else ("PASS" if scenario["pass"] else "FAIL")
        print(f"  {label} {scenario['name']} ({scenario['ms']} ms) {scenario['detail']}")
    summary = document["summary"]
    log(f"{document['platform']} {document['mode']}: {summary['passed']} passed, {summary['failed']} failed, {summary['skipped']} skipped -> {target}")
    return 1 if failed else 0


def app_environment(extra=None):
    values = {"CONTRACT_APP_MODE": mode, "CONTRACT_APP_EXIT": "1"}
    values.update(extra or {})
    return values


# ---- macOS ------------------------------------------------------------------------------------


def mac_release():
    out = APP / "obj/DotNative/Mac"
    binary = out / "ContractApp.app/Contents/MacOS/ContractApp"
    if not args.skip_build:
        stage_platform("Mac")
        run(["bash", APP / "Platform/Mac/run.sh"])
    result_file = pathlib.Path(tempfile.mkdtemp(prefix="contract-app-")) / "result.json"
    log(f"launching {binary}")
    child_env = dict(env, **app_environment({"CONTRACT_APP_OUTPUT": str(result_file), "CONTRACT_APP_PLATFORM": "mac"}))
    process = subprocess.Popen([str(binary)], cwd=ROOT, env=child_env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, start_new_session=True)
    try:
        output, _ = process.communicate(timeout=args.timeout)
    except subprocess.TimeoutExpired:
        os.killpg(process.pid, signal.SIGKILL)
        output, _ = process.communicate()
        log(f"timeout after {args.timeout} s")
        print(output[-3000:])
        return 3
    log(f"app exited with {process.returncode}")
    return finish(output, "stdout")


# ---- iOS simulator ----------------------------------------------------------------------------


def ios_release():
    device = args.device or DEFAULT_SIMULATOR
    derived = APP / "obj/DotNative/xcode"
    product = derived / "Build/Products/Debug-iphonesimulator/ContractApp.app"
    if not args.skip_build:
        stage_platform("iOS")
        run(["xcodebuild", "-project", APP / "Platform/iOS/Runner.xcodeproj", "-scheme", "Runner", "-configuration", "Debug",
             "-sdk", "iphonesimulator", "-destination", "generic/platform=iOS Simulator", "-derivedDataPath", derived,
             "CODE_SIGNING_ALLOWED=NO", "PATH=" + env["PATH"], "DOTNET_ROOT=" + env["DOTNET_ROOT"],
             "build"])
    run(["xcrun", "simctl", "bootstatus", device])
    subprocess.run(["xcrun", "simctl", "terminate", device, BUNDLE_ID], check=False)
    run(["xcrun", "simctl", "install", device, product])
    child_env = dict(env)
    for key, value in app_environment({"CONTRACT_APP_PLATFORM": "ios"}).items():
        child_env["SIMCTL_CHILD_" + key] = value
    log(f"launching {BUNDLE_ID} on {device}")
    process = subprocess.Popen(["xcrun", "simctl", "launch", "--console", "--terminate-running-process", device, BUNDLE_ID],
                               cwd=ROOT, env=child_env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, start_new_session=True)
    try:
        output, _ = process.communicate(timeout=args.timeout)
    except subprocess.TimeoutExpired:
        os.killpg(process.pid, signal.SIGKILL)
        output, _ = process.communicate()
        subprocess.run(["xcrun", "simctl", "terminate", device, BUNDLE_ID], check=False)
        log(f"timeout after {args.timeout} s")
        print(output[-3000:])
        return 3
    return finish(output, "simctl --console")


# ---- Android ----------------------------------------------------------------------------------


def android_release():
    serial = args.device
    adb = [str(pathlib.Path(env["ANDROID_HOME"]) / "platform-tools/adb")] + (["-s", serial] if serial else [])
    if not args.skip_build:
        stage_platform("Android")
        set_app_thread(APP / "Platform/Android", args.app_thread)
        build_env = dict(env)
        if serial:
            build_env["ANDROID_SERIAL"] = serial
        subprocess.run(["adb", "logcat", "-c"], check=False)
        run(["bash", APP / "Platform/Android/run.sh"], env=build_env)
    else:
        run(adb + ["shell", "am", "force-stop", BUNDLE_ID])
        run(adb + ["logcat", "-c"])
        run(adb + ["shell", "am", "start", "-n", f"{BUNDLE_ID}/com.dotnative.runtime.NativeHost"])
    deadline = time.monotonic() + args.timeout
    text = ""
    while time.monotonic() < deadline:
        time.sleep(2)
        text = subprocess.run(adb + ["logcat", "-d", "-s", "ContractApp:I"], capture_output=True, text=True).stdout
        # logcat prefixes every line ("I/ContractApp(1234): ..."); the markers end the prefix.
        lines = [re.sub(r"^.*?ContractApp\s*:?\s*", "", l) for l in text.splitlines()]
        text = "\n".join(lines)
        if extract(text) is not None:
            break
    else:
        log(f"timeout after {args.timeout} s")
        print(text[-3000:])
        return 3
    return finish(text, "logcat")


# ---- preview ----------------------------------------------------------------------------------


def preview():
    sys.path.insert(0, str(ROOT / "tests/native"))
    # The CLI builds the app with its project references and runs it under the hot-reload preview.
    device = args.device or (DEFAULT_SIMULATOR if args.platform == "ios" else None)
    work = pathlib.Path(tempfile.mkdtemp(prefix="contract-preview-"))
    result_file = work / "result.json"
    log_file = work / "preview.log"
    command = ["dotnet", "run", "--project", "tools/DotNative.Cli", "--", "run", args.platform, "--hot-reload", "--project", str(APP)]
    if device:
        command += ["--device", device]
    child_env = dict(env, **app_environment({"CONTRACT_APP_OUTPUT": str(result_file), "CONTRACT_APP_PLATFORM": args.platform,
                                              "CONTRACT_APP_EXIT": "0"}))
    log("$ " + " ".join(command))
    with log_file.open("w") as stream:
        process = subprocess.Popen(command, cwd=ROOT, env=child_env, stdout=stream, stderr=subprocess.STDOUT, start_new_session=True)
        try:
            deadline = time.monotonic() + args.build_timeout + args.timeout
            text = ""
            while time.monotonic() < deadline:
                time.sleep(2)
                text = log_file.read_text(errors="replace")
                if extract(text) is not None:
                    break
                if process.poll() is not None:
                    text = log_file.read_text(errors="replace")
                    break
            else:
                log("timeout waiting for the preview result")
                print(text[-4000:])
                return 3
        finally:
            if process.poll() is None:
                os.killpg(process.pid, signal.SIGINT)
                try:
                    process.wait(timeout=20)
                except subprocess.TimeoutExpired:
                    os.killpg(process.pid, signal.SIGKILL)
    log(f"preview log: {log_file}")
    return finish(text, str(log_file))


def main():
    if args.preview:
        return preview()
    return {"mac": mac_release, "ios": ios_release, "android": android_release}[args.platform]()


sys.exit(main())
