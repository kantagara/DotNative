"""Build small source downloads without sharing a checkout, caches or signing files."""
import pathlib
import subprocess
import sys
import tempfile
import zipfile

root = pathlib.Path(__file__).resolve().parents[1]
sample = root / "Samples/Cove"
dest = root / "web/public/cove"
version = "0.1.0-rc.7"
template = str(pathlib.Path(sys.argv[1]).resolve()) if len(sys.argv) > 1 else f"DotNative.Templates@{version}"
art = [f"Art/friend{i}.png" for i in range(5)] + ["Art/night.png", "Art/dusk.png"]


def archive(name, files):
    with zipfile.ZipFile(dest / name, "w") as package:
        for path, source in sorted(files.items()):
            item = zipfile.ZipInfo(path)
            item.create_system = 3
            item.external_attr = (0o100755 if source.name == "gradlew" or source.suffix == ".sh" else 0o100644) << 16
            package.writestr(item, source.read_bytes(), compress_type=zipfile.ZIP_DEFLATED)


with tempfile.TemporaryDirectory() as tmp:
    work = pathlib.Path(tmp)
    project = work / "Cove"
    hive = ["--debug:custom-hive", str(work / "hive")]
    subprocess.run(["dotnet", "new", "install", template, *hive], cwd=root, check=True)
    subprocess.run(["dotnet", "new", "dotnative", "-n", "Cove", "-o", str(project),
                    "--bundleId", "dev.dotnative.cove", *hive], cwd=root, check=True)
    csproj = project / "Cove.csproj"
    resources = '  <ItemGroup>\n    <EmbeddedResource Include="Art/*.png" LogicalName="Cove.Art.%(Filename)%(Extension)" />\n  </ItemGroup>\n'
    csproj.write_text(csproj.read_text().replace("</Project>", resources + "</Project>"))
    source = (sample / "App.cs").read_text()
    if f'Version="{version}"' not in csproj.read_text():
        raise SystemExit(f"Expected DotNative template {version}")
    manifest = project / "Platform/Android/app/src/main/AndroidManifest.xml"
    xml = manifest.read_text().replace("Theme.Material.Light.NoActionBar", "Theme.Material.NoActionBar")
    xml = xml.replace("<activity", '<meta-data android:name="com.dotnative.appThread" android:value="true" />\n        <activity', 1)
    manifest.write_text(xml.replace('android:exported="true"', 'android:exported="true" android:screenOrientation="portrait"', 1))
    (project / "App.cs").write_text(source)
    files = {"Cove/" + name: sample / name for name in art}
    files.update({"Cove/App.cs": project / "App.cs", "Cove/Cove.csproj": csproj,
                  "Cove/LICENSE": root / "LICENSE", "Cove/.gitignore": project / ".gitignore"})
    for path in (project / "Platform").rglob("*"):
        if path.is_file() and not path.is_symlink():
            files["Cove/" + path.relative_to(project).as_posix()] = path
    archive("Cove.zip", files)
