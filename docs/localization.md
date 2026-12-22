# Localization and right-to-left layout

DotNative follows the operating system's language and region, re-renders when
they change, and mirrors layout for right-to-left (RTL) languages.

## String catalogs

Put one JSON file per language under `Strings/` and embed them:

```xml
<ItemGroup>
  <EmbeddedResource Include="Strings/*.json" LogicalName="DotNative.Strings.%(Filename).json" />
</ItemGroup>
```

```jsonc
// Strings/en.json
{
  "inbox.title": "Inbox",
  "inbox.count": { "one": "{0} message", "other": "{0} messages" },
  "settings": { "title": "Settings" }   // nested groups flatten to "settings.title"
}
```

An object whose keys are only CLDR categories (`zero`, `one`, `two`, `few`,
`many`, `other`) and which has `other` is a plural entry; any other object is a
group. Files are parsed with `Utf8JsonReader`: no reflection, trim- and
NativeAOT-safe. Comments and trailing commas are allowed; malformed tables throw
`FormatException` at startup.

```csharp
var builder = DotNativeApplication.CreateBuilder();
builder.Services.AddStringCatalog(
    StringCatalog.FromEmbeddedResources(typeof(Program).Assembly, defaultLanguage: "en"));
```

Catalogs can also be built in code with `StringCatalog.CreateBuilder().Add(...)`.

## Using strings

```csharp
public override Element Build(BuildContext context)
{
    var t = Localizer.Of(context);
    return new VStack(
        new Text(t["inbox.title"]),
        new Text(t.Plural("inbox.count", unread)),          // {0} is the count
        new Text(t.Format("greeting", user.Name)),
        new Text(price.ToString("C", t.Culture)),
        new Icon(IconName.Info).MirrorInRtl());
}
```

Lookup falls back through parent tags and then the default language
(`sr-Cyrl-RS` → `sr-Cyrl` → `sr` → `en`); a missing key returns the key.
`LocaleScope("ar", child)` overrides the language for a subtree.

### Plural rules

`PluralRules.Select(language, number)` implements CLDR cardinal rules without
ICU, so it also works with invariant globalization. Covered: English/German/Dutch/Nordic,
French, Portuguese, Spanish/Italian/Catalan, Serbian/Croatian/Bosnian (Latin and
Cyrillic), Russian/Ukrainian/Belarusian, Polish, Czech/Slovak, Hebrew, Arabic,
no-plural languages (Chinese, Japanese, Korean, Thai, Vietnamese, Indonesian,
Malay) and one/other languages (Turkish, Hungarian, Greek, ...). Decimal scale
matters (`1.0m` is "other" in English, as in CLDR).

## Following the system and switching at runtime

Native hosts send event 56 with the formatting locale, the preferred UI
languages and the OS direction at startup and on change (Apple `NSLocale`,
Android configuration, GTK environment). The application language is the first
preferred language the catalog supports; numbers and dates use the regional
locale.

```csharp
var localization = services.GetRequiredService<LocalizationService>();
localization.SetLanguage("sr-Latn");   // in-app language picker
localization.SetLanguage(null);        // follow the system again
localization.SetDirection(FlowDirection.RightToLeft); // force a direction (testing)
```

Every change re-renders the whole tree, updates `CultureInfo.CurrentCulture` /
`CurrentUICulture` (disable with `ApplyToCurrentThread = false`) and writes the
native base direction. `LocalizationService` is a DI singleton and also available as
`RenderHost.Localization`; mutate it on the UI thread.

## Right-to-left layout

The application direction comes from the resolved language (Arabic, Hebrew,
Persian, Urdu, ... and any `-Arab`/`-Hebr` script). In RTL:

- `HStack` rows, `Start`/`End` justification and alignment, `PaddingInline`,
  `MarginInline`, `InsetInline` and text start/end alignment mirror (Taffy).
  `Left`/`Right` APIs stay physical.
- `.FlowDirection(...)` overrides the direction for one subtree.
- `.MirrorInRtl()` flips directional Images and Icons (arrows, chevrons).
- Native views receive the platform attribute: `semanticContentAttribute`
  (UIKit), `userInterfaceLayoutDirection` (AppKit), `setLayoutDirection` and
  `setTextDirection` (Android), widget direction (GTK), `FlowDirection` (WinUI).
- Navigation push/pop animations and the iOS back swipe come from the left edge.
- The Skia renderer runs the Unicode bidirectional algorithm (`unicode-bidi`)
  and shapes each run in its direction; see [skia-renderer.md](skia-renderer.md).

Android templates already set `android:supportsRtl="true"`.

## Number and date formatting, ICU and app size

`Localizer.Culture` is a regular `CultureInfo`. Culture data needs globalization
support, so the DotNative build sets `InvariantGlobalization` by platform unless
your project sets it:

| Platform | Default | Notes |
|---|---|---|
| iOS, Mac Catalyst, macOS | `false` | NativeAOT links the system `libicucore`; no ICU data ships in the app. Measured on the Counter sample (osx-arm64): +358 KB linked executable (15.82 MB → 16.18 MB, about 2.3%), from `System.Globalization.Native` and managed culture code. |
| Android | `true` | Bionic NativeAOT cannot load the platform ICU on API 30 (minimum SDK). Set `<InvariantGlobalization>false</InvariantGlobalization>` only if you bundle ICU (`libicuuc`/`libicui18n` + data, about 30 MB uncompressed) or target API 31+ with a verified loader. |
| Windows, Linux | `true` | Set `false` to use the system NLS/ICU. |

With invariant globalization, strings, plural rules, language matching and RTL
detection still work (they don't use ICU); `Culture` falls back to the invariant
culture, so numbers and dates use invariant formatting.

## Sharing a localization service across sessions

A shell that assigns the same `LocalizationService` to multiple render hosts can keep the service alive across window recreation. Dispose each host on the UI thread when its session ends. The host removes its change subscription before native teardown, including after a failed flush. Disposing the host leaves the shared service available to other sessions. Accessing `RenderHost.Localization` after disposal throws `ObjectDisposedException`.
