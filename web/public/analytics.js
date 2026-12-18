// Basic consent mode. No Google requests until the visitor opts in.
(() => {
    if (!["dotnative.dev", "www.dotnative.dev"].includes(location.hostname)) return;
    // One empty same-origin request per document, independent of GA consent.
    fetch("/api/view", {
        method: "POST",
        credentials: "omit",
        referrerPolicy: "no-referrer",
        keepalive: true,
    }).catch(() => {});

    const id = document.querySelector('meta[name="ga4"]')?.content;
    if (!/^G-[A-Z0-9]{10}$/.test(id)) return;

    const key = "dotnative.analytics.v1";
    const banner = document.getElementById("analytics");
    const settings = document.getElementById("analytics-settings");
    const allowed = document.getElementById("analytics-allow");
    let active = false;
    function gtag() {
        window.dataLayer.push(arguments);
    }
    function enable() {
        if (active) return;
        active = true;
        window.dataLayer = window.dataLayer || [];
        window.gtag = gtag;
        gtag("consent", "default", {
            analytics_storage: "granted",
            ad_storage: "denied",
            ad_user_data: "denied",
            ad_personalization: "denied",
        });
        gtag("js", new Date());
        gtag("config", id, {
            allow_google_signals: false,
            allow_ad_personalization_signals: false,
            page_location: location.origin + location.pathname,
            page_referrer: document.referrer ? new URL(document.referrer).origin : "",
            cookie_domain: "dotnative.dev",
        });
        window.trackDotNative = (name, params) => gtag("event", name, params);
        const script = document.createElement("script");
        script.async = true;
        script.src = "https://www.googletagmanager.com/gtag/js?id=" + id;
        document.head.append(script);
    }

    function choose(accept) {
        try {
            localStorage.setItem(key, accept ? "yes" : "no");
        } catch { /* Apply this choice for the current page only. */ }
        banner.hidden = true;
        if (accept) enable();
        else if (active) {
            window["ga-disable-" + id] = true;
            for (const name of ["_ga", "_ga_" + id.slice(2)]) {
                document.cookie = name + "=; Domain=dotnative.dev; Path=/; Max-Age=0";
            }
            location.reload();
        }
    }

    settings.hidden = false;
    settings.onclick = () => {
        banner.hidden = false;
        allowed.focus({preventScroll: true});
    };
    allowed.onclick = () => choose(true);
    document.getElementById("analytics-decline").onclick = () => choose(false);
    document.addEventListener("click", (event) => {
        if (!active) return;
        const link = event.target.closest("a[href]");
        if (!link) return;
        if (link.hostname === "github.com") gtag("event", "visit_github");
        if (link.hostname === "docs.dotnative.dev") gtag("event", "visit_docs");
        if (link.hash === "#install") gtag("event", "view_install");
    });
    let choice;
    try { choice = localStorage.getItem(key); } catch { /* Storage blocked. */ }
    if (choice === "yes") enable();
    else if (choice !== "no") banner.hidden = false;
})();
