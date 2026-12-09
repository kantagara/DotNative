#!/usr/bin/env python3
"""Single DotNative package version: Directory.Build.props is the source.

Every packable project inherits VersionPrefix/VersionSuffix from the root
Directory.Build.props. A few places cannot evaluate MSBuild (the template's
NuGet reference, template-parity sample apps, the CLI plugin scaffold and the
install snippets in docs); this script keeps those copies in step.

  python3 scripts/check-versions.py            # fail on drift (CI)
  python3 scripts/check-versions.py --write    # rewrite copies after a bump
  python3 scripts/check-versions.py --print    # print the package version
  python3 scripts/check-versions.py --tag v0.1.0-preview.10   # release tag check
"""
from __future__ import annotations

import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]


def package_version() -> str:
    root = ET.parse(REPO / 'Directory.Build.props').getroot()
    prefix = root.findtext('.//VersionPrefix')
    suffix = root.findtext('.//VersionSuffix')
    if not prefix:
        raise SystemExit('Directory.Build.props: VersionPrefix is missing')
    return f'{prefix}-{suffix}' if suffix else prefix


# (file, regex whose group 1 is a copy of the package version)
COPIES = [
    ('templates/DotNative.App/AppName.csproj', r'Include="DotNative\.App"\s+Version="([^"]+)"'),
    ('Samples/Counter/Counter.csproj', r'Include="DotNative\.App"\s+Version="([^"]+)"'),
    ('Samples/WidgetSamples/WidgetSamples.csproj', r'Include="DotNative\.App"\s+Version="([^"]+)"'),
    ('tools/DotNative.Cli/PluginScaffold.cs',
     r'XAttribute\("Include", "DotNative"\),\s+new XAttribute\("Version", "([^"]+)"\)'),
    ('README.md', r'DotNative\.Cli --version (\S+)'),
    ('tools/DotNative.Cli/README.md', r'DotNative\.Cli --version (\S+)'),
    ('docs/hot-reload.md', r'DotNative\.Cli --add-source \S+ --version (\S+)'),
]

# Projects must not override the shared version.
PROJECT_ROOTS = ['src', 'packaging', 'plugins', 'tools', 'templates']


def main(argv: list[str]) -> int:
    version = package_version()
    if '--print' in argv:
        print(version)
        return 0
    if '--tag' in argv:
        tag = argv[argv.index('--tag') + 1]
        if tag != f'v{version}':
            print(f'Release tag {tag} does not match Directory.Build.props version v{version}.',
                  file=sys.stderr)
            return 1
    write = '--write' in argv
    problems: list[str] = []
    for relative, pattern in COPIES:
        path = REPO / relative
        text = path.read_text()
        matches = list(re.finditer(pattern, text))
        if not matches:
            problems.append(f'{relative}: version reference not found ({pattern})')
            continue
        for match in matches:
            if match.group(1) != version:
                problems.append(f'{relative}: {match.group(1)} != {version}')
        if write:
            text = re.sub(pattern, lambda m: m.group(0).replace(m.group(1), version), text)
            path.write_text(text)
    for root in PROJECT_ROOTS:
        for project in sorted((REPO / root).rglob('*.csproj')):
            if any(part in ('bin', 'obj', '.dotnative') for part in project.parts):
                continue
            if re.search(r'<(Version|PackageVersion|VersionPrefix|VersionSuffix)>', project.read_text()):
                problems.append(f'{project.relative_to(REPO)}: sets its own version; '
                                'inherit Directory.Build.props instead')
    if problems and not write:
        print('Version drift from Directory.Build.props (' + version + '):', file=sys.stderr)
        for problem in problems:
            print('  ' + problem, file=sys.stderr)
        print('Run: python3 scripts/check-versions.py --write', file=sys.stderr)
        return 1
    print(f'PASS package version {version} is consistent')
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
