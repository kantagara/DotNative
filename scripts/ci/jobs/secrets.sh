#!/usr/bin/env bash
# Secret scan of history and tracked contents (needs gitleaks on PATH).
source "$(dirname "$0")/_common.sh"
require gitleaks "brew install gitleaks"
step "Scan publication history"; bash scripts/check-publication-secrets.sh
