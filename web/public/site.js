const byId = (id) => document.getElementById(id);
const version = document.querySelector('meta[name="release"]').content;
byId("version").textContent = "v" + version;
byId("version").parentElement.href += "/v" + version;
const targets = {
    iOS: [
        "Use an Apple Silicon Mac with Xcode and a booted iOS Simulator.",
        "",
    ],
    Android: [
        "Start an ARM64 emulator on Apple Silicon with Android SDK 36, NDK 29.0.14206865 and JDK 17. Point JAVA_HOME to JDK 17 if Gradle cannot find it. The Android NativeAOT path is experimental.",
        " -r linux-bionic-arm64 -p:DisableUnsupportedError=true",
    ],
    macOS: ["Install Xcode on an Apple Silicon Mac.", " -r osx-arm64"],
    Windows: [
        "Use Windows x64 with Visual Studio C++ desktop tools and the Windows SDK.",
        "",
    ],
    Linux: [
        "Install GTK 4.8 or newer (libgtk-4-1 on Ubuntu 24.04). Run in a graphical session.",
        "",
    ],
};
let selectedPlatform;
byId("skia").onchange = () => selectPlatform(selectedPlatform);
function selectPlatform(name) {
    const mobile = name === "iOS" || name === "Android";
    selectedPlatform = name;
    byId("renderer").hidden = !mobile;
    const skia = mobile && byId("skia").checked;
    const [requirements, flags] = targets[name];
    byId("requirements").textContent =
        "Start with the .NET 10 SDK. " + requirements;
    byId("commands").textContent =
        "dotnet new install DotNative.Templates@" +
        version +
        "\ndotnet new dotnative -n MyApp\ncd MyApp\ndotnet run" +
        flags;
    if (skia) {
        const target = name.toLowerCase();
        const gpu = name === "iOS" ? "Metal" : "OpenGL ES";
        byId("requirements").textContent =
            "Use .NET 10, the " +
            target +
            " workload, Rust and the matching mobile toolchain. " +
            requirements.replace(
                " The Android NativeAOT path is experimental.",
                "",
            ) +
            " SkiaSharp uses " +
            gpu +
            " with the managed runtime. NativeAOT and hot reload are unavailable.";
        byId("commands").textContent = [
            "dotnet new install DotNative.Templates@" + version,
            "dotnet new dotnative -n MyApp --renderer skia",
            "cd MyApp",
            "dotnet new tool-manifest",
            "dotnet tool install DotNative.Cli --version " + version,
            // RC.1 can import a second AppEntry.cs after NuGet restore.
            (version === "0.1.0-rc.1" ? "DotNativeDevelopment=true " : "") +
                "dotnet tool run dotnative run " +
                target +
                " --bindings --project . --renderer skia --runtime managed",
        ].join("\n");
    }
    for (const tab of byId("targets").children)
        tab.setAttribute("aria-pressed", tab.textContent === name);
}
for (const link of document.querySelectorAll("[data-os]")) {
    const button = document.createElement("button");
    button.textContent = link.dataset.os;
    button.onclick = link.onclick = () => selectPlatform(link.dataset.os);
    byId("targets").append(button);
}
selectPlatform(
    /Android/.test(navigator.userAgent)
        ? "Android"
        : /iPhone|iPad/.test(navigator.userAgent)
          ? "iOS"
          : /Win/.test(navigator.platform)
            ? "Windows"
            : /Linux/.test(navigator.platform)
              ? "Linux"
              : "macOS",
);
const count = byId("count");
function updateCount(value) {
    count.value = String(value);
    if (!window.matchMedia("(prefers-reduced-motion: reduce)").matches) {
        count.animate(
            [{ transform: "translateY(4px)", opacity: 0.65 }, { transform: "none", opacity: 1 }],
            { duration: 150, easing: "ease-out" },
        );
    }
}
byId("increment").onclick = () => updateCount(Number(count.value) + 1);
byId("decrement").onclick = () => updateCount(Number(count.value) - 1);
byId("reset-count").onclick = () => updateCount(0);

let timer;
for (const button of document.querySelectorAll("[data-copy]")) {
    button.onclick = async () => {
        const element = byId(button.dataset.copy);
        try {
            await navigator.clipboard.writeText(element.textContent);
            byId("status").textContent = "Copied to clipboard";
            if (button.dataset.copy === "commands") {
                window.trackDotNative?.("copy_install", {
                    platform_name: selectedPlatform,
                    renderer: !byId("renderer").hidden && byId("skia").checked ? "skia" : "native",
                });
            }
        } catch {
            window.getSelection().selectAllChildren(element);
            byId("status").textContent =
                "Text selected. Use your keyboard to copy.";
        }
        clearTimeout(timer);
        timer = setTimeout(() => (byId("status").textContent = ""), 2500);
    };
}
function menu(open) {
    byId("nav").classList.toggle("open", open);
    byId("menu").setAttribute("aria-expanded", open);
}
document.addEventListener("click", (event) =>
    menu(
        event.target === byId("menu") &&
            !byId("nav").classList.contains("open"),
    ),
);
document.addEventListener("keydown", (event) => {
    if (event.key === "Escape") menu(false);
});

