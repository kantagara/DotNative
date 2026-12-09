# Sourced by every CI job script. The same scripts run on GitHub-hosted runners,
# on a self-hosted runner and locally through scripts/ci-local.sh, so the job
# definitions live here and .github/workflows/ci.yml only provisions toolchains.
set -euo pipefail
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
cd "$repo"
# GitHub provides RUNNER_TEMP; locally each job gets its own scratch directory.
ci_temp="${RUNNER_TEMP:-$(mktemp -d "${TMPDIR:-/tmp}/dotnative-ci.XXXXXX")}"
export DOTNET_NOLOGO=true DOTNET_CLI_TELEMETRY_OPTOUT=true
export DOTNET_ROLL_FORWARD="${DOTNET_ROLL_FORWARD:-Major}"
step() { printf '\n==> %s\n' "$*"; }
require() {
  command -v "$1" > /dev/null || { echo "missing tool: $1 ($2)" >&2; exit 127; }
}
