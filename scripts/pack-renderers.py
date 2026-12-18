"""Pack target-specific CLI downloads and bind their contents to this SDK."""
import hashlib
import pathlib
import subprocess
import sys
import zipfile

root = pathlib.Path(__file__).resolve().parents[1]
feed = pathlib.Path(sys.argv[1]).resolve()
feed.mkdir(parents=True, exist_ok=True)
version = subprocess.check_output(
    [sys.executable, 'scripts/check-versions.py', '--print'], cwd=root, text=True
).strip()
targets = {
    'aarch64-apple-darwin', 'aarch64-apple-ios', 'aarch64-apple-ios-sim',
    'aarch64-linux-android', 'aarch64-unknown-linux-gnu', 'x86_64-unknown-linux-gnu',
    'x86_64-pc-windows-msvc', 'aarch64-pc-windows-msvc',
}
for target in sorted(sys.argv[2:] or targets):
    if target not in targets:
        raise SystemExit(f'Unknown renderer target {target}')
    if target.endswith('windows-msvc'):
        files = ['dotnative-desktop.exe', 'core.dll']
    elif target.endswith('linux-gnu'):
        files = ['dotnative-desktop', 'libcore.so']
    else:
        files = ['native.a', 'dev-host.a', 'managed-host.a', 'skia.a']
        if target.endswith('android'):
            files = ['native.a', 'dev-host.so', 'libcore.so', 'libdotnative_skia_layout.so']
    source = root / 'artifacts/renderers' / target
    if set(source.iterdir()) != {source / name for name in files}:
        raise SystemExit(f'Expected exactly {files} in {source}')
    subprocess.run([
        'dotnet', 'pack', 'packaging/DotNative.Runtime', '-c', 'Release',
        '-p:NativeTarget=' + target, '-o', str(feed)
    ], cwd=root, check=True)
    manifest = root / 'artifacts/renderer-manifest' / target
    manifest.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(feed / f'DotNative.Runtime.{target}.{version}.nupkg') as package:
        for name in files:
            data = package.read('native/' + name)
            if not data or data != (source / name).read_bytes():
                raise SystemExit(f'Invalid renderer {target}/{name}')
            (manifest / (name + '.sha256')).write_text(hashlib.sha256(data).hexdigest() + '\n')
