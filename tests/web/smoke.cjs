const assert = require("node:assert/strict");
const { chromium, webkit } = require("playwright");

async function run() {
    const browser = process.env.BROWSER === "webkit"
        ? await webkit.launch({ executablePath: process.env.WEBKIT })
        : await chromium.launch({ executablePath: process.env.CHROME });
    try {
        const page = await browser.newPage({ viewport: { width: 920, height: 740 } });
        page.setDefaultTimeout(10000);
        const errors = [];
        page.on("pageerror", error => { errors.push(error.message); console.error(error); });
        await page.goto(process.argv[2] || "http://127.0.0.1:8142");
        const button = name => page.getByRole("button", { name, exact: true });
        const expectText = text => page.getByRole("main").getByText(text, { exact: true }).waitFor();
        await expectText("Count: 0");
        const increment = button("Increment");
        const before = await increment.boundingBox();
        await increment.click();
        await expectText("Count: 1");
        // WebKit does not focus buttons on a pointer click by default.
        await increment.focus();
        await page.keyboard.press("Enter");
        await expectText("Count: 2");
        await page.setViewportSize({ width: 390, height: 844 });
        await page.waitForFunction(width => document.querySelector("button").offsetWidth < width, before.width);
        await button("Reset").click();
        const requests = [];
        page.on("request", request => requests.push(request.url()));
        async function choose() {
            const event = page.waitForEvent("filechooser");
            await button("Choose file").click();
            return await event;
        }
        async function verify(name, buffer) {
            let hash = 2166136261;
            for (const byte of buffer) hash = Math.imul(hash ^ byte, 16777619) >>> 0;
            const chooser = await choose();
            await chooser.setFiles({ name, mimeType: "application/octet-stream", buffer });
            const hex = hash.toString(16).padStart(8, "0");
            await expectText(name + " · " + buffer.length + " bytes · FNV-1a " + hex);
            assert.equal(await page.locator("input[type=file]").count(), 0);
        }
        await verify("empty.txt", Buffer.alloc(0));
        const cancelled = await choose();
        await cancelled.element().dispatchEvent("cancel");
        await expectText("Selection cancelled");
        const data = Buffer.alloc(131089);
        for (let i = 0; i < data.length; i++) data[i] = (i * 31 + (i >> 16)) & 255;
        await verify("račun.bin", data);
        await verify("račun.bin", data);
        const multiple = page.waitForEvent("filechooser");
        await button("Choose files").click();
        const batch = await multiple;
        assert.equal(batch.isMultiple(), true);
        await batch.setFiles([
            { name: "α.txt", mimeType: "text/plain", buffer: Buffer.from("abc") },
            { name: "β.bin", mimeType: "application/octet-stream", buffer: data },
        ]);
        await expectText("2 files · 131092 bytes");
        assert.equal(await page.locator("input[type=file]").count(), 0);
        assert.deepEqual(requests, []);
        await expectText("Count: 0");
        if (process.env.SCREENSHOT) await page.screenshot({ path: process.env.SCREENSHOT });
        assert.deepEqual(errors, []);
        console.log("Web smoke passed");
    } finally {
        await browser.close();
    }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
