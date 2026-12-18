# CI and releases

## Toolchains

- `global.json` pins the .NET SDK (10.0.405, newer 10.0 feature bands allowed).
  The SDK also selects the NativeAOT ILCompiler and runtime packs, so SDK
  security releases are dependency updates (Dependabot `dotnet-sdk`).
  10.0.300 and older bundle ILCompiler 9.0.16/10.0.8, affected by
  GHSA-p3jp-9v83-76w9 (NU1903).
- `rust-toolchain.toml` pins Rust 1.94.0 with rustfmt, clippy and the Apple and
  Android targets.
- Android NDK: `eng/android-ndk.sh` uses `ANDROID_NDK_HOME`, otherwise
  `$ANDROID_HOME/ndk/29.0.14206865`, otherwise the newest installed NDK, and
  picks the host toolchain (`darwin-x86_64` covers Apple silicon and Intel).

## Version

Releases are versioned by the release workflow: it reads the latest `v*` tag,
computes the next SemVer version (`scripts/next-version.py`) and, once the
packages are on nuget.org, commits the bump to `main` and tags it. Between
releases `Directory.Build.props` (`VersionPrefix` + `VersionSuffix`) holds the
last released version; `python3 scripts/check-versions.py --set <version>`
updates it and the copies MSBuild cannot evaluate (template and sample
`DotNative.App` references, the CLI plugin scaffold, install snippets). CI
fails on drift.

| Latest tag | bump | pre | Next |
| --- | --- | --- | --- |
| `v0.1.0-beta.1` | prerelease | beta | `0.1.0-beta.2` |
| `v0.1.0-beta.4` | prerelease | rc | `0.1.0-rc.1` |
| `v0.1.0-rc.2` | release | – | `0.1.0` |
| `v0.1.0` | prerelease | beta | `0.1.1-beta.1` |
| `v0.1.0-beta.2` | minor | beta | `0.2.0-beta.1` |

## Workflows

| Workflow | Trigger | Purpose |
| --- | --- | --- |
| `ci.yml` | PR, push to `main`, manual | Linux core checks, FaliNamIgrac suites, NuGet audit and cargo-deny; macOS, iOS Simulator, Android, Windows and GTK jobs only when their paths change. `ci-passed` is the single required check. |
| `publication.yml` | PR, push to `main`, manual | gitleaks (pinned, checksum-verified) over history and tracked files. |
| `supply-chain.yml` | weekly, manual | NuGet audit and cargo-deny against `main` for newly published advisories. |
| `release.yml` | manual | Computes the next version, builds, packs, verifies, attests, publishes (after approval), tags and creates the GitHub Release. `publish: false` is a dry run. |
| `desktop.yml`, `preview.yml` | manual | Windows/Linux renderer journeys and downloadable preview archives. Standalone publish is checked by the `desktop-publish` job in `ci.yml`. |

All third-party actions are pinned to full commit SHAs; Dependabot updates them.

## Cutting a release

1. Merge to `main` with green CI.
2. Actions → **Release** → **Run workflow** on `main`. Defaults (`prerelease`,
   `beta`) produce the next beta; untick `publish` for a dry run.
3. The workflow builds `libcore.a` for iOS, iOS Simulator, macOS and Android,
   packs every package (`scripts/pack.sh`; deterministic, SourceLink metadata,
   embedded PDBs), verifies package layout, writes CycloneDX SBOMs
   (`scripts/sbom.sh`) and `SHA256SUMS`, and records build provenance with
   `actions/attest-build-provenance`.
4. `template-smoke` instantiates the packed template outside the repository and
   builds it for the iOS Simulator and Android from the packed feed alone.
5. `publish` waits for approval in the `nuget` environment, verifies each
   package's attestation and checksum, pushes to nuget.org, commits
   `Release v<version>` to `main`, tags it and creates the GitHub Release
   (marked prerelease for `-beta`/`-rc` versions) with the packages, SBOMs and
   `SHA256SUMS`. Rerunning a failed `publish` job reuses the same version.

### One-time repository setup

- Create the `nuget` environment with required reviewers and restrict it to
  the `main` branch. The workflow creates the tag after the NuGet push.
- On nuget.org → Trusted Publishing, add a policy: owner = your account,
  GitHub Actions, repository owner `kantagara`, repository `DotNative`,
  workflow file `release.yml`, environment `nuget`. No API key is stored.
- Add the repository variable `NUGET_USER` = the nuget.org user name that owns
  the policy (Settings → Secrets and variables → Actions → Variables).
- Make `CI / ci-passed` and `Publication source checks / secrets` required
  status checks on `main`, and enable Dependabot security updates.

## Local equivalents

```sh
bash scripts/check-core.sh                       # core checks + FaliNamIgrac suites
bash scripts/nuget-audit.sh                      # NuGet advisories as errors
cargo deny --manifest-path native/core/Cargo.toml check
bash scripts/ci/build-mobile-app.sh ios          # or android; Samples/Counter
bash scripts/pack-local.sh                       # all packages into bin/packages
bash scripts/ci/template-smoke.sh bin/packages ios
bash scripts/ci/template-smoke.sh bin/packages android
bash scripts/ci/template-smoke.sh bin/packages mac  # Apple silicon, ad hoc signature, no launch
```
