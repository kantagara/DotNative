"""Generate the guide pages, sitemap.xml and robots.txt from web/guides. Run with --check to verify them."""
import argparse
from html import escape
import json
from pathlib import Path
import re

root = Path(__file__).resolve().parent
public = root / "public"
origin = "https://dotnative.dev"
pages = {
    "how-to-choose-a-cross-platform-framework": (
        "How to choose a cross-platform UI framework | DotNative",
        "Choosing between Flutter, .NET MAUI, Avalonia, Uno and DotNative? Use a real file import to test native controls, plugin work and code reuse.",
        "Which framework should you choose for cross-platform development?",
        "mac",
    ),
    "dotnet-maui-alternatives": (
        ".NET MAUI alternatives for C# developers | DotNative",
        "Compare DotNative, .NET MAUI, Avalonia, Uno and Flutter by UI model, Linux support and code reuse. Inspect the source behind the mobile benchmarks.",
        "Choosing a .NET MAUI alternative",
        "mac",
    ),
    "csharp-native-mobile-apps": (
        "Build native iOS and Android apps in C# | DotNative",
        "Create a shared C# component, handle state and run it on iOS and Android with the .NET CLI. Includes platform requirements and a working example.",
        "Build native iOS and Android apps in C#",
        "ios",
    ),
    "csharp-cross-platform-desktop": (
        "Cross-platform C# desktop apps for Windows, macOS and Linux",
        "Run one C# desktop project on WinUI, AppKit and GTK4. Compare setup, preview and publishing commands for each platform with real app screenshots.",
        "One C# desktop app for Windows, macOS and Linux",
        "windows",
    ),
}
comparisons = {
    "dotnative-vs-flutter": (
        "DotNative vs Flutter | C# native views and Dart widgets",
        "Compare a button in Dart and C#, see how Pigeon and DotNative connect to platform SDKs, and decide what you can reuse from a .NET app.",
        "DotNative vs Flutter", "ios",
    ),
    "dotnative-vs-dotnet-maui": (
        "DotNative vs .NET MAUI | Handlers, Linux and startup time",
        "Compare AppKit and Mac Catalyst, plan a move from MAUI handlers to C# components and inspect startup measurements for the same seven screens.",
        "DotNative vs .NET MAUI", "mac",
    ),
    "dotnative-vs-avalonia": (
        "DotNative vs Avalonia | Desktop controls and mobile benchmarks",
        "Compare native desktop controls with Avalonia’s Skia rendering. See where each led in a shared iOS startup and scrolling test.",
        "DotNative vs Avalonia", "linux",
    ),
    "dotnative-vs-uno-platform": (
        "DotNative vs Uno Platform | WinUI, Skia and WebAssembly",
        "Trace a WinUI screen from Windows to Linux and the browser. See how Uno Platform 7 and DotNative handle controls, XAML reuse and deployment.",
        "DotNative vs Uno Platform", "windows",
    ),
}
pages.update(comparisons)
check = argparse.ArgumentParser()
check.add_argument("--check", action="store_true")
verify = check.parse_args().check
home = (public / "index.html").read_text()

def write(path, value):
    target = public / path
    if verify:
        if not target.is_file() or target.read_text() != value:
            raise SystemExit(f"{path} out of date. Run python3 web/build_guides.py")
    else:
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(value)

def url(slug):
    return f"{origin}/{slug}/"

def metadata(slug):
    title, desc, heading, photo = pages[slug]
    image = f"{origin}/tempo/{photo}.png"
    data = {"@context": "https://schema.org", "url": url(slug), "description": desc}
    data.update({"@type": "TechArticle", "headline": heading, "image": image,
                 "isPartOf": {"@type": "WebSite", "name": "DotNative", "url": origin + "/"}})
    tags = [f'<title>{escape(title)}</title>', f'<meta name="description" content="{escape(desc)}" />',
            f'<link rel="canonical" href="{url(slug)}" />']
    for prop, value in {"title": title, "description": desc, "url": url(slug),
                        "type": "article", "site_name": "DotNative",
                        "image": image, "image:alt": "Tempo sample app built with DotNative"}.items():
        tags.append(f'<meta property="og:{prop}" content="{escape(value)}" />')
    tags += ['<meta name="twitter:card" content="summary_large_image" />',
             f'<script type="application/ld+json">{json.dumps(data, ensure_ascii=False)}</script>']
    return "\n        ".join(tags)

def links(current):
    return "\n".join(f'<a href="/{slug}/">{page[2]} <span aria-hidden="true">→</span></a>'
                     for slug, page in pages.items() if slug != current and slug not in comparisons)

def comparison_links(current):
    items = "\n".join(f'<a href="/{slug}/">{page[2]} <span aria-hidden="true">→</span></a>'
                      for slug, page in comparisons.items() if slug != current)
    return f'<div role="navigation" class="framework-links" aria-label="Compare frameworks">\n{items}\n</div>'

footer = home[home.index('        <footer') :].replace('href="./"', 'href="/"').replace('src="mark.svg"', 'src="/mark.svg"')
ga = re.search(r'<meta name="ga4"[^>]+>', home)[0]
for slug, (_, _, heading, _) in pages.items():
    body = (root / "guides" / (slug + ".html")).read_text()
    write(slug + "/index.html", f'''<!doctype html>
<html lang="en">
    <head>
        <meta charset="utf-8" />
        <meta name="viewport" content="width=device-width,initial-scale=1" />
        {metadata(slug)}
        {ga}
        <link rel="icon" href="/mark.svg" />
        <script src="/theme.js"></script>
        <link rel="stylesheet" href="/guides.css?v=guides2" />
        <script defer src="/analytics.js?v=launch4"></script>
    </head>
    <body>
        <header class="wrap bar guide-header">
            <a class="brand" href="/"><img width="30" src="/mark.svg" alt="" />DotNative</a>
            <a href="https://docs.dotnative.dev/quickstart">Docs</a>
            <button id="theme" aria-label="Toggle color theme">◐</button>
        </header>
        <main class="wrap guide">
            <article>
                <div class="eyebrow"><a href="/">DotNative</a> / Guides</div>
                <h1>{heading}</h1>
{body}
                <a class="btn primary" href="/#install">Get started with DotNative →</a>
            </article>
            <aside class="guide-links" aria-label="Related guides">
                <h2>More guides</h2>
{links(slug)}
{comparison_links(slug)}
            </aside>
        </main>
{footer}''')
write("robots.txt", "User-agent: *\nAllow: /\n\nSitemap: " + origin + "/sitemap.xml\n")
write("sitemap.xml", '<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n'
      + "".join(f"  <url><loc>{page}</loc></url>\n" for page in [origin + "/", *map(url, pages)]) + "</urlset>\n")
