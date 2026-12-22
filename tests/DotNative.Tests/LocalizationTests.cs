using System.Globalization;
using DotNative;

internal static class LocalizationTests
{
    public static void Run()
    {
        Plurals();
        Catalogs();
        Rendering();
        SharedServiceReleasesDisposedHosts();
        Wire();
    }

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.NoInlining
    )]
    private static WeakReference RetireHost(LocalizationService service)
    {
        var dispatcher = new Dispatcher();
        var host = new RenderHost(
            new Builder(_ => new Text("retired")),
            dispatcher,
            new NativeModel()
        )
        {
            Localization = service,
        };
        dispatcher.Drain();
        host.Dispose();
        host.Dispose();
        return new WeakReference(host);
    }

    private static void SharedServiceReleasesDisposedHosts()
    {
        var service = new LocalizationService();
        var retired = Enumerable.Range(0, 64).Select(_ => RetireHost(service)).ToArray();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int retained = retired.Count(r => r.IsAlive);
        GC.KeepAlive(service);
        Require(retained == 0, $"Shared localization retained {retained} disposed hosts.");
    }

    private static void Plurals()
    {
        (string Language, decimal Number, PluralCategory Expected)[] cases =
        [
            ("en", 1, PluralCategory.One),
            ("en", 0, PluralCategory.Other),
            ("en", 2, PluralCategory.Other),
            ("en-US", 1.0m, PluralCategory.Other),
            ("de", 1, PluralCategory.One),
            ("de", 21, PluralCategory.Other),
            ("fr", 0, PluralCategory.One),
            ("fr", 1.5m, PluralCategory.One),
            ("fr", 2, PluralCategory.Other),
            ("fr", 1_000_000, PluralCategory.Many),
            ("sr-Latn", 1, PluralCategory.One),
            ("sr-Cyrl-RS", 21, PluralCategory.One),
            ("sr", 11, PluralCategory.Other),
            ("sr-Latn", 3, PluralCategory.Few),
            ("sr-Cyrl", 24, PluralCategory.Few),
            ("sr", 13, PluralCategory.Other),
            ("sr", 5, PluralCategory.Other),
            ("sr", 0.1m, PluralCategory.One),
            ("sr", 1.2m, PluralCategory.Few),
            ("hr", 2, PluralCategory.Few),
            ("ru", 1, PluralCategory.One),
            ("ru", 21, PluralCategory.One),
            ("ru", 11, PluralCategory.Many),
            ("ru", 2, PluralCategory.Few),
            ("ru", 14, PluralCategory.Many),
            ("ru", 5, PluralCategory.Many),
            ("ru", 1.5m, PluralCategory.Other),
            ("pl", 1, PluralCategory.One),
            ("pl", 22, PluralCategory.Few),
            ("pl", 12, PluralCategory.Many),
            ("pl", 21, PluralCategory.Many),
            ("pl", 0, PluralCategory.Many),
            ("pl", 0.5m, PluralCategory.Other),
            ("ar", 0, PluralCategory.Zero),
            ("ar-EG", 1, PluralCategory.One),
            ("ar", 2, PluralCategory.Two),
            ("ar", 3, PluralCategory.Few),
            ("ar", 110, PluralCategory.Few),
            ("ar", 11, PluralCategory.Many),
            ("ar", 99, PluralCategory.Many),
            ("ar", 100, PluralCategory.Other),
            ("ar", 2.5m, PluralCategory.Other),
            ("ja", 1, PluralCategory.Other),
            ("he", 2, PluralCategory.Two),
            ("cs", 3, PluralCategory.Few),
        ];
        foreach (var (language, number, expected) in cases)
        {
            var actual = PluralRules.Select(language, number);
            Require(actual == expected, $"plural {language} {number}: {actual} != {expected}");
        }
        Require(PluralRules.Select("ru", -21) == PluralCategory.One, "negative numbers use |n|");
    }

    private static void Catalogs()
    {
        var catalog = StringCatalog
            .CreateBuilder("en")
            .AddJson(
                "en",
                """
                {
                  // comments and trailing commas are accepted
                  "hello": "Hello, {0}!",
                  "items": { "one": "{0} item", "other": "{0} items" },
                  "settings": { "title": "Settings", "nested": { "deep": "Deep" } },
                  "onlyEnglish": "English",
                }
                """
            )
            .AddJson(
                "sr_latn",
                """{ "hello": "Zdravo, {0}!", "items": { "one": "{0} stavka", "few": "{0} stavke", "other": "{0} stavki" } }"""
            )
            .AddJson(
                "sr-Cyrl",
                """{ "hello": "Здраво, {0}!", "items": { "one": "{0} ставка", "few": "{0} ставке", "other": "{0} ставки" } }"""
            )
            .AddJson(
                "ar",
                """{ "hello": "مرحبا {0}", "items": { "zero": "لا عناصر", "one": "عنصر واحد", "two": "عنصران", "few": "{0} عناصر", "many": "{0} عنصرًا", "other": "{0} عنصر" } }"""
            )
            .Build();
        Require(catalog.Languages.Count == 4, "four tables");
        var localization = new LocalizationService
        {
            ApplyToCurrentThread = false,
            Strings = catalog,
        };
        localization.ReportSystemLocale(
            new SystemLocale("sr-Latn-RS", ["sr-Latn-RS", "en"], FlowDirection.LeftToRight)
        );
        var t = localization.Current;
        Require(t.Language == "sr-Latn-RS", "preferred language with a parent table is selected");
        Require(t.Format("hello", "Ana") == "Zdravo, Ana!", "sr-Latn-RS falls back to sr-Latn");
        Require(
            t.Plural("items", 3) == "3 stavke" && t.Plural("items", 21) == "21 stavka",
            "Serbian plurals"
        );
        Require(t.Plural("items", 5) == "5 stavki", "Serbian other");
        Require(t["onlyEnglish"] == "English", "default language fallback");
        Require(t["settings.nested.deep"] == "Deep", "groups flatten with dots");
        Require(
            t["missing.key"] == "missing.key" && !t.Contains("missing.key"),
            "missing key returns key"
        );
        Require(t.Direction == FlowDirection.LeftToRight, "Serbian is LTR");

        localization.SetLanguage("sr-Cyrl");
        Require(localization.Current.Plural("items", 2) == "2 ставке", "Cyrillic table");

        localization.SetLanguage("ar");
        var arabic = localization.Current;
        Require(arabic.IsRightToLeft, "Arabic is RTL");
        Require(
            arabic.Plural("items", 0) == "لا عناصر" && arabic.Plural("items", 2) == "عنصران",
            "Arabic zero/two"
        );
        Require(
            arabic.Plural("items", 11) == "11 عنصرًا" && arabic.Plural("items", 100) == "100 عنصر",
            "Arabic many/other"
        );

        localization.SetLanguage(null);
        localization.ReportSystemLocale(
            new SystemLocale("de-DE", ["de-DE", "fr"], FlowDirection.LeftToRight)
        );
        Require(
            localization.Current.Language == "en",
            "unsupported preferred languages use the default"
        );
        Require(
            localization.Current.Culture.Name is "de-DE" or "",
            "formatting follows the region (or invariant)"
        );

        localization.SetDirection(FlowDirection.RightToLeft);
        Require(localization.Current.IsRightToLeft, "direction override");
        localization.SetDirection(FlowDirection.Inherit);
        Require(!localization.Current.IsRightToLeft, "direction override cleared");

        Throws<FormatException>(() => StringCatalog.CreateBuilder().AddJson("en", "[1]"));
        Throws<FormatException>(() => StringCatalog.CreateBuilder().AddJson("en", """{"a": 1}"""));
        Throws<FormatException>(() =>
            StringCatalog.CreateBuilder().AddJson("en", """{"a": "b"} x""")
        );
        Throws<FormatException>(() => StringCatalog.CreateBuilder().AddJson("en", """{"a": "b\"""));
        Throws<ArgumentException>(() => StringCatalog.CreateBuilder().AddJson("not a tag", "{}"));
        Throws<ArgumentException>(() => localization.SetLanguage("bad tag"));
        // A plural object without "other" is a group, not a plural entry.
        var group = StringCatalog.CreateBuilder().AddJson("en", """{"a": {"one": "x"}}""").Build();
        Require(
            group.TryGet("en", "a.one", out var one) && one.ToString() == "x",
            "non-plural object is a group"
        );

        var embedded = StringCatalog.FromEmbeddedResources(typeof(LocalizationTests).Assembly);
        Require(embedded.Languages.Count == 2, "embedded tables found");
        Require(
            embedded.TryGet("sr-Latn", "greeting", out var greeting)
                && greeting.ToString() == "Zdravo",
            "embedded Serbian"
        );

        Require(LanguageTag.Normalize("sr_latn_rs.UTF-8") == "sr-Latn-RS", "tag normalization");
        Require(
            LanguageTag.IsRightToLeft("fa-IR")
                && LanguageTag.IsRightToLeft("pa-Arab")
                && !LanguageTag.IsRightToLeft("sr-Cyrl"),
            "RTL detection"
        );
        Require(
            SystemLocale.Parse("ar-EG\nar\nen", 3) is null && SystemLocale.Parse("\n", 1) is null,
            "malformed reports rejected"
        );
    }

    private static void Rendering()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var catalog = StringCatalog
            .CreateBuilder("en")
            .AddJson(
                "en",
                """{ "title": "Messages", "count": { "one": "{0} message", "other": "{0} messages" } }"""
            )
            .AddJson(
                "ar",
                """{ "title": "الرسائل", "count": { "zero": "لا رسائل", "one": "رسالة", "two": "رسالتان", "few": "{0} رسائل", "many": "{0} رسالة", "other": "{0} رسالة" } }"""
            )
            .AddJson(
                "sr-Latn",
                """{ "title": "Poruke", "count": { "one": "{0} poruka", "few": "{0} poruke", "other": "{0} poruka" } }"""
            )
            .Build();
        int builds = 0;
        using var host = new RenderHost(
            new Builder(context =>
            {
                builds++;
                var t = Localizer.Of(context);
                return new VStack(
                    new Text(t["title"]),
                    new Text(t.Plural("count", 3)),
                    new Icon(IconName.Info).MirrorInRtl(),
                    new Icon(IconName.Star)
                );
            }),
            dispatcher,
            native
        );
        var localization = new LocalizationService
        {
            ApplyToCurrentThread = false,
            Strings = catalog,
        };
        localization.ReportSystemLocale(
            new SystemLocale("en-US", ["en-US"], FlowDirection.LeftToRight)
        );
        host.Localization = localization;
        host.RenderNow();
        Require(native.Find("Messages") != 0 && native.Find("3 messages") != 0, "English render");
        Require(
            native.BaseDirection == 1 && native.DirectionWrites == 0,
            "LTR is the native default"
        );
        var icons = native.Nodes.Where(n => n.Value.Kind == 9).OrderBy(n => n.Key).ToArray();
        Require(
            icons[0].Value.MirrorInRtl && !icons[1].Value.MirrorInRtl,
            "mirroring opt-in written once"
        );

        // Platform locale event (id 0, kind 56): Arabic UI, Egyptian formatting, RTL.
        host.DispatchInput(0, NativeEventKind.LocaleChanged, 2, "ar-EG\nar-EG\nen-US");
        dispatcher.Drain();
        Require(
            native.Find("الرسائل") != 0 && native.Find("3 رسائل") != 0,
            "Arabic render after locale event"
        );
        Require(
            native.BaseDirection == 2 && native.DirectionWrites == 1,
            "RTL base direction written"
        );
        Require(localization.System.Locale == "ar-EG", "system report stored");

        // Duplicate and malformed reports do not re-render.
        int before = builds;
        host.DispatchInput(0, NativeEventKind.LocaleChanged, 2, "ar-EG\nar-EG\nen-US");
        host.DispatchInput(0, NativeEventKind.LocaleChanged, 7, "ar-EG");
        host.DispatchInput(0, NativeEventKind.LocaleChanged, 1, "");
        dispatcher.Drain();
        Require(
            builds == before && native.DirectionWrites == 1,
            "unchanged/malformed reports ignored"
        );

        // Runtime language switch re-renders and restores LTR.
        localization.SetLanguage("sr-Latn");
        dispatcher.Drain();
        Require(
            native.Find("Poruke") != 0 && native.Find("3 poruke") != 0,
            "Serbian render after switch"
        );
        Require(native.BaseDirection == 1 && native.DirectionWrites == 2, "LTR restored");

        // A subtree can use another language.
        var native2 = new NativeModel();
        using var scoped = new RenderHost(
            new Builder(_ => new LocaleScope(
                "ar",
                new Builder(c => new Text(Localizer.Of(c)["title"]))
            )),
            dispatcher,
            native2
        );
        scoped.Localization = new LocalizationService
        {
            ApplyToCurrentThread = false,
            Strings = catalog,
        };
        scoped.RenderNow();
        Require(native2.Find("الرسائل") != 0, "LocaleScope overrides the language");
    }

    private static void Wire()
    {
        var buffer = new CommandBuffer();
        buffer.SetLayoutDirection(0, FlowDirection.RightToLeft);
        buffer.SetMirrorInRtl(7, true);
        var bytes = buffer.WrittenSpan.ToArray();
        Require(
            bytes[16..]
                .SequenceEqual(
                    new byte[] { 75, 5, 0, 0, 0, 0, 0, 0, 0, 2, 76, 5, 0, 0, 0, 7, 0, 0, 0, 1 }
                ),
            "opcode 75/76 golden bytes"
        );
        Throws<ArgumentOutOfRangeException>(() => buffer.SetLayoutDirection(0, (FlowDirection)3));
        Throws<ArgumentOutOfRangeException>(() => buffer.SetMirrorInRtl(0, true));
        _ = CultureInfo.InvariantCulture;
    }

    private static void Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static void Require(bool value, string message)
    {
        if (!value)
            throw new Exception("Localization: " + message);
    }
}
