"""Verify a built Skia .app or signed .aab; never uploads or changes signing assets."""
import pathlib
import plistlib
import struct
import subprocess
import sys
import zipfile

package = pathlib.Path(sys.argv[1]).resolve()
if package.suffix == '.aab':
    subprocess.run(['jarsigner', '-verify', str(package)], check=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    count = 0
    with zipfile.ZipFile(package) as archive:
        names = archive.namelist()
        assert any(n.startswith('META-INF/') and n.endswith(('.RSA', '.EC', '.DSA')) for n in names), 'Missing AAB signature'
        for name in names:
            if not name.endswith('.so'):
                continue
            data = archive.read(name)
            assert data[:6] == b'\x7fELF\x02\x01', 'Expected little-endian ELF64: ' + name
            offset = struct.unpack_from('<Q', data, 32)[0]
            size, entries = struct.unpack_from('<HH', data, 54)
            for index in range(entries):
                entry = offset + size * index
                if struct.unpack_from('<I', data, entry)[0] != 1:
                    continue
                file_offset, virtual = struct.unpack_from('<QQ', data, entry + 8)
                alignment = struct.unpack_from('<Q', data, entry + 48)[0]
                assert alignment >= 16384 and file_offset % 16384 == virtual % 16384, '16 KB alignment: ' + name
            count += 1
        assert count > 0 and any(n.endswith('/libdotnative_skia_layout.so') for n in names), 'Missing Skia layout library'
    print(f'PASS signed AAB; {count} native libraries have 16 KB load-segment alignment')
elif package.suffix == '.app':
    subprocess.run(['codesign', '--verify', '--deep', '--strict', str(package)], check=True)
    with (package / 'Info.plist').open('rb') as stream:
        executable = plistlib.load(stream)['CFBundleExecutable']
    symbols = subprocess.check_output(['xcrun', 'nm', '-g', str(package / executable)], text=True)
    for name in ['dn_skia_abi_version', 'dn_skia_node_size', 'dn_skia_create', 'dn_skia_flush', 'dn_skia_visit', 'dn_skia_error', 'dn_skia_destroy', 'flush_commands', 'dotnative_flush', 'dotnative_last_error', 'dotnative_send_plugin', 'dotnative_poll_plugin']:
        assert any(line.endswith(' _' + name) for line in symbols.splitlines()), 'Stripped runtime symbol: ' + name
    print('PASS signed Apple bundle and retained Skia/plugin runtime exports')
else:
    raise SystemExit('Pass a Skia .app directory or signed .aab file')
