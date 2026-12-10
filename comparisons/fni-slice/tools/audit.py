#!/usr/bin/env python3
"""Audits the four FNI comparison apps: which packages each restores and which asset files each
built package carries. Exits 1 when an app references a package that is not its UI framework.

Run after building (measure.py builds all four):
    python3 comparisons/fni-slice/tools/audit.py

Packages are read from each project's obj/project.assets.json. A project may reference, by its
own PackageReference, only the packages in ALLOWED; packages the .NET or framework SDK adds on
its own are marked "autoReferenced" by NuGet and are listed as (sdk). Every other restored
package must be a dependency of an allowed one, which the walk over the lock file checks.

Assets: every file under Shared/Assets must be inside each built .app and .apk, byte for byte
(as a file, or embedded in a binary or an uncompressed archive entry).
"""
import json, pathlib, sys, zipfile

SLICE = pathlib.Path(__file__).resolve().parents[1]
ROOT = SLICE.parents[1]
ASSETS = SLICE / "Shared/Assets"

APPS = {
    "dotnative": {
        "projects": ["DotNativeSlice", "../../src/DotNative"],
        "allowed": [],
        "app": ROOT / "artifacts/bindings-integration/build/ios/FniSlice/bin/Release/net10.0-ios/iossimulator-arm64/FniSlice.app",
        "apk": ROOT / "artifacts/bindings-integration/plugins/android/FniSlice/Android/app/build/outputs/apk/release/app-release.apk",
    },
    "maui": {
        "projects": ["Maui"],
        "allowed": ["Microsoft.Maui.Controls"],
        "app": SLICE / "Maui/bin/Release/net10.0-ios/iossimulator-arm64/FniSlice.Maui.app",
        "apk": SLICE / "Maui/bin/Release/net10.0-android/android-arm64/com.fnislice.maui-Signed.apk",
    },
    "avalonia": {
        "projects": ["Avalonia/FniSlice.Avalonia", "Avalonia/FniSlice.Avalonia.iOS", "Avalonia/FniSlice.Avalonia.Android"],
        "allowed": ["Avalonia", "Avalonia.Themes.Fluent", "Avalonia.iOS", "Avalonia.Android"],
        "app": SLICE / "Avalonia/FniSlice.Avalonia.iOS/bin/Release/net10.0-ios/iossimulator-arm64/FniSlice.Avalonia.iOS.app",
        "apk": SLICE / "Avalonia/FniSlice.Avalonia.Android/bin/Release/net10.0-android/android-arm64/com.fnislice.avalonia-Signed.apk",
    },
    "uno": {
        "projects": ["Uno"],
        "allowed": [],  # Uno.Sdk is an MSBuild SDK; its packages arrive as (sdk) references.
        "app": SLICE / "Uno/bin/Release/net10.0-ios/iossimulator-arm64/FniSlice.Uno.app",
        "apk": SLICE / "Uno/bin/Release/net10.0-android/android-arm64/com.fnislice.uno-Signed.apk",
    },
}
ALLOWED_PROJECTS = {"FniSlice.Shared", "DotNative", "FniSlice.Avalonia"}
failures = []


def packages(project_dir, allowed, label):
    """Returns (direct, sdk, transitive) package names of one project; records violations."""
    lock = project_dir / "obj/project.assets.json"
    if not lock.exists():
        failures.append(f"{label}: {lock} is missing (build first)")
        return [], [], []
    data = json.loads(lock.read_text())
    direct, sdk = set(), set()
    for framework in data["project"]["frameworks"].values():
        for name, info in framework.get("dependencies", {}).items():
            (sdk if info.get("autoReferenced") else direct).add(name)
    restored = {key.split("/")[0] for key, lib in data["libraries"].items() if lib["type"] == "package"}
    for key, lib in data["libraries"].items():
        name = key.split("/")[0]
        if lib["type"] == "project" and name not in ALLOWED_PROJECTS:
            failures.append(f"{label}: project reference {name} is not allowed")
    for name in sorted(direct - set(allowed)) if allowed is not None else ():
        failures.append(f"{label}: package {name} is referenced but is not the framework")
    # Everything restored must hang off a direct or SDK reference.
    edges = {}
    for target in data["targets"].values():
        for key, lib in target.items():
            edges.setdefault(key.split("/")[0], set()).update(lib.get("dependencies", {}))
    seen, stack = set(), list(direct | sdk) + [n for n in edges if n in ALLOWED_PROJECTS]
    while stack:
        name = stack.pop()
        if name not in seen:
            seen.add(name)
            stack.extend(edges.get(name, ()))
    for name in sorted(restored - seen):
        failures.append(f"{label}: restored package {name} has no allowed parent")
    return sorted(direct), sorted(sdk), sorted(restored - direct - sdk)


def blobs(path):
    """Yields the byte contents an asset could be found in: files of a .app, entries of an .apk."""
    if path.is_dir():
        for file in path.rglob("*"):
            if file.is_file():
                yield file.read_bytes()
    else:
        with zipfile.ZipFile(path) as archive:
            for entry in archive.infolist():
                yield archive.read(entry)


def assets(path, label):
    wanted = sorted(file for file in ASSETS.rglob("*") if file.is_file() and file.name != ".DS_Store")
    if not path.exists():
        failures.append(f"{label}: {path} is missing (build first)")
        return
    contents = list(blobs(path))
    missing = []
    for file in wanted:
        data = file.read_bytes()
        if not any(data in blob for blob in contents):
            missing.append(str(file.relative_to(ASSETS)))
    total = sum(file.stat().st_size for file in wanted)
    found = len(wanted) - len(missing)
    print(f"  {label}: {found}/{len(wanted)} shared asset files present byte for byte ({total / 1e6:.1f} MB in Shared/Assets)")
    for name in missing:
        failures.append(f"{label}: asset {name} is not in the package unchanged")


shared_direct, shared_sdk, shared_rest = packages(SLICE / "Shared", [], "shared")
print(f"FniSlice.Shared: packages {shared_direct or 'none'}; sdk {shared_sdk or 'none'}")
if shared_rest:
    failures.append(f"shared: restores {shared_rest}")
for app, spec in APPS.items():
    print(f"\n{app}")
    for project in spec["projects"]:
        directory = (SLICE / project).resolve()
        framework = app == "dotnative" and directory.name == "DotNative"
        # The DotNative framework is a project here, not a package: its own references are
        # the framework's dependencies and are only listed.
        direct, sdk, rest = packages(directory, None if framework else spec["allowed"], f"{app}/{directory.name}")
        print(f"  {directory.name}: referenced {direct or 'none'}")
        print(f"    added by the SDK: {', '.join(sdk) or 'none'}")
        print(f"    transitive ({len(rest)}): {', '.join(rest) or 'none'}")
    assets(spec["app"], f"{app} iOS .app")
    assets(spec["apk"], f"{app} Android .apk")

print()
if failures:
    print("FAIL")
    for failure in failures:
        print("  " + failure)
    sys.exit(1)
print("PASS: every app references only its framework and the shared project, and ships the shared assets unchanged.")
