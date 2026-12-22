"""Check the local artifacts from a successful repository CLI run."""
from pathlib import Path
import argparse
import plistlib
import subprocess
import zipfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("target", choices=["mac", "iphone", "simulator", "android", "linux"])
target = parser.parse_args().target
root = Path(__file__).resolve().parents[2] / "artifacts/bindings-integration"
if target == "android":
    apk = root / "plugins/android/SharedCoreDemo/Android/app/build/outputs/apk/debug/app-debug.apk"
    with zipfile.ZipFile(apk) as package:
        assert package.read("lib/arm64-v8a/libSharedCoreDemo.so").startswith(b"\x7fELF")
        assert "AndroidManifest.xml" in package.namelist()
elif target == "linux":
    app = root / "desktop/linux/SharedCoreDemo/nativeaot/SharedCoreDemo"
    for name in ("SharedCoreDemo", "libcove.so"):
        with (app / name).open("rb") as file:
            assert file.read(4) == b"\x7fELF"
else:
    platform = "macos" if target == "mac" else "ios"
    rid = dict(mac="osx-arm64", iphone="ios-arm64", simulator="iossimulator-arm64")[target]
    bundle = root / f"build/{platform}/SharedCoreDemo/bin/Release/net10.0-{platform}/{rid}/SharedCoreDemo.app"
    subprocess.run(["codesign", "--verify", "--deep", str(bundle)], check=True)
    contents = bundle / "Contents" if target == "mac" else bundle
    info = plistlib.loads((contents / "Info.plist").read_bytes())
    assert info["CFBundleIdentifier"] == "dev.dotnative.cove"
    assert info["CFBundleExecutable"] == "SharedCoreDemo"
    assert (bundle / "embedded.mobileprovision").exists() == (target == "iphone")
    if platform == "ios":
        assert info["DTPlatformName"] == ("iphoneos" if target == "iphone" else "iphonesimulator")
print("PASS Cove package", target)
