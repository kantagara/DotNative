#!/usr/bin/env bash
# AppKit runtime, Swift plugin codec, Apple dependency staging and native smokes.
source "$(dirname "$0")/_common.sh"
[[ "$(uname)" == Darwin ]] || { echo "apple job requires macOS" >&2; exit 2; }
step "Extract font collection faces"
dotnet run --project tests/DotNative.Tests -c Release -- --export-font-collections "$ci_temp/font-collections"
step "Measure extracted faces with AppKit"
DOTNATIVE_FONT_COLLECTION_FIXTURES="$ci_temp/font-collections" \
  cargo test --locked --manifest-path native/core/Cargo.toml --features dev-host asset_family_and_variation_change_native_glyph_metrics
step "Swift plugin codec and native service"
clang -c tests/native/plugins/swift-sdk-stubs.c -o "$ci_temp/plugin-stubs.o"
swiftc -parse-as-library native/plugins/apple/PluginChannels.swift tests/native/plugins/swift-sdk-test.swift "$ci_temp/plugin-stubs.o" -o "$ci_temp/plugin-swift-test"
"$ci_temp/plugin-swift-test"
step "AppKit window settings and checked menu updates"
bash tests/native/desktop-menus/run.sh
step "AppKit filtered open and Save As"
swiftc -parse-as-library native/plugins/apple/{PluginChannels,EventChannels,TypedChannels}.swift \
  plugins/DotNative.FilePicker/Platform/Mac/*.swift tests/native/plugins/mac-file-picker.swift \
  "$ci_temp/plugin-stubs.o" -o "$ci_temp/mac-file-picker"
"$ci_temp/mac-file-picker"
step "Swift typed contracts (SDK, golden, host calls)"
swiftc -swift-version 5 -parse-as-library native/plugins/apple/PluginChannels.swift native/plugins/apple/EventChannels.swift native/plugins/apple/TypedChannels.swift tests/native/contracts/golden/Contracts.g.swift tests/native/contracts/swift-contract-test.swift "$ci_temp/plugin-stubs.o" -o "$ci_temp/contract-swift-test"
"$ci_temp/contract-swift-test"
step "ContractSample C++ implementation (host dispatch test)"
c++ -std=c++17 -Wall -Wextra -Wno-unused-function -pthread -Inative/plugins/cpp -Iplugins/DotNative.ContractSample/Platform/Linux \
  tests/native/contracts/cpp-contract-sample-test.cpp plugins/DotNative.ContractSample/Platform/Linux/ContractSamplePlugin.cpp -o "$ci_temp/contract-sample-cpp-test"
"$ci_temp/contract-sample-cpp-test"
rm -rf "$ci_temp/native-plugin"
dotnet run --project tools/DotNative.Cli -- plugin new --output "$ci_temp/native-plugin" --name NativeService
dotnet run --project tools/DotNative.Cli -- plugin build --project "$ci_temp/native-plugin" --platform mac
step "Managed quickstart build isolation";     python3 tests/native/test-preview-build.py
step "Native plugin publication inputs";       python3 tests/native/test-plugin-packaging.py
step "Apple app without plugins";              python3 tests/native/test-empty-apple-registration.py
step "Apple dependency integrity and staging"
dotnet run --project tests/AppleDependencies.Tests -c Release
python3 tests/native/test-apple-staging-contract.py
step "Notification dispatch and APNs";         python3 tests/native/test-notification-channels.py
step "Lint native AppKit runtime"
cargo clippy --locked --manifest-path native/core/Cargo.toml --all-targets -- -D warnings
cargo clippy --locked --manifest-path native/core/Cargo.toml --all-targets --features dev-host -- -D warnings
step "Build native AppKit runtime";            cargo build --locked --manifest-path native/core/Cargo.toml
step "AppKit virtual list recycling"
cargo run --locked --manifest-path native/core/Cargo.toml --features dev-host --example desktop_virtual_list_smoke
lib="native/core/target/debug"
for smoke in focus navigation multiline gestures modal controls locale accessibility; do
  step "AppKit $smoke smoke"
  clang -fobjc-arc -framework AppKit -framework QuartzCore -framework WebKit "tests/native/macos-$smoke-smoke.m" \
    -L "$lib" -lcore -Wl,-rpath,"$PWD/$lib" -o "$ci_temp/dotnative-$smoke-smoke"
  "$ci_temp/dotnative-$smoke-smoke"
done
