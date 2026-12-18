#!/usr/bin/env bash
# Runs the FaliNamIgrac managed regressions (all feature suites plus the
# application tests) on .NET 10.
#
#   bash tools/fni/test-features.sh                 # every suite
#   bash tools/fni/test-features.sh chat 04         # only matching feature suites
#
# Extra arguments are suite name filters passed to tests/FniFeatures.Tests.
set -u
root="$(cd "$(dirname "$0")/../.." && pwd)"
logs="${FNI_TEST_LOGS:-${TMPDIR:-/tmp}/fni-evidence}"
mkdir -p "$logs"
cd "$root" || exit 1

# Plugin sources are pinned Git tags under Samples/FaliNamIgrac/.dotnative.
if [ ! -d Samples/FaliNamIgrac/.dotnative/dependencies ]; then
  dotnet run --project tools/DotNative.Cli -- restore --project Samples/FaliNamIgrac || exit 1
fi
# The localization generator is consumed as an analyzer from its bin directory.
dotnet build -v:q -nologo \
  Samples/FaliNamIgrac/.dotnative/dependencies/DotNative.Localization/src/DotNative.Localization.Generator/DotNative.Localization.Generator.csproj ||
  exit 1

failed=0
log="$logs/FniFeatures.Tests.log"
if dotnet run --project tests/FniFeatures.Tests -- "$@" > "$log" 2>&1; then
  echo "PASS FniFeatures.Tests ($(grep -c '^SUITE PASS' "$log") suites)"
else
  echo "FAIL FniFeatures.Tests ($log)"
  grep -E '^SUITE FAIL' "$log"
  failed=1
fi
if [ $# -eq 0 ]; then
  log="$logs/FaliNamIgrac.Tests.log"
  if dotnet run --project tests/FaliNamIgrac.Tests > "$log" 2>&1; then
    echo "PASS FaliNamIgrac.Tests"
  else
    echo "FAIL FaliNamIgrac.Tests ($log)"
    failed=1
  fi
fi
exit "$failed"
