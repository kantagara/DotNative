#!/usr/bin/env bash
# FunctionHits covers all managed endpoints. /api/view is currently the only one.
set -euo pipefail
cd "$(dirname "$0")"
source ./azure-target.sh
id=$(az staticwebapp show "${target[@]}" --query id -o tsv)
python3 traffic.py "$id" "$@"
