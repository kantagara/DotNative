# Running CI locally

GitHub-hosted minutes are limited, and macOS minutes count 10×. Every CI job is
a plain script in `scripts/ci/jobs/`, so the same checks run in three places:

| Where | Cost | How |
| --- | --- | --- |
| Your machine, on demand | free | `scripts/ci-local.sh` |
| Your machine, on every `git push` | free | `scripts/install-git-hooks.sh` |
| GitHub, executed on your machine | free | self-hosted runner + `DOTNATIVE_SELF_HOSTED=true` |
| GitHub-hosted runners | minutes | default when the variable is unset |

## `scripts/ci-local.sh`

```sh
scripts/ci-local.sh              # jobs selected by what changed vs. origin/main
scripts/ci-local.sh --list       # only show the selection
scripts/ci-local.sh core apple   # named jobs
scripts/ci-local.sh --all        # everything this host can run
scripts/ci-local.sh --keep-going --skip ios
```

Jobs: `core`, `deny`, `secrets`, `fni`, `apple`, `ios`, `android`, `linux`,
`windows`. The path filters are read from `.github/workflows/ci.yml`, so the
local selection matches what GitHub would run. Uncommitted and untracked files
count as changes. Logs go to `artifacts/ci-local/<timestamp>/<job>.log`.

| Job | macOS host | Needs |
| --- | --- | --- |
| core, fni | yes | .NET SDK from `global.json`, Rust |
| deny | yes | `rustup toolchain install 1.95.0 --profile minimal`, then `cargo +1.95.0 install --locked cargo-deny@0.22.3` |
| secrets | yes | `brew install gitleaks` |
| apple, ios | yes | Xcode (+ iOS simulator runtime) |
| android | yes | Android SDK/NDK (found by `eng/android-ndk.sh`), JDK 17+ |
| linux | in Docker | Docker Desktop running; image `scripts/ci/linux.Dockerfile` is built on first use |
| windows | no | a Windows machine or VM (e.g. Parallels) with Git Bash + Rust |

On macOS the `linux` job copies the working tree into a Docker volume
(`dotnative-ci-work`) and keeps Cargo/NuGet caches in `dotnative-ci-cache`, so
Linux build outputs never touch your local `bin/`, `obj/` or `target/`. Remove
them with `docker volume rm dotnative-ci-work dotnative-ci-cache`.

## Pre-push hook

```sh
scripts/install-git-hooks.sh
```

Before each push the hook runs the jobs selected by the commits being pushed.
`ios` and `android` are skipped by default because they take minutes; change
that with `DOTNATIVE_PREPUSH_SKIP=` (run all) or e.g. `DOTNATIVE_PREPUSH_SKIP=ios`.
Bypass once with `git push --no-verify`.

## GitHub Actions on your own Mac (self-hosted runner)

Jobs then still report status on pull requests (and `ci-passed` can stay a
required check), but execute on your machine and use no hosted minutes.

1. GitHub → repository → Settings → Actions → Runners → **New self-hosted
   runner** → macOS / ARM64. Run the shown download and `./config.sh` commands
   in a directory outside this repository, and add the label `dotnative` when
   asked (or pass `--labels dotnative`).
2. Install it as a login service so it survives restarts: `./svc.sh install`
   then `./svc.sh start`.
3. Settings → Secrets and variables → Actions → **Variables** → add
   `DOTNATIVE_SELF_HOSTED` = `true`.

With the variable set:

- `changes`, `core`, `fni-features`, `cargo-deny`, `apple-desktop`,
  `ios-build`, `android-build`, `ci-passed`, the secret scan and the weekly
  supply-chain audit run on the runner labelled `dotnative`.
- `windows-core`, `linux-input` and `desktop-publish` run only on manual dispatch (hosted
  minutes). Run `scripts/ci-local.sh linux` in Docker instead.
- Pull requests from forks are not run (they would execute foreign code on your
  machine) and `ci-passed` fails for them. Keep it that way if the repository
  becomes public.
- The release workflow stays on hosted runners: releases are rare and
  provenance attestation should come from a clean environment.

Unset the variable to go back to hosted runners; nothing else changes.

The runner uses your installed Xcode, Android SDK and Rust (`rustup` reads
`rust-toolchain.toml`); `actions/setup-dotnet` installs the pinned SDK into the
runner's tool cache. Run `dotnet run --project tools/DotNative.Cli -- doctor`
once on the runner machine to check prerequisites.

The renderer uses Rust 1.94.0 as pinned in `rust-toolchain.toml`. The separate 1.95.0 command above installs the dependency checker only.
