#!/usr/bin/env bash
# Run with bash tests/InteropGenerator/run.sh on macOS or Linux.
set -euo pipefail
cd "$(dirname "$0")/../.."
src=tests/InteropGenerator
mkdir -p "$src/obj"
work=$(mktemp -d "$PWD/$src/obj/interop test.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
case "$(uname -s)" in
    Darwin) flags=(-dynamiclib); extension=dylib ;;
    Linux) flags=(-shared -fPIC); extension=so ;;
    *) echo "Requires macOS or Linux" >&2; exit 1 ;;
esac

cp "$src"/{fixture.h,Program.cs} "$work/"
cp "$src/Consumer.csproj.in" "$work/Consumer.csproj"
dotnet build tools/DotNative.Cli -c Release
binding() {
    dotnet run --no-build --project tools/DotNative.Cli -c Release -- core "$@" \
        --header "$work/fixture.h" --library fixture --namespace Fixture.Generated \
        --class Bindings
}
generate() {
    binding generate --output "$work/Bindings.g.cs" "$@"
}

generate
generate --check
binding inspect >"$work/original"
cmp "$work/original" "$work/Bindings.g.cs"
printf '\nuint32_t more(void);\n' >>"$work/fixture.h"
if generate --check 2>"$work/stale.log"; then
    echo "Stale bindings passed --check" >&2
    exit 1
fi
grep -q stale "$work/stale.log"
cmp "$work/original" "$work/Bindings.g.cs"
printf '\nvoid unsupported(int32_t first, ...);\n' >>"$work/fixture.h"
if generate 2>"$work/unsupported.log"; then
    echo "Generator accepted a variadic function" >&2
    exit 1
fi
grep -qi unsupported "$work/unsupported.log"
cmp "$work/original" "$work/Bindings.g.cs"
cp "$src/fixture.h" "$work/"
generate
cmp "$work/original" "$work/Bindings.g.cs"
echo "PASS deterministic output, stale detection and unsupported declaration rejection"

# Compile only the automatic projection, including a second header in the same build.
mv "$work/Bindings.g.cs" "$work/manual"
cp "$work/fixture.h" "$work/second.h"
dotnet publish "$work/Consumer.csproj" -c Release --use-current-runtime -o "$work/out" \
    -p:InteropTargets="$PWD/eng/DotNative.Interop.targets" \
    -p:DotNativeCoreCli="$PWD/tools/DotNative.Cli/bin/Release/net10.0/DotNative.Cli.dll"
cmp "$work/manual" "$(find "$work/obj" -name Fixture.Generated.Bindings.g.cs)"
test -f "$(find "$work/obj" -name Fixture.Other.OtherBindings.g.cs)"
sed 's/Fixture.Other/Fixture.Generated/g; s/OtherBindings/Bindings/g' "$src/Consumer.csproj.in" > "$work/Duplicate.csproj"
if dotnet msbuild "$work/Duplicate.csproj" -t:DotNativeGenerateCoreBindings \
    -p:InteropTargets="$PWD/eng/DotNative.Interop.targets" >"$work/duplicate.log" 2>&1; then
    echo "Two headers silently targeted the same managed class" >&2
    exit 1
fi
grep -q "unique namespace" "$work/duplicate.log"
clang -std=c11 -Wall -Wextra -Werror "${flags[@]}" "$src/fixture.c" -o "$work/out/libfixture.$extension"
"$work/out/Consumer"
