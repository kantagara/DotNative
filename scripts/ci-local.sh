#!/usr/bin/env bash
# Run the CI jobs on this machine instead of GitHub-hosted runners.
#
#   scripts/ci-local.sh                 jobs selected by files changed vs. the base
#   scripts/ci-local.sh core apple      only these jobs
#   scripts/ci-local.sh --all           every job this host can run
#   scripts/ci-local.sh --list          show the selection without running it
#
# Options: --base <ref> (default: merge-base with origin/main, else main),
#          --keep-going (run every selected job even after a failure),
#          --skip <job> (repeatable).
# Jobs are the same scripts .github/workflows/ci.yml runs (scripts/ci/jobs/*.sh)
# and the path filters are read from ci.yml, so local and hosted CI cannot drift.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
cd "$repo"

all_jobs=(core deny secrets fni apple ios android linux windows)
# ci.yml path-filter name -> jobs it selects
filter_jobs() {
  case "$1" in
    core) echo core ;;
    rust) echo deny ;;
    apple) echo apple ios ;;
    android) echo android ;;
    desktop) echo linux windows ;;
    fni) echo fni ;;
  esac
}

host_supports() {
  case "$1" in
    apple | ios) [[ "$(uname)" == Darwin ]] ;;
    # On macOS the Linux job runs in Docker (scripts/ci/linux.Dockerfile).
    linux) [[ "$(uname)" == Linux ]] || docker info > /dev/null 2>&1 ;;
    windows) [[ "$(uname -s)" == MINGW* || "$(uname -s)" == MSYS* ]] ;;
    *) true ;;
  esac
}

mode=changed base="" keep_going=false list=false
requested=() skipped=()
while (($#)); do
  case "$1" in
    --all) mode=all ;;
    --list) list=true ;;
    --base) base="${2:?--base needs a ref}"; shift ;;
    --keep-going) keep_going=true ;;
    --skip) skipped+=("${2:?--skip needs a job}"); shift ;;
    -h | --help) sed -n '2,14p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
    -*) echo "unknown option: $1" >&2; exit 2 ;;
    *)
      [[ " ${all_jobs[*]} " == *" $1 "* ]] || { echo "unknown job: $1 (jobs: ${all_jobs[*]})" >&2; exit 2; }
      requested+=("$1") mode=explicit ;;
  esac
  shift
done

selected=()
case "$mode" in
  explicit) selected=("${requested[@]}") ;;
  all) selected=("${all_jobs[@]}") ;;
  changed)
    if [[ -z "$base" ]]; then
      base="$(git merge-base HEAD origin/main 2> /dev/null || git merge-base HEAD main 2> /dev/null || echo HEAD)"
    fi
    # Committed changes since the base plus staged, unstaged and untracked files.
    changed="$({
      git diff --name-only "$base" HEAD
      git diff --name-only HEAD
      git ls-files --others --exclude-standard
    } | sort -u)"
    if [[ -z "$changed" ]]; then
      echo "No changes against $base; nothing to run (use --all or name jobs)."
      exit 0
    fi
    filters="$(printf '%s\n' "$changed" | python3 scripts/ci/path-filters.py .github/workflows/ci.yml)"
    for filter in $filters; do
      for job in $(filter_jobs "$filter"); do
        [[ " ${selected[*]-} " == *" $job "* ]] || selected+=("$job")
      done
    done
    # Secret scanning always runs: it is cheap and guards every push.
    [[ " ${selected[*]-} " == *" secrets "* ]] || selected+=(secrets)
    ;;
esac

runnable=() unsupported=()
for job in "${all_jobs[@]}"; do
  [[ " ${selected[*]-} " == *" $job "* ]] || continue
  [[ " ${skipped[*]-} " == *" $job "* ]] && continue
  if host_supports "$job"; then runnable+=("$job"); else unsupported+=("$job"); fi
done

echo "Base: ${base:-n/a}   jobs: ${runnable[*]-none}"
if ((${#unsupported[@]})); then
  echo "Not runnable on this host: ${unsupported[*]} (needs that OS: a self-hosted runner or a manual GitHub run)"
  [[ " ${unsupported[*]} " == *" linux "* && "$(uname)" == Darwin ]] &&
    echo "  linux runs here in Docker once the Docker daemon is running (open Docker Desktop)."
fi
$list && exit 0
((${#runnable[@]})) || exit 0

# The Linux job runs in a container on non-Linux hosts. The working tree
# (including uncommitted changes) is copied into a persistent volume so Linux
# build outputs never mix with the host's bin/obj/target directories.
run_linux_in_docker() {
  local sdk rust image=dotnative-ci-linux
  sdk="$(python3 -c 'import json;print(json.load(open("global.json"))["sdk"]["version"])')"
  rust="$(sed -n 's/^channel *= *"\(.*\)"/\1/p' rust-toolchain.toml)"
  docker build -q -t "$image:$sdk-$rust" --build-arg DOTNET_SDK_VERSION="$sdk" \
    --build-arg RUST_VERSION="$rust" -f scripts/ci/linux.Dockerfile scripts/ci > /dev/null
  docker run --rm --init -v "$repo:/src:ro" -v dotnative-ci-work:/work \
    -v dotnative-ci-cache:/cache -e CARGO_TARGET_DIR=/cache/target -e NUGET_PACKAGES=/cache/nuget \
    "$image:$sdk-$rust" bash -c '
      rsync -a --delete --exclude .git --exclude bin --exclude obj --exclude target \
        --exclude artifacts --exclude .claude --exclude node_modules /src/ /work/ &&
      bash scripts/ci/jobs/linux.sh'
}
run_job() {
  if [[ "$1" == linux && "$(uname)" != Linux ]]; then run_linux_in_docker; else bash "scripts/ci/jobs/$1.sh"; fi
}

logs="$repo/artifacts/ci-local/$(date +%Y%m%d-%H%M%S)"
mkdir -p "$logs"
results=() failed=0
for job in "${runnable[@]}"; do
  start=$SECONDS
  printf '\n━━ %s ━━ (log: %s)\n' "$job" "${logs#"$repo"/}/$job.log"
  if run_job "$job" 2>&1 | tee "$logs/$job.log"; then
    results+=("✓ $job $((SECONDS - start))s")
  else
    results+=("✗ $job $((SECONDS - start))s")
    failed=1
    $keep_going || break
  fi
done

printf '\nLocal CI summary\n'
printf '  %s\n' "${results[@]}"
((${#unsupported[@]})) && printf '  – %s (not runnable here)\n' "${unsupported[@]}"
echo "Logs: ${logs#"$repo"/}"
exit $failed