// Switch the two native screenshots independently of the install target.
for (const button of document.querySelectorAll("[data-shot]")) {
    button.onclick = () => {
        const name = button.dataset.shot;
        const phone = name === "ios" || name === "android";
        const link = document.querySelector(phone ? ".shot.small" : ".shot.large");
        const image = link.querySelector("img");
        link.href = image.src = "tempo/" + name + ".png";
        image.alt = "Enlarge Tempo running on " + button.textContent;
        for (const option of button.parentElement.children)
            option.setAttribute("aria-pressed", String(option === button));
    };
}

const preview = byId("preview");
for (const shot of document.querySelectorAll(".shot")) {
    shot.onclick = (event) => {
        if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        const image = shot.querySelector("img");
        byId("preview-title").textContent = image.alt.replace("Enlarge ", "");
        preview.querySelector("img").src = image.src;
        preview.showModal();
    };
}
preview.querySelector("button").onclick = () => preview.close();
preview.onclick = (event) => {
    if (event.target === preview) preview.close();
};

// Tokenize the fixed plugin examples without parsing code as HTML.
function highlightPlugin(pre, source = pre.textContent) {
    const code = document.createElement("code");
    const tokens = /"[^"\n]*"|--[\w-]+|@?\w+(?:::\w+|\.\w+)*|[^\w"@-]+|./g;
    for (const match of source.matchAll(tokens)) {
        const word = match[0];
        const kind = /^(using|namespace|public|interface|fun|func|throws|protocol|class|virtual|default|dotnative|plugin|new|generate)$/.test(word)
            ? "keyword"
            : /^("|\d|--)/.test(word) ? "literal"
            : /^(NativeChannel|@MainActor)$/.test(word) ? "attribute"
            : source[match.index + word.length] === "(" ? "method"
            : /^(?:[A-Z]|bool$|string$|std::)/.test(word) ? "type"
            : null;
        if (!kind) {
            code.append(word);
            continue;
        }
        const token = document.createElement("span");
        token.className = "syntax-" + kind;
        token.textContent = word;
        code.append(token);
    }
    pre.replaceChildren(code);
}
for (const id of ["contract", "plugin-command", "generate-command"])
    highlightPlugin(byId(id));

// Excerpts from dotnative plugin generate for DeviceContract.cs.
const interfaces = {
    "Kotlin": "interface DeviceApi {\n    fun deviceModel(): String\n    fun hasCamera(): Boolean\n}",
    "Swift": "@MainActor protocol DeviceApi: AnyObject {\n  func deviceModel() throws -> String\n  func hasCamera() throws -> Bool\n}",
    "C++": "class DeviceApi {\npublic:\n  virtual ~DeviceApi() = default;\n  virtual std::string deviceModel() = 0;\n  virtual bool hasCamera() = 0;\n};"
};
function showHost(folder) {
    const [language, extension] = {
        Android: ["Kotlin", "kt"], iOS: ["Swift", "swift"], Mac: ["Swift", "swift"],
        Windows: ["C++", "hpp"], Linux: ["C++", "hpp"],
    }[folder];
    for (const button of document.querySelectorAll("[data-folder]"))
        button.setAttribute("aria-pressed", button.dataset.folder === folder);
    byId("host-path").textContent = language + " · " + folder;
    byId("host-note").textContent = "Generated interface excerpt. Keep your implementation in a separate file.";
    byId("handler-path").textContent = "Platform/" + folder + "/Trail.Device.Contracts.g." + extension;
    highlightPlugin(byId("handler"), interfaces[language]);
}
for (const button of document.querySelectorAll("[data-folder]"))
    button.onclick = () => showHost(button.dataset.folder);
showHost("Android");

// Keep the conversation still until the visitor requests playback.
const film = byId("cove-film");
const play = byId("cove-play");
function updatePlayback() {
    play.textContent = film.paused ? (film.ended ? "Replay demo" : "Play demo") : "Pause demo";
    play.classList.toggle("playing", !film.paused);
}
play.onclick = () => {
    if (film.paused) film.play().catch(() => { film.controls = true; });
    else film.pause();
};
film.addEventListener("play", updatePlayback);
film.addEventListener("pause", updatePlayback);
film.addEventListener("ended", updatePlayback);
film.controls = false;
play.hidden = false;

// Preserve links to the individual examples from earlier versions of the site.
function revealExample() {
    const section = byId(location.hash.slice(1));
    if (section?.matches("#examples details")) section.open = true;
}
window.addEventListener("hashchange", revealExample);
revealExample();
