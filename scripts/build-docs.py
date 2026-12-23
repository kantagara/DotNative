"""Regenerate Mintlify guide pages and public C# signatures from this checkout."""
import json
import re
import subprocess
import tempfile
from pathlib import Path
from urllib.parse import urljoin

root = Path(__file__).resolve().parents[1]
site = root / "mintlify"
groups = {
    "Start here": "index quickstart packages migration platform-support",
    "Build an app": "components startup-and-di cove chat-scroll shared-core core-interop navigation adaptive-navigation navigation-headers hot-reload",
    "Widgets": "gallery native-controls text-input wheel-picker virtual-lists nested-scrolling gestures",
    "Design": "theming styling-capabilities accessibility-semantics localization",
    "Platforms": "platforms desktop-preview desktop-menus platform-bindings skia-renderer",
    "Plugins": "plugin-authoring plugin-channels plugin-permissions native-plugin-packages",
    "Ship and test": "mobile-release android-app-thread crash-symbolication runtime-interaction-tests local-ci",
    "Under the hood": "architecture incremental-rendering protocol",
}
manual = {"index", "quickstart", "packages", "migration", "components", "core-interop", "shared-core", "gallery", "platforms"}
pages = {key for items in groups.values() for key in items.split()}
repo = "https://github.com/kantagara/DotNative/blob/main/docs/"
titles = {
    "cove": "Build Cove", "chat-scroll": "Chat scroll exercise",
    "platform-support": "Support matrix", "startup-and-di": "Startup and DI",
    "navigation": "Routes and modals", "adaptive-navigation": "Adaptive navigation",
    "navigation-headers": "Navigation headers", "hot-reload": "Hot reload",
    "native-controls": "Pickers, dialogs and WebView", "virtual-lists": "Virtual lists",
    "gestures": "Gestures and refresh", "localization": "Localization and RTL",
    "desktop-preview": "Windows and Linux", "skia-renderer": "SkiaSharp",
    "plugin-authoring": "Write a plugin", "platform-bindings": ".NET bindings",
    "mobile-release": "Sign an IPA or AAB", "crash-symbolication": "Read crash reports",
    "platforms": "Platform projects", "protocol": "Wire protocol",
}

def link(m):
    path = m[1]
    if path.startswith(("#", "https:", "http:", "mailto:", "/")):
        return m[0]
    file, _, fragment = path.partition("#")
    dest = Path(file).stem
    if dest in pages and file.endswith(".md"):
        return "](/" + dest + (("#" + fragment) if fragment else "") + ")"
    return "](" + urljoin(repo, path) + ")"

def convert(body):
    # Keep code literal. Escape C# generics and braces in prose for MDX.
    result = []
    fence = False
    for line in body.splitlines():
        if line.lstrip().startswith("```"):
            fence = not fence
        elif not fence:
            parts = line.split("`")
            for i in range(0,len(parts),2):
                parts[i] = re.sub(r"\]\(([^ )]+)\)", link, parts[i]).replace("<","&lt;").replace("{","&#123;").replace("}","&#125;")
            line = "`".join(parts)
        result.append(line.rstrip())
    return "\n".join(result).strip()

def write(name, title, text):
    path = site / (name + ".mdx")
    path.parent.mkdir(parents=True, exist_ok=True)
    header = "---\ntitle: " + json.dumps(title,ensure_ascii=False)
    if name in titles:
        header += "\nsidebarTitle: " + json.dumps(titles[name])
    path.write_text(header+"\n---\n\n"+text.strip()+"\n")

for key in sorted(pages - manual):
    title, body = (root / "docs" / (key+".md")).read_text().split("\n",1)
    write(key, title.removeprefix("# "), convert(body))

with tempfile.TemporaryDirectory() as tmp:
    api = Path(tmp)/"api.json"
    subprocess.run(["dotnet","run","--project","web/reference","-c","Release","--",str(api)],cwd=root,check=True)
    types = json.loads(api.read_text())
references = []
for start,end in ["AC","DG","HL","MP","QS","TZ"]:
    name = f"reference/{start.lower()}-{end.lower()}"
    references.append(name)
    rows = ["Declared members of `DotNative.dll`. Inherited members are listed on the base type. Use the search box to find a method or type.\n"]
    for t in types:
        if not start <= t["name"][0].upper() <= end: continue
        bases = [n for n in [t["parent"], *t["interfaces"]] if n and n not in ("object","Enum","ValueType")]
        rows += ["## `"+t["name"]+"`", "", "`"+t["ns"]+"` · "+t["kind"]]
        if bases: rows.append("\nExtends or implements "+", ".join("`"+n+"`" for n in bases))
        if t["members"]: rows += ["", "```csharp",*t["members"],"```"]
        rows.append("")
    write(name, f"Core API · {start}–{end}","\n".join(rows))
groups["C# reference"]=" ".join(references)
cfg=site/"docs.json"
config=json.loads(cfg.read_text())
config["navigation"]={"groups":[{"group":g,"pages":p.split()} for g,p in groups.items()]}
cfg.write_text(json.dumps(config,indent=2)+"\n")
print(len(types),"public types")
