#!/usr/bin/env python3
"""Print the ci.yml path-filter names matched by file paths read from stdin.

Reads the `filters: |` block of the dorny/paths-filter step in the given
workflow so scripts/ci-local.sh selects exactly the jobs GitHub would. Supports
the subset ci.yml uses: `name:` / `name: &anchor` headers, `- glob` items and
`- *anchor` references. Globs follow picomatch semantics closely enough for
`dir/**`, `*` within a segment and literal files.
"""
import re
import sys


def parse_filters(text):
    lines = text.splitlines()
    start = next(i for i, line in enumerate(lines) if re.match(r"\s*filters:\s*\|\s*$", line))
    base = None
    filters, anchors, current = {}, {}, None
    for line in lines[start + 1 :]:
        if not line.strip():
            continue
        indent = len(line) - len(line.lstrip())
        if base is None:
            base = indent
        if indent < base:
            break
        stripped = line.strip()
        header = re.match(r"([\w-]+):\s*(?:&([\w-]+))?\s*$", stripped)
        if indent == base and header:
            current = filters.setdefault(header.group(1), [])
            if header.group(2):
                anchors[header.group(2)] = current
            continue
        item = re.match(r"-\s*(.+)$", stripped)
        if item and current is not None:
            value = item.group(1).strip()
            if value.startswith("*") and value[1:] in anchors:
                current.extend(anchors[value[1:]])
            else:
                current.append(value)
    return filters


def glob_to_regex(glob):
    out, i = "", 0
    while i < len(glob):
        if glob.startswith("**", i):
            out += ".*"
            i += 2
        elif glob[i] == "*":
            out += "[^/]*"
            i += 1
        elif glob[i] == "?":
            out += "[^/]"
            i += 1
        else:
            out += re.escape(glob[i])
            i += 1
    return re.compile(out + r"\Z")


def main():
    with open(sys.argv[1], encoding="utf-8") as workflow:
        filters = parse_filters(workflow.read())
    paths = [line.strip() for line in sys.stdin if line.strip()]
    for name, globs in filters.items():
        patterns = [glob_to_regex(g) for g in globs]
        if any(p.match(path) for p in patterns for path in paths):
            print(name)


if __name__ == "__main__":
    main()
