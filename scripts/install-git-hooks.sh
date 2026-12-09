#!/usr/bin/env bash
# Install a pre-push hook that runs the local CI for the changes being pushed.
# Skip it once with `git push --no-verify`; set DOTNATIVE_PREPUSH_SKIP=ios,android
# to leave slow jobs out (default), or DOTNATIVE_PREPUSH_SKIP= to run them all.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
hooks="$(git -C "$repo" rev-parse --git-path hooks)"
mkdir -p "$hooks"
cat > "$hooks/pre-push" <<'HOOK'
#!/usr/bin/env bash
set -euo pipefail
repo="$(git rev-parse --show-toplevel)"
skip="${DOTNATIVE_PREPUSH_SKIP-ios,android}"
args=(--keep-going)
for job in ${skip//,/ }; do args+=(--skip "$job"); done
# Compare against what the remote already has for this branch, else main.
while read -r _ local_sha _ remote_sha; do
  [[ "$local_sha" =~ ^0+$ ]] && continue
  if [[ -n "$remote_sha" && ! "$remote_sha" =~ ^0+$ ]] && git cat-file -e "$remote_sha" 2> /dev/null; then
    base="$remote_sha"
  else
    base="$(git merge-base "$local_sha" origin/main 2> /dev/null || git merge-base "$local_sha" main)"
  fi
  "$repo/scripts/ci-local.sh" --base "$base" "${args[@]}"
done
HOOK
chmod +x "$hooks/pre-push"
echo "Installed $hooks/pre-push (skip once with: git push --no-verify)"
