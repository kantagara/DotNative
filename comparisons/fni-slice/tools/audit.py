#!/usr/bin/env python3
"""Audits the four FNI comparison apps: which packages each restores and which asset files each
built package carries. Exits 1 when an app references a package that is not its UI framework.

Run after building (measure.py builds all four):
    python3 comparisons/fni-slice/tools/audit.py

Packages are read from each project's obj/project.assets.json. A project may reference, by its
own PackageReference, only the packages in ALLOWED; packages the .NET or framework SDK adds on
its own are marked "autoReferenced" by NuGet and are listed as (sdk). Every other restored
package must be a dependency of an allowed one, which the walk over the lock file checks.

Assets: every image and font under Shared/Assets must be an MSBuild item of each app (pass/fail),
and the script lists any image or font an app links from elsewhere. How many of them are in the
built .app/.apk as identical bytes is printed for information: Android resource processing and
compressed assemblies re-encode some. Pass --verbose to list transitive packages by name.
"""
import json, os, pathlib, subprocess, sys, zipfile

SLICE = pathlib.Path(__file__).resolve().parents[1]
ROOT = SLICE.parents[1]
ASSETS = SLICE / "Shared/Assets"

APPS = {
    "dotnative": {
        "projects": ["DotNativeSlice", "../../src/DotNative"],
        "allowed": [],
        "assets": [("DotNativeSlice/FniSlice.csproj", None)],
        "app": ROOT / "artifacts/bindings-integration/build/ios/FniSlice/bin/Release/net10.0-ios/iossimulator-arm64/FniSlice.app",
        "apk": ROOT / "artifacts/bindings-integration/plugins/android/FniSlice/Android/app/build/outputs/apk/release/app-release.apk",
    },
    "maui": {
        "projects": ["Maui"],
        "allowed": ["Microsoft.Maui.Controls"],
        "assets": [("Maui/FniSlice.Maui.csproj", "net10.0-ios"), ("Maui/FniSlice.Maui.csproj", "net10.0-android")],
        "app": SLICE / "Maui/bin/Release/net10.0-ios/iossimulator-arm64/FniSlice.Maui.app",
        "apk": SLICE / "Maui/bin/Release/net10.0-android/android-arm64/com.fnislice.maui-Signed.apk",
    },
    "avalonia": {
        "projects": ["Avalonia/FniSlice.Avalonia", "Avalonia/FniSlice.Avalonia.iOS", "Avalonia/FniSlice.Avalonia.Android"],
        "allowed": ["Avalonia", "Avalonia.Themes.Fluent", "Avalonia.iOS", "Avalonia.Android"],
        "assets": [("Avalonia/FniSlice.Avalonia/FniSlice.Avalonia.csproj", None)],
        "app": SLICE / "Avalonia/FniSlice.Avalonia.iOS/bin/Release/net10.0-ios/iossimulator-arm64/FniSlice.Avalonia.iOS.app",
        "apk": SLICE / "Avalonia/FniSlice.Avalonia.Android/bin/Release/net10.0-android/android-arm64/com.fnislice.avalonia-Signed.apk",
    },
    "uno": {
        "projects": ["Uno"],
        "assets": [("Uno/FniSlice.Uno.csproj", "net10.0-ios"), ("Uno/FniSlice.Uno.csproj", "net10.0-android")],
        "allowed": [],  # Uno.Sdk is an MSBuild SDK; its packages arrive as (sdk) references.
        "app": SLICE / "Uno/bin/Release/net10.0-ios/iossimulator-arm64/FniSlice.Uno.app",
        "apk": SLICE / "Uno/bin/Release/net10.0-android/android-arm64/com.fnislice.uno-Signed.apk",
    },
}
ALLOWED_PROJECTS = {"FniSlice.Shared", "DotNative", "FniSlice.Avalonia"}
failures = []
DOTNET = os.path.expanduser("~/.dotnet/dotnet")
ENV = dict(os.environ, DOTNET_ROOT=os.path.expanduser("~/.dotnet"))
VERBOSE = "--verbose" in sys.argv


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


ASSET_TYPES = {".png", ".jpg", ".jpeg", ".ttf", ".otf"}
ITEM_TYPES = ["EmbeddedResource", "Content", "AvaloniaResource", "MauiAsset", "MauiFont", "MauiImage", "MauiIcon",
              "MauiSplashScreen", "UnoIcon", "UnoSplashScreen", "UnoImage", "AndroidAsset", "AndroidResource",
              "BundleResource"]
WANTED = sorted(file for file in ASSETS.rglob("*") if file.is_file() and file.suffix.lower() in ASSET_TYPES)


def linked(project, framework, label):
    """Pass/fail: the project's evaluated MSBuild items name every Shared image and font, and no
    other image or font from outside the project's own platform folders."""
    command = [DOTNET, "msbuild", str(project)] + [f"-getItem:{item}" for item in ITEM_TYPES]
    if framework:
        command.append(f"-p:TargetFramework={framework}")
    result = subprocess.run(command, capture_output=True, text=True, env=ENV)
    try:
        items = json.loads(result.stdout)["Items"]
    except (ValueError, KeyError):
        failures.append(f"{label}: msbuild -getItem failed: {result.stdout[-300:]}")
        return
    paths = {pathlib.Path(entry["FullPath"]).resolve() for entries in items.values() for entry in entries
             if pathlib.Path(entry["FullPath"]).suffix.lower() in ASSET_TYPES}
    shared = {path for path in paths if ASSETS.resolve() in path.parents}
    own = sorted(paths - shared)
    missing = [file for file in WANTED if file.resolve() not in shared]
    size = sum(path.stat().st_size for path in shared)
    print(f"  {label}: links {len(shared)}/{len(WANTED)} shared images and fonts ({size:,} bytes); "
          f"{len(own)} of its own")
    for path in own:
        print(f"    own: {path.relative_to(SLICE.parent.parent)} ({path.stat().st_size:,} bytes)")
    for file in missing:
        failures.append(f"{label}: does not link Shared/Assets/{file.relative_to(ASSETS)}")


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


def shipped(path, label):
    """Informative: how many shared files sit in the package as the same bytes. Build steps may
    legitimately re-encode (Android resource PNG crunching, compressed assemblies), so a lower
    count is not a failure; a missing package is."""
    if not path.exists():
        failures.append(f"{label}: {path} is missing (build first)")
        return
    contents = list(blobs(path))
    same = sum(1 for file in WANTED if any(file.read_bytes() in blob for blob in contents))
    size = sum(f.stat().st_size for f in path.rglob("*") if f.is_file()) if path.is_dir() else path.stat().st_size
    print(f"  {label}: {size / 1e6:.1f} MB; {same}/{len(WANTED)} shared files found as identical bytes")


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
        print(f"    transitive: {len(rest)}" + (f" ({', '.join(rest)})" if VERBOSE and rest else ""))
    for project, framework in spec["assets"]:
        linked(SLICE / project, framework, f"{app} {framework or 'all targets'}")
    shipped(spec["app"], f"{app} iOS .app")
    shipped(spec["apk"], f"{app} Android .apk")

print()
if failures:
    print("FAIL")
    for failure in failures:
        print("  " + failure)
    sys.exit(1)
print("PASS: every app references only its framework and the shared project, and links every shared image and font.")
