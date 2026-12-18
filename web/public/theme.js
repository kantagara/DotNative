// Resolve the palette before styles load so a saved choice never flashes.
(() => {
    const system = matchMedia("(prefers-color-scheme: dark)");
    const root = document.documentElement;
    let saved;
    try {
        saved = localStorage.getItem("dotnative-theme");
    } catch {}
    function apply() {
        root.dataset.theme = saved || (system.matches ? "dark" : "light");
        const toggle = document.getElementById("theme");
        if (toggle) {
            const label =
                root.dataset.theme === "dark"
                    ? "Switch to light theme"
                    : "Switch to dark theme";
            toggle.setAttribute("aria-label", label);
            toggle.title = label;
        }
    }
    apply();
    system.addEventListener("change", apply);
    document.addEventListener("DOMContentLoaded", () => {
        apply();
        document.getElementById("theme").onclick = () => {
            saved = root.dataset.theme === "dark" ? "light" : "dark";
            try {
                localStorage.setItem("dotnative-theme", saved);
            } catch {}
            apply();
        };
    });
})();
