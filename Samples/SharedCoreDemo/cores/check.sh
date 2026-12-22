#!/usr/bin/env bash
# Same C consumer and same NativeAOT executable for all three shared libraries.
set -euo pipefail
cd "$(dirname "$0")/.."
unset COVE_SERVER COVE_KEY COVE_WORKLOAD COVE_CORE
out="$PWD/target/core-check"
mkdir -p "$out"/{rust,go,cpp}
dotnet publish benchmarks/Interop.csproj -c Release -r osx-arm64 -o "$out/rust"
for lang in go cpp; do
  cp "$out/rust/Interop" "$out/$lang/"
done
(cd cores/go && CGO_ENABLED=1 go build -trimpath -buildmode=c-shared -o "$out/go/libcove.dylib" .)
bash cores/build.sh cpp "$out/cpp"
clang++ -dynamiclib "$out/cpp/core.o" -o "$out/cpp/libcove.dylib"
for lang in rust go cpp; do
  echo "Testing $lang"
  dir="$out/$lang"
  clang -std=c11 -Wall -Wextra -Werror benchmarks/abi.c -L"$dir" -lcove -Wl,-rpath,"$dir" -o "$dir/abi"
  (cd "$dir" && ./abi)
  (cd "$dir" && ./Interop --local-stream)
done

# Replace the library beside a copy of the same NativeAOT consumer. A call
# into either worker would abort the process rather than pass the test.
mkdir -p "$out/incompatible"
cp "$out/rust/Interop" "$out/incompatible/"
for mode in newer legacy; do
  flags=(-DLEGACY=0)
  expected="found 4294967295"
  if [[ $mode == legacy ]]; then
    flags=(-DLEGACY=1)
    expected="no version export"
  fi
  clang -dynamiclib -std=c11 -Wall -Wextra -Werror "${flags[@]}" \
    benchmarks/incompatible.c -o "$out/incompatible/libcove.dylib"
  (cd "$out/incompatible" && ./Interop --reject-abi "$expected")
done

# Inject faults only into test processes. Production exports have no switches.
cargo test --locked --release -p cove ffi::tests
(cd cores/go && go test ./...)
clang++ -std=c++17 -Wall -Wextra -Werror benchmarks/faults.cpp "$out/cpp/core.o" -o "$out/cpp/faults"
"$out/cpp/faults"
echo "PASS C++ start, command and snapshot allocation failures"
