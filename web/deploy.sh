#!/usr/bin/env bash
# Deploy the static site and its managed counter to an existing Free Static Web App.
set -euo pipefail
cd "$(dirname "$0")"
source ./azure-target.sh
python3 ../scripts/check-versions.py
python3 build_guides.py --check
python3 package-cove.py ${1+"$@"}
tier="$(az staticwebapp show "${target[@]}" --query sku.name -o tsv)"
if [[ "$tier" != Free ]]; then
  echo "Expected Free tier, found $tier" >&2
  exit 1
fi
command -v swa >/dev/null || { echo 'Install @azure/static-web-apps-cli first.' >&2; exit 1; }
set +x
token="$(az staticwebapp secrets list "${target[@]}" --query properties.apiKey -o tsv)"
[[ -n "$token" ]]
SWA_CLI_DEPLOYMENT_TOKEN="$token" swa deploy ./public --api-location ./api --api-language node --api-version 22 --env production
