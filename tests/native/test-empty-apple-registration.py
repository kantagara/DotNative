"""Regression: a plugin-free app must link the native runner's registrar call."""
import json
import pathlib
import subprocess
import tempfile

root = pathlib.Path(__file__).resolve().parents[2]
subprocess.run(["dotnet", "build", str(root / "tools/DotNative.NativeBuild")], check=True)
builder = root / "tools/DotNative.NativeBuild/bin/Debug/net10.0/DotNative.NativeBuild.dll"
# A macOS app without third-party plugins still registers the built-in menu.
# Link the actual channel exports, as the runner does. Only iOS calls APNs.
manifest = root / "native/core/Cargo.toml"
subprocess.run(["cargo", "build", "--locked", "--manifest-path", str(manifest)], check=True)
metadata = json.loads(subprocess.check_output([
    "cargo", "metadata", "--format-version", "1", "--no-deps", "--manifest-path", str(manifest)
]))
libs = pathlib.Path(metadata["target_directory"]) / "debug"
with tempfile.TemporaryDirectory(prefix="dotnative-empty-registration-") as directory:
    for rid, sdk, target in [
        ("osx-arm64", "macosx", "arm64-apple-macos13.0"),
        ("iossimulator-arm64", "iphonesimulator", "arm64-apple-ios16.0-simulator"),
    ]:
        output = pathlib.Path(directory) / rid
        output.mkdir()
        mobile = sdk == "iphonesimulator"
        subprocess.run(["dotnet", str(builder), str(output), rid, "16.0" if mobile else "13.0",
                        str(root / "native/plugins")], check=True)
        main = output / "main.c"
        main.write_text("""
extern void dotnative_register_plugins(void);
#ifdef CHECK_APNS
extern void dotnative_apns_registered(const unsigned char *, long);
extern void dotnative_apns_failed(const char *);
#endif
int main(void) {
    dotnative_register_plugins();
#ifdef CHECK_APNS
    dotnative_apns_registered(0, 0);
    dotnative_apns_failed(0);
#endif
    return 0;
}
""")
        executable = output / "registration-test"
        flags = ["-DCHECK_APNS"] if mobile else [str(libs / "libcore.dylib"), "-Wl,-rpath," + str(libs)]
        subprocess.run(["xcrun", "--sdk", sdk, "clang", "-target", target, str(main),
                        "@" + str(output / "plugins.link.rsp"), *flags, "-o", str(executable)], check=True)
        if not mobile:
            subprocess.run([str(executable)], check=True)
print("PASS macOS menu registration runs and iOS simulator registration links with APNs")
