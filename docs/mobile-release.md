# Mobile release packaging

The managed mobile CLI can produce signed iOS IPA archives and Android AABs with
both `native` and `skia`. Publishing builds artifacts locally; it never uploads to
App Store Connect/Play Console or installs a release automatically.

```sh
dotnative publish ios --project Samples/FaliNamIgrac --renderer skia \
  --application-id com.gajovac.falinamigrac \
  --dotnet /path/to/matching/dotnet --publish-profile /private/path/ios.pubxml

dotnative publish android --project Samples/FaliNamIgrac --renderer skia \
  --application-id com.gajovac.falinamigrac \
  --publish-profile /private/path/android.pubxml
```

For iOS, `--application-id dev.example.trail` overrides the template's
`ApplicationId` for that invocation. Use an identifier your provisioning
profile permits. The bindings CLI checks the signed app's
`CFBundleIdentifier` before installation, including on build-only runs.
Publishing checks the main app inside the IPA before writing its checksum.
If you see `DNAPPLE001`, compare the requested ID with your project and
any custom Info.plist. The CLI leaves the project and profile unchanged.

Copy a profile from `docs/examples/release/` into a private signing directory and
replace its placeholders. The supported profile format is an unconditional
`Project/PropertyGroup` containing only the signing and version properties shown
in the examples. Paths resolve relative to the profile. Imports, conditions,
property expressions and build-policy overrides are rejected explicitly.

Android passwords must use `file:` references. Keep keystores, password files and
real signing profiles outside Git. The examples contain no signing material.
iOS requires an Apple Distribution identity with its private key and an explicit
distribution provisioning profile matching the application ID and entitlements.
Use production APNs entitlements for distribution; the FaliNamIgrac runner's
existing entitlements are for development installs.

Outputs are isolated in `artifacts/managed-integration/<platform>/<app>/<renderer>/release`
(for native the renderer path component is omitted). Successful packages get a
SHA-256 sidecar. The SDK validates signing; the CLI rejects development Apple
identities, automatic iOS profile selection, Android debug key aliases/files and
plaintext signing passwords. iOS publishing enforces Xcode-version validation.

For device development, use `run`, not `publish`:

```sh
dotnative run ios --bindings --runtime managed --renderer skia \
  --project Samples/FaliNamIgrac --application-id com.gajovac.falinamigrac \
  --device <UDID> --team <TEAM_ID> --dotnet /path/to/matching/dotnet
```

The application ID override allows the same source project to use the identity
covered by its provisioning profile. Installing over an existing application with
that ID replaces its executable and preserves its data.

## Platform requirements addressed

The shared iOS scene adapter lives in the application template's
`Runner/SceneLifecycle.h`; repository samples reuse it. Windows belong to
`UIWindowScene`, lifecycle and URL/user-activity callbacks reach the existing
application delegate, and the rendering controller remains shared by Native and
Skia. This prevents the launch assertion required by iOS 27's scene lifecycle.

Apple device builds keep runtime-resolved Rust exports using preserved
`__Internal` P/Invoke roots. This lets the SDK's native-symbol scanner retain them
through its final strip pass without disabling stripping globally. Legacy Apple
SDK inputs include resource bundles, privacy manifests and dynamic frameworks in
the generated packaging plan, as well as link flags.

## Validation and remaining release work

The Android Skia fixture has been published as an AAB using a temporary packaging
test certificate, verified with `jarsigner`, and checked for 16 KB ELF segment
alignment across all 14 native libraries. The full FaliNamIgrac AAB also passed
signature and alignment checks across its 15 native libraries. These certificates
are packaging test identities, not production upload keys.

FaliNamIgrac was built with .NET SDK 10.0.402, iOS workload 27.1.10018 and
Xcode 27.1, with Xcode-version validation enabled. Its development-signed IPA
was generated successfully. On a physical iPhone 16 Pro running iOS 27, XCTest
passed startup, landing/login sufficient-element-description audits, email entry
and background/resume after fixing an unnamed landing scroll container. This
audit does not replace manual VoiceOver gesture testing. Device/simulator UI
checks live in `tests/native/skia-mobile/`.

Run `python3 tests/native/skia-mobile/verify-package.py <signed.aab-or-app>` to
verify the AAB signature/alignment or Apple code signature and retained runtime
exports. An Android test certificate establishes packaging correctness only.

Production signing material is intentionally deferred. Store submissions,
authenticated backend journeys, long-running GPU/memory profiling, the full range
of screen-reader gestures, device models and Android physical-device testing are
separate release gates; a successful package does not establish those results.

References: [Apple scene migration](https://developer.apple.com/documentation/uikit/transitioning-to-the-uikit-scene-based-life-cycle),
[.NET iOS native symbol references](https://learn.microsoft.com/en-us/dotnet/ios/building-apps/build-items#referencenativesymbol),
[.NET iOS Xcode 27.1 release](https://github.com/dotnet/macios/releases/tag/dotnet-10.0.1xx-xcode27.1-10018).

## Android NativeAOT APKs for local testing

The experimental NativeAOT runner builds a single arm64 APK with Gradle.
Use the managed publishing commands above for a signed Play Store AAB.
For a local release APK, run from the repository root with the matching .NET SDK.

```sh
dotnet run --project tools/DotNative.Cli -- run android --bindings --release \
  --project Samples/Counter --build-only \
  --dotnet "$DOTNET_ROOT/dotnet"
```

The release variant runs R8 and resource shrinking. The generated keep rules protect
the Java classes called through JNI. Gradle uses the debug key unless the project
provides release signing. Native libraries normally stay uncompressed in the APK
for direct loading. Add `--compress-apk` when distributing an APK directly and
file size matters. This compresses DEX and native libraries. Android then extracts the libraries on install, so a smaller
APK can require more installed storage. The flag has no effect on store builds
and is rejected outside Android NativeAOT release runs.

To compare code generation, set `OptimizationPreference=Size` in the environment
for that build. Check startup and memory on the intended device before adopting it.
