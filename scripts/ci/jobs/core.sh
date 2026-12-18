#!/usr/bin/env bash
# Portable checks: versions, NuGet audit, formatting, managed/CLI/Rust/template tests.
source "$(dirname "$0")/_common.sh"
step "Check package version copies";  python3 scripts/check-versions.py
step "NuGet audit";                   bash scripts/nuget-audit.sh
step "Check formatting";              bash scripts/format.sh check
step "Test managed runtime";          dotnet run --project tests/DotNative.Tests/DotNative.Tests.csproj -c Release
step "Test CLI";                      dotnet run --project tests/DotNative.Cli.Tests -c Release
step "Check MCP stdio tools";         dotnet build tools/DotNative.Cli -c Release
python3 tests/native/mcp-smoke.py dotnet tools/DotNative.Cli/bin/Release/net10.0/DotNative.Cli.dll
dotnet run --project tests/DotNative.Studio.Tests -c Release
step "Test Android incremental build"; dotnet msbuild tests/msbuild/AndroidIncremental.proj -nologo
step "Test contract generator";       dotnet run --project tests/DotNative.Contracts.Tests -c Release
step "Test contracts end to end";     dotnet run --project tests/DotNative.Contracts.IntegrationTests -c Release
step "Check generated contract natives"; dotnet run --project tools/DotNative.Cli -- plugin generate --project plugins/DotNative.ContractSample --check
step "Test Rust engine";             cargo test --locked --manifest-path native/core/Cargo.toml
step "Lint Rust engine";              cargo clippy --locked --manifest-path native/core/Cargo.toml --all-targets -- -D warnings
step "Verify template scaffolding"
# A private hive keeps local runs from replacing the user's installed template.
export DOTNATIVE_TEMPLATE_HIVE="${DOTNATIVE_TEMPLATE_HIVE:-$ci_temp/template-hive}"
dotnet new install ./templates/DotNative.App --force --debug:custom-hive "$DOTNATIVE_TEMPLATE_HIVE"
dotnet run --project tests/DotNative.Template.Tests -c Release
