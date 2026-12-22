# Test mobile lifecycle and route restoration

Run [the native probe](../tests/native/mobile-lifecycle/smoke.py) against a local feed containing one DotNative.Templates package and its matching application, framework and native packages. Use a build that includes `Navigator.ObserveCheckpoints`. A published package with the same version may have older code. The probe uses a temporary template hive and NuGet package directory to avoid that ambiguity.

Use Python 3.9+, the .NET SDK and the usual mobile build prerequisites. Android requires an unlocked ARM64 device, adb, the SDK, NDK and JDK. Apple builds require Xcode on an Apple silicon Mac. For a physical iPhone, pair and unlock the device, enable Developer Mode and use an existing wildcard development profile that covers the device. The script requests no provisioning updates.

From the repository root, choose the appropriate command. Find the target identifier with `adb devices`, `xcrun simctl list devices booted` or `xcrun devicectl list devices`.

```sh
python3 tests/native/mobile-lifecycle/smoke.py android "$ADB_SERIAL" "$FEED"
python3 tests/native/mobile-lifecycle/smoke.py recreate "$ADB_SERIAL" "$FEED"
python3 tests/native/mobile-lifecycle/smoke.py ios "$SIMULATOR_UDID" "$FEED"
python3 tests/native/mobile-lifecycle/smoke.py iphone "$IPHONE_UDID" "$FEED" --team "$TEAM_ID"
```

Leave the device unlocked and avoid interacting with it during the test. The script installs a randomly named bundle, sends it to the background twice using Android Home or by opening iOS Settings, and removes it in a cleanup block. It changes no settings. If interrupted during installation, use the printed probe ID to identify the disposable app.

## What a pass means

The [portable app](../tests/native/mobile-lifecycle/App.cs) records `IApplicationLifecycle.Activity` before awaiting navigation and subscribes to `Changed`. It mounts a `NavigationHost` before awaiting native route presentation. On first launch, `RestoreOnLaunchAsync` returns `Missing` and the probe opens Home and Room. It subscribes to `ObserveCheckpoints` with a file store partitioned by synthetic account ID.

1. The first session records Inactive → Active.
2. Backgrounding produces Inactive → Background. Resuming produces Inactive → Active in the same session.
3. After another background transition the script force-stops the Android app, terminates the simulator app or sends SIGKILL to the verified iPhone probe process. It accepts an optional Stopping event.
4. The second session restores Home → Room for account A. Opening Draft starts a new observed write. The fixture writes an incomplete temporary file and deliberately leaves the write pending before replacement. The harness waits for `InterruptedWrite` before killing the process.
5. The third session must find the incomplete temporary file and restore Home → Room from the last committed checkpoint. The probe drains A’s observer, deletes A’s record, switches to Home → Inbox and saves under B. It checks both records, deletes B’s checkpoint and reports `RecoveredAndSwitched`. The harness terminates that session.
6. The fourth session checks that A starts with `Missing`, an empty stack and no stored B record. It opens Home, prepares a fresh Home → Room checkpoint for the link test, and reports `CleanLogin`. The harness terminates that session.
7. The fifth session receives a custom URL for Inbox at launch. The harness declares the temporary bundle ID as a scheme in the generated Android manifest or Apple plist. Android uses a package-scoped VIEW intent, the simulator uses openurl and the iPhone uses the launch payload URL. The probe enables `HandleDeepLinks` and waits for the first active transition and a dispatcher turn before restoring. It requires `Superseded`, a two-page stack ending at Inbox, one Inbox construction and zero Room constructions after a 500 ms observation window. The saved Room record must still exist. Each restart must have a new session identifier.

This tests custom-scheme launch in a configured app. It leaves universal links, Android App Links and cold notifications unverified.

The interrupted-write test exercises the interval before an atomic rename in this fixture. It does not simulate power loss, memory pressure, an encrypted plugin write or OS-managed scene restoration. The test accounts contain fixed routes and no secrets. Real authentication expiry and deletion of non-navigation data such as draft text require application-specific coverage. Production apps should partition checkpoints by account, protect sensitive data, handle write failures and drain the observer before deleting an account record.

## Android recreation and rotation

The separate `recreate` command installs an [instrumentation APK](../tests/native/mobile-lifecycle/RecreationTest.java) alongside the disposable app. Before rotating it drives the mounted Android `EditText` through its real `InputConnection`. It starts Korean composition, waits for a managed length label to rerender, checks the composing span, updates and commits the text, then verifies the exact value and caret. The password case checks the Android autofill hint, password input type, Done action and the transformed layout after a managed round trip. All input is synthetic. The test excludes the window from autofill before entering values. This covers the editor side of the IME protocol. It leaves third-party keyboards and real credential providers untested.

The instrumentation requests the opposite orientation and then the original orientation for the probe Activity only. The test verifies the window dimensions, focus, editor contents and selection range after each rotation. It leaves the system auto-rotate preference unchanged.

The test then calls `Activity.recreate()` in the same process and requires a different Activity, destruction of the previous one, and a visible Room editor. The managed log must show one active transition per session and a restored route in the replacement session. This covers navigation restoration. The test does not require the in-memory draft or selection to survive Activity destruction. Both APKs are removed after the run.

## Background cancellation and memory pressure

Use a candidate with [IApplicationResources](navigation.md#memory-pressure-and-background-work)
and matching mobile runners. The [resource probe](../tests/native/mobile-lifecycle/Resources.cs)
runs separately from the navigation probe.

```sh
python3 tests/native/mobile-lifecycle/smoke.py android "$ADB_SERIAL" "$FEED" --resources
python3 tests/native/mobile-lifecycle/smoke.py iphone "$IPHONE_UDID" "$FEED" --team "$TEAM_ID" --resources
```

Both physical devices passed on 18 December 2026 with locally rebuilt
framework, app and template packages and the earlier RC6 native artifacts.
Both started a worker in background. On Pixel 7 the probe sent
`adb shell am send-trim-memory <probe> COMPLETE`. It observed critical
pressure and worker expiry while still in background, then observed the
cancelled task on resume. On iPhone 13 the worker expired when returning
to foreground. Each run observed one worker and one expiry.

The Android signal was injected. The iPhone run exercised foreground
cancellation only. Natural low-memory behavior, iOS pressure delivery,
OS-granted execution time and durable scheduled jobs remain unverified.
The [managed tests](../tests/DotNative.Tests/LifecycleTests.cs) also exercise
timeouts, cancellation by the caller, repeated warnings and shutdown.
