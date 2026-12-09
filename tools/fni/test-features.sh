#!/usr/bin/env bash
# Runs the FaliNamIgrac managed regressions (all feature suites plus the
# application tests) on .NET 10 and .NET 9.
#
#   bash tools/fni/test-features.sh                 # every suite, both runtimes
#   FNI_FRAMEWORKS=net10.0 bash tools/fni/test-features.sh chat 04
#
# Extra arguments are suite name filters passed to tests/FniFeatures.Tests.
set -u
root="$(cd "$(dirname "$0")/../.." && pwd)"
logs="${FNI_TEST_LOGS:-${TMPDIR:-/tmp}/fni-evidence}"
frameworks="${FNI_FRAMEWORKS:-net10.0 net9.0}"
mkdir -p "$logs"
cd "$root" || exit 1
export DOTNET_ROLL_FORWARD="${DOTNET_ROLL_FORWARD:-Major}"

# Plugin sources are pinned Git tags under Samples/FaliNamIgrac/.dotnative.
if [ ! -d Samples/FaliNamIgrac/.dotnative/dependencies ]; then
  dotnet run --project tools/DotNative.Cli -- restore --project Samples/FaliNamIgrac || exit 1
fi
# The localization generator is consumed as an analyzer from its bin directory.
dotnet build -v:q -nologo \
  Samples/FaliNamIgrac/.dotnative/dependencies/DotNative.Localization/src/DotNative.Localization.Generator/DotNative.Localization.Generator.csproj ||
  exit 1

failed=0
for framework in $frameworks; do
  log="$logs/FniFeatures.Tests-$framework.log"
  if dotnet run --project tests/FniFeatures.Tests -p:FniTargetFramework="$framework" -- "$@" > "$log" 2>&1; then
    echo "PASS FniFeatures.Tests $framework ($(grep -c '^SUITE PASS' "$log") suites)"
  else
    echo "FAIL FniFeatures.Tests $framework ($log)"
    grep -E '^SUITE FAIL' "$log"
    failed=1
  fi
  if [ $# -gt 0 ]; then
    continue
  fi
  log="$logs/FaliNamIgrac.Tests-$framework.log"
  if dotnet run --project tests/FaliNamIgrac.Tests -f "$framework" > "$log" 2>&1; then
    echo "PASS FaliNamIgrac.Tests $framework"
  else
    echo "FAIL FaliNamIgrac.Tests $framework ($log)"
    failed=1
  fi
done
exit "$failed"
