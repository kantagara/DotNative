#!/bin/bash
# Local equivalent of the portable core CI checks (kept for existing habits).
# scripts/ci-local.sh is the full local CI; this runs its core and feature jobs.
set -euo pipefail
exec "$(dirname "$0")/ci-local.sh" core fni "$@"
