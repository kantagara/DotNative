"""Verify the NuGet file layout that dotnet new and MSBuild actually consume."""
from pathlib import Path
import importlib.util
import os
import xml.etree.ElementTree as ET
import zipfile

repo = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location('check_versions', repo / 'scripts/check-versions.py')
_versions = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_versions)
version = _versions.package_version()
feed = Path(os.environ.get('DOTNATIVE_PACKAGE_FEED', repo / 'bin/packages'))
expected = {
    'DotNative': {
        'lib/net10.0/DotNative.dll', 'README.md',
        'analyzers/dotnet/cs/DotNative.Contracts.Generator.dll', 'buildTransitive/DotNative.targets',
    },
    'DotNative.Native.iOS': {
        'buildTransitive/DotNative.Native.iOS.targets',
        'runtimes/ios-arm64/native/libcore.a',
        'runtimes/iossimulator-arm64/native/libcore.a', 'README.md',
    },
    'DotNative.Native.Mac': {'README.md', 'buildTransitive/DotNative.Native.Mac.targets', 'runtimes/osx-arm64/native/libcore.a'},
    'DotNative.Native.Android': {'README.md', 'buildTransitive/DotNative.Native.Android.targets', 'runtimes/linux-bionic-arm64/native/libcore.a', 'runtimes/linux-bionic-arm/native/libcore.a'},
    'DotNative.DeviceInfo': {'lib/net10.0/DotNative.DeviceInfo.dll', 'native/ios/device_info.m', 'buildTransitive/DotNative.DeviceInfo.targets', 'README.md'},
    'DotNative.Essentials': {'README.md'},
    'DotNative.App': {
        'buildTransitive/DotNative.App.targets', 'tools/AppEntry.cs', 'README.md',
        'tools/AndroidRunner/NativeHost.java',
        'tools/NativeBuild/DotNative.NativeBuild.dll',
        'tools/NativeBuild/DotNative.NativeBuild.runtimeconfig.json',
    },
    'DotNative.FilePicker': {
        'lib/net10.0/DotNative.FilePicker.dll', 'buildTransitive/DotNative.FilePicker.targets',
        'dotnative/plugin.json', 'dotnative/contracts.lock', 'README.md',
        'Platform/iOS/DotNative.FilePicker.Contracts.g.swift', 'Platform/Mac/DotNative.FilePicker.Contracts.g.swift',
        'Platform/Android/DotNative.FilePicker.Contracts.g.kt', 'Platform/Linux/DotNative.FilePicker.Contracts.g.hpp',
        'Platform/Windows/DotNative.FilePicker.Contracts.g.hpp',
    },
    'DotNative.Cli': {'tools/net10.0/any/DotNative.Cli.dll', 'tools/net10.0/any/DotnetToolSettings.xml'},
    'DotNative.Templates': {
        'content/DotNative.App/.template.config/template.json',
        'content/DotNative.App/AppName.csproj',
        'content/DotNative.App/App.cs',
        'content/DotNative.App/Platform/Mac/run.sh',
        'content/DotNative.App/Platform/Windows/run.cmd',
        'content/DotNative.App/Platform/iOS/Runner.xcodeproj/project.pbxproj',
        'content/DotNative.App/Platform/iOS/run.sh', 'README.md',
    },
}
bundled = {
    'DotNative.App': {
        'DotNative', 'DotNative.Essentials', 'DotNative.Native.Mac',
        'DotNative.Native.Android', 'DotNative.Native.iOS',
    },
    'DotNative.Essentials': {'DotNative.DeviceInfo'},
    'DotNative.FilePicker': {'DotNative'},
}
for name, required in expected.items():
    with zipfile.ZipFile(feed / f'{name}.{version}.nupkg') as package:
        files = set(package.namelist())
        assert required <= files, f'{name}: missing {required - files}'
        if name == 'DotNative.Cli':
            sdk = 'tools/net10.0/any/sdk/'
            for app in ('Samples/Counter', 'Samples/WidgetSamples', 'templates/DotNative.App'):
                assert sdk + app + '/Platform/Android/gradlew' in files, app
            manifests = repo / 'artifacts/renderer-manifest'
            for digest in manifests.glob('*/*.sha256'):
                path = sdk + 'renderers/' + digest.relative_to(manifests).as_posix()
                assert package.read(path) == digest.read_bytes(), path
        if name == 'DotNative.Templates':
            assert 'content/DotNative.App/Program.cs' not in files, 'Starter must use App.cs only'
        assert not any(any(f'/{part}/' in p for part in ('bin', 'obj', 'artifacts', 'xcuserdata', '.gradle')) for p in files)
        if name in bundled:
            nuspec = ET.fromstring(package.read(name + '.nuspec'))
            deps = {d.attrib['id']: d.attrib.get('version') for d in nuspec.iter()
                    if d.tag.endswith('dependency')}
            for dep in sorted(bundled[name]):
                assert deps.get(dep) == version, (
                    f'{name} needs {dep} {version}, found {deps.get(dep, "no reference")}'
                )
        if name == 'DotNative.Templates':
            assert not any(p.startswith('lib/') for p in files)
            assert sum(p.endswith('.csproj') for p in files) == 1
            assert not any(p.endswith('.sln') or p.endswith('Bootstrap.cs') for p in files)
            assert sum(p.endswith('/.template.config/template.json') for p in files) == 1
    print(f'PASS {name}: package structure')
