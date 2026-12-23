#!/usr/bin/env bash
# Checks which runs existing-run.sh accepts, with a stand-in for gh. No network.
set -euo pipefail
script="$(cd "$(dirname "$0")" && pwd)/existing-run.sh"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

mkdir "$work/bin"
cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
case "$*" in
  *"/jobs?"*) printf '%b' "$JOBS" ;;
  "api "*) printf '%b\n' "$RUN_INFO" ;;
  "run download"*) mkdir -p "${@: -1}/packages" && touch "${@: -1}/packages/DotNative.1.2.3-rc.4.nupkg" "${@: -1}/packages/DotNative.App.1.2.3-rc.4.nupkg" ;;
esac
GH
chmod +x "$work/bin/gh"
export PATH="$work/bin:$PATH"

release='.github/workflows/release.yml\tmain\tworkflow_dispatch\tabc123'
packed='pack\tcompleted\tsuccess\t0\n'

expect() {
  local name="$1" wanted="$2" status=0 output
  export RUN_INFO="$3" JOBS="$4"
  output="$(bash "$script" 42 "$work/$RANDOM" 2>&1)" || status=$?
  if [[ "$output" != *"$wanted"* || ( "$wanted" == *cannot* && $status == 0 ) || ( "$wanted" != *cannot* && $status != 0 ) ]]; then
    echo "FAIL $name (exit $status): $output" >&2
    exit 1
  fi
  echo "PASS $name"
}

expect 'a complete run is accepted' 'version=1.2.3-rc.4' "$release" "$packed"
expect 'a check that got no machine is reported' 'never ran: ios' "$release" "${packed}ios\tcompleted\tcancelled\t0\n"
expect 'a check still waiting is reported' 'never ran: ios' "$release" "${packed}ios\tqueued\tnone\t0\n"
expect 'a failed check is refused' 'cannot be published: ios ran and failed' "$release" "${packed}ios\tcompleted\tfailure\t1\n"
expect 'a check that timed out is refused' 'cannot be published: ios ran and failed' "$release" "${packed}ios\tcompleted\ttimed_out\t0\n"
expect 'a running check is refused' 'cannot be published: ios is still running' "$release" "${packed}ios\tin_progress\tnone\t0\n"
expect 'a run without packages is refused' 'cannot be published: its packages were not packed' "$release" 'pack\tcompleted\tskipped\t0\n'
expect 'another workflow is refused' 'cannot be published: it belongs to' '.github/workflows/ci.yml\tmain\tworkflow_dispatch\tabc123' "$packed"
expect 'another branch is refused' 'cannot be published: it was not started' '.github/workflows/release.yml\tother\tworkflow_dispatch\tabc123' "$packed"
