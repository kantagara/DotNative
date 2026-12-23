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
  python3 scripts/check-versions.py --set 0.1.0-beta.2 # set the version and copies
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
template_projects = [
    'templates/DotNative.App/AppName.csproj',
    'Samples/Counter/Counter.csproj',
    'Samples/WidgetSamples/WidgetSamples.csproj',
]
COPIES = [
    (project, pattern)
    for project in template_projects
    for pattern in (
        r'Include="DotNative(?:\.App)?"\s+Version="([^"]+)"',
        r'DotNative\.Cli@([^<]+)',
    )
] + [
    (readme, r'DotNative\.Cli@(\S+)')
    for readme in ['templates/DotNative.App/README.md'] + [
        f'{Path(project).parent.as_posix()}/Platform/{platform}/README.md'
        for project in template_projects for platform in ('Linux', 'Windows')
    ]
] + [
    ('tools/DotNative.Cli/PluginScaffold.cs',
     r'XAttribute\("Include", "DotNative"\),\s+new XAttribute\("Version", "([^"]+)"\)'),
    ('web/public/index.html', r'<meta name="release" content="([^"]+)"'),
] + [
    (path, r'DotNative\.Templates@([^<\s]+)')
    for guide in ('csharp-cross-platform-desktop', 'csharp-native-mobile-apps')
    for path in (f'web/guides/{guide}.html', f'web/public/{guide}/index.html')
] + [
    ('README.md', r'DotNative\.Templates@(\S+)'),
    ('README.md', r'\[(\S+) on NuGet\]'),
    ('README.md', r'nuget\.org/packages/DotNative/([^)]+)\)'),
    ('docs/getting-started.md', r'DotNative\.Templates@(\S+)'),
    ('docs/getting-started.md', r'git clone --branch v(\S+)'),
    ('mintlify/index.mdx', r'DotNative `([^`]+)`'),
    ('mintlify/index.mdx', r'tree/v([^)]+)'),
    ('mintlify/quickstart.mdx', r'DotNative\.Cli --version (\S+)'),
    ('mintlify/quickstart.mdx', r'DotNative\.Templates@(\S+)'),
    ('Samples/Tempo/README.md', r'DotNative\.Templates@(\S+)'),
    ('tools/DotNative.Cli/README.md', r'DotNative\.Cli --version (\S+)'),
    ('docs/hot-reload.md', r'DotNative\.Cli --add-source \S+ --version (\S+)'),
    ('mintlify/hot-reload.mdx', r'DotNative\.Cli --add-source \S+ --version (\S+)'),
]

# Projects must not override the shared version.
PROJECT_ROOTS = ['src', 'packaging', 'plugins', 'tools', 'templates']


def set_version(version: str) -> None:
    match = re.fullmatch(r'(\d+\.\d+\.\d+)(?:-([0-9A-Za-z.-]+))?', version)
    if not match:
        raise SystemExit(f'not a SemVer version: {version}')
    path = REPO / 'Directory.Build.props'
    text = path.read_text()
    text, prefixes = re.subn(r'<VersionPrefix>[^<]*</VersionPrefix>',
                             f'<VersionPrefix>{match.group(1)}</VersionPrefix>', text)
    text, suffixes = re.subn(r'(<VersionSuffix[^>]*>)[^<]*(</VersionSuffix>)',
                             lambda m: m.group(1) + (match.group(2) or '') + m.group(2), text)
    if prefixes != 1 or suffixes != 1:
        raise SystemExit('Directory.Build.props: expected one VersionPrefix and one VersionSuffix')
    path.write_text(text)


def main(argv: list[str]) -> int:
    if '--set' in argv:
        set_version(argv[argv.index('--set') + 1])
        argv = [*argv, '--write']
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
