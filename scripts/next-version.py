#!/usr/bin/env python3
"""Compute the next release version from the repository's v* tags.

  python3 scripts/next-version.py --bump prerelease --pre beta   # 0.1.0-beta.1 -> 0.1.0-beta.2
  python3 scripts/next-version.py --bump minor --pre beta        # 0.1.0-beta.2 -> 0.2.0-beta.1
  python3 scripts/next-version.py --bump release                 # 0.2.0-beta.3 -> 0.2.0
  python3 scripts/next-version.py --bump patch                   # 0.2.0 -> 0.2.1

--bump prerelease continues the current prerelease line (same label: next
number; a later label such as beta -> rc: number 1); after a stable release it
starts the next patch's prerelease. major/minor/patch raise the base version
(with --pre, as its first prerelease). release drops the prerelease label.
Without any v* tag the base comes from Directory.Build.props.
"""
from __future__ import annotations

import argparse
import re
import subprocess
import sys
from pathlib import Path

SEMVER = re.compile(r'v?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?')
LABELS = ['alpha', 'beta', 'preview', 'rc']


def parse(value: str):
    match = SEMVER.fullmatch(value)
    if not match:
        return None
    base = tuple(int(part) for part in match.groups()[:3])
    pre = match.group(4)
    if pre is None:
        return base, None, None
    label, _, number = pre.partition('.')
    if label not in LABELS or not number.isdigit():
        return None
    return base, label, int(number)


def order(version):
    base, label, number = version
    # A stable version sorts after every prerelease of the same base.
    return base, (1, 0, 0) if label is None else (0, LABELS.index(label), number)


def text(version) -> str:
    (major, minor, patch), label, number = version
    core = f'{major}.{minor}.{patch}'
    return core if label is None else f'{core}-{label}.{number}'


def latest(repo: Path):
    tags = subprocess.run(['git', '-C', str(repo), 'tag', '--list', 'v*'],
                          capture_output=True, text=True, check=True).stdout.split()
    versions = [v for v in map(parse, tags) if v]
    return max(versions, key=order) if versions else None


def next_version(current, bump: str, pre: str | None):
    if pre is not None and pre not in LABELS:
        raise SystemExit(f'unknown prerelease label {pre!r} (use {", ".join(LABELS)} or none)')
    base, label, number = current
    if bump == 'release':
        if label is None:
            raise SystemExit(f'{text(current)} is already a stable release')
        return base, None, None
    if bump == 'prerelease':
        if pre is None:
            raise SystemExit('--bump prerelease needs a prerelease label')
        if label is None:
            return (base[0], base[1], base[2] + 1), pre, 1
        if pre == label:
            return base, label, number + 1
        if LABELS.index(pre) < LABELS.index(label):
            raise SystemExit(f'{pre} sorts before the current {label} prerelease of {text(current)}')
        return base, pre, 1
    major, minor, patch = base
    raised = {'major': (major + 1, 0, 0), 'minor': (major, minor + 1, 0),
              'patch': (major, minor, patch + 1)}[bump]
    return (raised, pre, 1) if pre else (raised, None, None)


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument('--bump', required=True,
                        choices=['prerelease', 'patch', 'minor', 'major', 'release'])
    parser.add_argument('--pre', default=None, help='prerelease label, or "none" for stable')
    args = parser.parse_args(argv)
    pre = None if args.pre in (None, '', 'none') else args.pre
    repo = Path(__file__).resolve().parents[1]
    current = latest(repo)
    if current is None:
        props = subprocess.run([sys.executable, str(repo / 'scripts/check-versions.py'), '--print'],
                               capture_output=True, text=True, check=True).stdout.strip()
        base = tuple(int(part) for part in SEMVER.fullmatch(props).groups()[:3])
        if args.bump == 'prerelease' and pre:
            print(text((base, pre, 1)))
            return 0
        current = (base, None, None)
    print(text(next_version(current, args.bump, pre)))
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
