#!/usr/bin/env bash
# Exercise the real add/restore path using packages built locally without any network feeds.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../.." && pwd)
cd "$repo"
dotnet build tools/DotNative.Cli -c Release
cli="$repo/tools/DotNative.Cli/bin/Release/net10.0/DotNative.Cli.dll"
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
export NUGET_PACKAGES="$tmp/packages"
mkdir -p "$tmp/feed" "$tmp/plugin" "$tmp/app"
cat >"$tmp/NuGet.Config" <<'XML'
<configuration><packageSources><clear/><add key="test" value="./feed"/></packageSources></configuration>
XML
cat >"$tmp/plugin/Service.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
</Project>
XML
cat >"$tmp/plugin/Service.cs" <<'CS'
using Microsoft.Extensions.DependencyInjection;
namespace Microsoft.Extensions.DependencyInjection { public interface IServiceCollection {} }
namespace Example.Runtime {
    public static class Registration {
        public static void AddRecording(this IServiceCollection services) {}
        public static void AddRecording(this IServiceCollection services, string name) {}
        public static void AddOther(this object value) {}
    }
}
CS
for name in Example.Media DotNative.Plugins.Core; do
  dotnet pack "$tmp/plugin/Service.csproj" -o "$tmp/feed" -p:PackageId="$name"
done
cp "$tmp/plugin/Service.csproj" "$tmp/app/App.csproj"
cat >"$tmp/app/App.cs" <<'CS'
using Microsoft.Extensions.DependencyInjection;
public sealed class DotNativeApplication {
    public static DotNativeApplication CreateBuilder() => new();
    public IServiceCollection Services => null;
    public static void Main() {
        var builder = DotNativeApplication.CreateBuilder();
    }
}
CS
add() { dotnet "$cli" plugin add --project "$tmp/app" "$@"; }
add Example.Media@1.0.0
grep -F 'using Example.Runtime;' "$tmp/app/App.cs"
grep -F 'builder.Services.AddRecording();' "$tmp/app/App.cs"
dotnet build "$tmp/app/App.csproj" --no-restore
cp "$tmp/app/App.cs" "$tmp/original.cs"
cp "$tmp/app/App.csproj" "$tmp/original.csproj"
cp "$tmp/app/obj/project.assets.json" "$tmp/assets"
add Example.Media@1.0.0
if add DotNative.Plugins.Core@1.0.0 --registration Example.Runtime.AddRecording >"$tmp/error" 2>&1; then
  echo "Expected incompatible SDK rejection" >&2
  exit 1
fi
grep -F DNPLUGIN003 "$tmp/error"
cmp "$tmp/app/App.cs" "$tmp/original.cs"
cmp "$tmp/app/App.csproj" "$tmp/original.csproj"
cmp "$tmp/app/obj/project.assets.json" "$tmp/assets"
# dotnet package add and manual edits bypass the CLI. The targets shipped in the
# DotNative package must reject the same graph before the compiler reports CS0433.
mkdir "$tmp/direct"
cat >"$tmp/direct/Direct.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageReference Include="\$(Plugin)" Version="1.0.0" /></ItemGroup>
  <Import Project="$repo/eng/DotNative.Contracts.Common.targets" />
</Project>
XML
echo 'internal static class Empty;' >"$tmp/direct/Empty.cs"
dotnet build "$tmp/direct" -p:Plugin=Example.Media
if dotnet build "$tmp/direct" -p:Plugin=DotNative.Plugins.Core >"$tmp/error" 2>&1; then
  echo "Expected the build to reject the standalone SDK" >&2
  exit 1
fi
grep -F 'error DNPLUGIN003' "$tmp/error"
echo "PASS package DI discovery, idempotence and SDK rejection in the CLI and the build"
