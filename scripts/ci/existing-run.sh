#!/usr/bin/env bash
# existing-run.sh RUN_ID [DIRECTORY]: decide whether the packages of an earlier Release run may be published.
# Accepts a run of release.yml on main that packed its packages. A check that ran and failed is refused.
# A check that never ran, for example because GitHub had no machine for it, is only reported.
# Prints version=, source= and run= for the workflow output. Needs gh with access to the repository.
set -euo pipefail

run="${1:?run ID}"
directory="${2:-release}"
repository="${GITHUB_REPOSITORY:-kantagara/DotNative}"
[[ "$run" =~ ^[0-9]+$ ]] || { echo "The run ID must be a number: $run" >&2; exit 1; }

refuse() { echo "Run $run cannot be published: $1" >&2; exit 1; }

IFS=$'\t' read -r path branch event source < <(gh api "repos/$repository/actions/runs/$run" \
  --jq '[.path, .head_branch, .event, .head_sha] | @tsv')
[[ "$path" == .github/workflows/release.yml ]] || refuse "it belongs to $path"
[[ "$branch" == main && "$event" == workflow_dispatch ]] || refuse "it was not started by hand on main"

jobs="$(gh api --paginate "repos/$repository/actions/runs/$run/jobs?filter=latest&per_page=100" \
  --jq '.jobs[] | [.name, .status, .conclusion // "none", ([.steps[]? | select(.conclusion == "failure")] | length)] | @tsv')"
packed=no
unchecked=()
while IFS=$'\t' read -r name status conclusion failed_steps; do
  [[ "$name" == pack && "$conclusion" == success ]] && packed=yes
  [[ "$name" == publish || "$conclusion" == success ]] && continue
  [[ "$status" == in_progress ]] && refuse "$name is still running"
  [[ "$failed_steps" == 0 && "$conclusion" != timed_out ]] || refuse "$name ran and failed"
  unchecked+=("$name")
done <<< "$jobs"
[[ "$packed" == yes ]] || refuse "its packages were not packed"

gh run download "$run" --repo "$repository" --name release-packages --dir "$directory" >&2
versions=("$directory"/packages/DotNative.[0-9]*.nupkg)
[[ ${#versions[@]} == 1 && -f "${versions[0]}" ]] || refuse "it has no single DotNative package"
version="$(basename "${versions[0]}" .nupkg)"

for name in ${unchecked[@]+"${unchecked[@]}"}; do
  echo "::warning::Publishing without this check, which never ran: $name" >&2
done
echo "version=${version#DotNative.}"
echo "source=$source"
echo "run=$run"
