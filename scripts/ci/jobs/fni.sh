#!/usr/bin/env bash
# FaliNamIgrac feature suites and application tests (net10.0, net9.0).
source "$(dirname "$0")/_common.sh"
export FNI_TEST_LOGS="${FNI_TEST_LOGS:-$ci_temp/fni-evidence}"
step "FaliNamIgrac feature suites"; bash tools/fni/test-features.sh
