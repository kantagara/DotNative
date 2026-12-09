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

`Directory.Build.props` (`VersionPrefix` + `VersionSuffix`) is the only package
version. To bump it, edit those two properties, then run
`python3 scripts/check-versions.py --write` to update the copies MSBuild cannot
evaluate (template and sample `DotNative.App` references, the CLI plugin
scaffold, install snippets). CI fails on drift.

## Workflows

| Workflow | Trigger | Purpose |
| --- | --- | --- |
| `ci.yml` | PR, push to `main`, manual | Linux core checks, FaliNamIgrac suites, NuGet audit and cargo-deny; macOS, iOS Simulator, Android, Windows and GTK jobs only when their paths change. `ci-passed` is the single required check. |
| `publication.yml` | PR, push to `main`, manual | gitleaks (pinned, checksum-verified) over history and tracked files. |
| `supply-chain.yml` | weekly, manual | NuGet audit and cargo-deny against `main` for newly published advisories. |
| `release.yml` | tag `v*`, manual (dry run) | Builds, packs, verifies, attests and (tag only, after approval) publishes. |
| `desktop.yml`, `preview.yml` | manual | Experimental desktop journeys and downloadable preview archives. |

All third-party actions are pinned to full commit SHAs; Dependabot updates them.

## Cutting a release

1. Bump the version as above and merge with green CI.
2. Tag the merge commit `v<version>` (for example `v0.1.0-preview.11`) and push
   the tag. The workflow rejects tags that differ from `Directory.Build.props`.
3. The workflow builds `libcore.a` for iOS, iOS Simulator, macOS and Android,
   packs every package (`scripts/pack.sh`; deterministic, SourceLink metadata,
   embedded PDBs), verifies package layout, writes CycloneDX SBOMs
   (`scripts/sbom.sh`) and `SHA256SUMS`, and records build provenance with
   `actions/attest-build-provenance`.
4. `template-smoke` instantiates the packed template outside the repository and
   builds it for the iOS Simulator and Android from the packed feed alone.
5. `publish` waits for approval in the `nuget` environment, verifies each
   package's attestation and checksum, then pushes to nuget.org.

Run the workflow manually for a dry run: everything except `publish`.

### One-time repository setup

- Create the `nuget` environment with required reviewers and restrict it to
  `v*` tags.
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
```
