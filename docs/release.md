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
| `release.yml` | manual | Computes the next version, builds, packs, verifies, attests, publishes (after approval), tags and creates the GitHub Release. `publish: false` is a dry run. `from_run` publishes the packages of an earlier run. |
| `desktop.yml`, `preview.yml` | manual | Windows/Linux renderer journeys and downloadable preview archives. Standalone publish is checked by the `desktop-publish` job in `ci.yml`. |

All third-party actions are pinned to full commit SHAs; Dependabot updates them.

## Cutting a release

1. Merge to `main` with green CI.
2. Actions → **Release** → **Run workflow** on `main`. Defaults (`prerelease`,
   `beta`) rehearse the next beta. Select `rc` for a release candidate.
   Publication is off by default. Enable it only on the public
   `kantagara/DotNative` main branch after reviewing the package contents.
   This workflow checks repository ID `1502409452`, visibility, name and ref.
   Private branches support dry runs only. Their tags can differ from the public release history.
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

### Publish packages from an earlier run

GitHub sometimes has no Mac machine for the last checks. The packages are already
built and attested by then. To publish exactly those packages, without an API key:

1. Run the missing check on a Mac against the packages of that run.

   ~~~sh
   gh run download <run ID> --name release-packages --dir /tmp/release
   python3 scripts/check-versions.py --set <version>
   bash scripts/ci/template-smoke.sh /tmp/release/packages ios
   ~~~

2. Cancel the waiting run. Only one release runs at a time.
3. Actions → **Release** → **Run workflow** on `main`, enter the run ID in
   `from_run` and enable `publish`. Without `publish` it only checks the run.

[`existing-run.sh`](../scripts/ci/existing-run.sh) refuses a run from another
workflow or branch, a run without packages and a run in which any check ran and
failed. A check that never ran appears as a warning. `publish` still verifies the
checksums and that each package was attested by `release.yml` for that commit
of `main`. The tag points to the commit the packages were built from, with the
version bump on top. The same nuget.org policy covers this mode. Packages that
are already on nuget.org are skipped.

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
bash scripts/ci/plugin-registration.sh           # plugin add and DNPLUGIN003, no network
bash scripts/ci/template-smoke.sh bin/packages ios
bash scripts/ci/template-smoke.sh bin/packages android
bash scripts/ci/template-smoke.sh bin/packages mac  # Apple silicon, ad hoc signature, no launch
```

## Candidate packages and the plugin set

Between releases the checkout carries the last published version, so a plain
`pack-local.sh` feed has the same numbers as NuGet.org with different contents.
Give a candidate its own version. The script refuses a published version, a feed
that already contains files and uncommitted changes. It stamps a temporary clone
of HEAD, then packs the framework and the plugins against it.

~~~sh
DOTNATIVE_PACKAGE_VERSION=0.1.0-rc.5.local.1 \
  DOTNATIVE_PACKAGE_FEED=/tmp/dotnative-candidate bash scripts/pack-local.sh
bash scripts/ci/plugin-consumer.sh /tmp/dotnative-candidate
~~~

`0.1.0-rc.5.local.1` sorts after rc.5 and before rc.6. The plugins then require
that exact candidate or later, so public rc.5 cannot satisfy them.

[`scripts/plugin-set.txt`](../scripts/plugin-set.txt) pins the source commit of
each plugin released with the framework. The release workflow packs these commits,
attests them and publishes them with the framework packages. Raise the plugin's
`Version` when its code changes, because nuget.org never replaces a published
version. Update a pin after its commit is on the plugin's `main`.
Set `DOTNATIVE_PLUGIN_REMOTE` to a directory of clones named after the package
IDs to pack offline.

`plugin-consumer.sh` works outside the repository with empty caches. It installs
the CLI and template from the feed, adds every pinned plugin twice with
`dotnative plugin add`, requires unchanged files after the second pass and
builds Release. It compares the SHA-256 of each restored DotNative archive with
the feed and fails if two DotNative assemblies declare the same public type.
The mac leg of `template-smoke` runs it against the release packages.
This managed build does not compile the Swift and Kotlin plugin sources. Use
[`mobile-core-consumer.sh`](../scripts/ci/mobile-core-consumer.sh) for device builds.

Set `DOTNATIVE_STANDALONE_FEED` to a directory with the preview.18 packages of
Permissions, Plugins.Core and Plugins.Build to check that `plugin add` returns
`DNPLUGIN003` without editing files and that the build reports it after
`dotnet package add`. CI covers the same rule with generated packages in
`scripts/ci/plugin-registration.sh`.

## Candidate compatibility and installation

Run `bash scripts/ci/api-compat.sh` from a development checkout. The .NET SDK
compares the public managed assemblies in DotNative, DeviceInfo and FilePicker
with the released version in Directory.Build.props. Pass the prior version
explicitly in a checkout already stamped for the candidate, for example
`bash scripts/ci/api-compat.sh 0.1.0-rc.5`. A missing member fails the build.
The check does not cover native ABI, protocol changes or runtime behavior.

The template smoke installs the local CLI into a temporary tool directory
and creates a new app with its own template hive, NuGet packages and HTTP cache.
It adds the matching FilePicker package twice, checks that source and project
files stay identical after the second invocation, then verifies the version and
source of each DotNative dependency in the restore graph. Linux and Windows use a separate copy for plugin registration and publish the
clean app against a prebuilt renderer. Linux starts with a missing XDG data
directory and blocks Rust and Clang. Windows checks the app, core and WinUI
DLLs using Git Bash and the Visual Studio build environment. Run
`bash scripts/ci/template-smoke.sh bin/packages windows` from that environment.
The Apple and Android builds include the plugin.

To check an upgrade on Apple Silicon, first build a candidate feed in a
separate version-stamped checkout. Run the following from the repository root.

~~~sh
bash scripts/ci/verify-public-mac.sh 0.1.0-rc.5 0.1.0-rc.6 /absolute/path/to/candidate-feed
~~~

The script keeps the public template's source and platform runners and verifies
the signatures before and after the upgrade. This checks local ad hoc signing.
Store signing, installation on a fresh OS and first launch require separate runs.
