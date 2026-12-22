#!/usr/bin/env bash
# Pack the plugins pinned in scripts/plugin-set.txt against this framework checkout.
#
#   bash scripts/pack-plugins.sh <feed-dir>
#
# DOTNATIVE_PLUGIN_REMOTE replaces https://github.com/kantagara with another
# prefix, for example a directory of local clones. The pinned commits still apply.
set -euo pipefail
repo="$(cd -P "$(dirname "$0")/.." && pwd -P)"
feed="$(cd "${1:?usage: pack-plugins.sh <feed-dir>}" && pwd -P)"
remote="${DOTNATIVE_PLUGIN_REMOTE:-https://github.com/kantagara}"
work="$(mktemp -d "${TMPDIR:-/tmp}/dotnative-plugins.XXXXXX")"
trap 'rm -rf "$work"' EXIT
while read -r id commit; do
  case "$id" in '' | '#'*) continue ;; esac
  git clone --quiet --no-checkout "$remote/$id" "$work/$id"
  git -C "$work/$id" checkout --quiet --detach "$commit"
  dotnet pack "$work/$id/$id.csproj" -c Release -p:DotNativeSourceRoot="$repo" -o "$feed" </dev/null
done <"$repo/scripts/plugin-set.txt"
