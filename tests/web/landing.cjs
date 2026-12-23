const assert = require("node:assert/strict");
const { chromium } = require("playwright");

async function run() {
    const browser = await chromium.launch({ executablePath: process.env.CHROME });
    try {
        for (const width of [320, 390, 768, 820, 1024, 1440]) {
            const page = await browser.newPage({
                viewport: { width, height: 920 },
                colorScheme: width === 390 ? "dark" : "light",
                reducedMotion: "reduce",
            });
            await page.route("https://**", route => route.abort());
            await page.goto("http://127.0.0.1:4187");
            await page.locator(".test-link").click();
            assert.equal(new URL(page.url()).hash, "#performance");
            const scores = page.locator(".scores strong");
            assert.deepEqual(await scores.allInnerTexts(), ["0.5%", "0%"]);
            await page.getByRole("radio", { name: "New messages" }).check();
            assert.deepEqual(await scores.allInnerTexts(), ["4.3–4.4%", "4.9–5.2%"]);
            await page.locator(".results summary").click();
            assert.ok(await page.getByText("88 s", { exact: true }).isVisible());
            assert.ok(await page.locator(".results").evaluate(el => el.scrollWidth <= el.clientWidth));
            await page.getByRole("radio", { name: "Scrolling" }).check();
            assert.deepEqual(await scores.allInnerTexts(), ["0.5%", "0%"]);
            await page.close();
        }
    } finally {
        await browser.close();
    }
}

run().catch(error => { console.error(error); process.exitCode = 1; });
