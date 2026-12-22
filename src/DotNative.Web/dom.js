const color = value => "#" + (value >>> 0).toString(16).padStart(8, "0");
const px = value => value + "px";
const tags = { 1: "div", 2: "span", 3: "button" };

export async function mount(runtime, root) {
    const { DotNative: { Web: { BrowserHost: host } } } =
        await runtime.getAssemblyExports("DotNative.Web.dll");
    const nodes = new Map([[0, root]]);
    const positions = new Map();
    const decoder = new TextDecoder();
    const read = (ptr, len) => decoder.decode(new Uint8Array(wasm.memory.buffer, ptr, len));
    const textStyle = { font: "inherit", whiteSpace: "pre-wrap", overflowWrap: "anywhere" };
    const probe = document.createElement("span");
    Object.assign(probe.style, textStyle, { position: "absolute", visibility: "hidden", width: "max-content" });
    probe.setAttribute("aria-hidden", "true");
    document.body.append(probe);

    function measure(ptr, len, size, width, height) {
        probe.style.fontSize = px(size);
        probe.style.maxWidth = Number.isFinite(width) ? px(width) : "none";
        probe.textContent = read(ptr, len);
        const box = probe.getBoundingClientRect();
        probe.textContent = "";
        new DataView(wasm.memory.buffer).setFloat32(height, Math.ceil(box.height), true);
        return Math.ceil(box.width);
    }

    function present(id, parent, kind, x, y, w, h, ptr, len, size, radius, fg, bg, opacity, enabled, padding) {
        const tag = tags[kind];
        if (!tag) throw new Error("Unsupported DotNative control " + kind);
        let el = nodes.get(id);
        if (el?.localName !== tag) {
            el?.remove();
            el = document.createElement(tag);
            nodes.set(id, el);
            Object.assign(el.style, textStyle, { position: "absolute", boxSizing: "border-box", border: "none" });
            if (kind === 3) {
                el.type = "button";
                el.onclick = () => host.Click(id);
            }
        }
        positions.set(id, 0);
        const container = nodes.get(parent);
        const index = positions.get(parent);
        positions.set(parent, index + 1);
        const next = container.children.item(index);
        if (next !== el) container.insertBefore(el, next);

        Object.assign(el.style, {
            left: px(x), top: px(y), width: px(w), height: px(h), opacity,
            fontSize: px(size), borderRadius: px(radius), color: color(fg), backgroundColor: color(bg)
        });
        if (kind === 1) return;
        const [l, t, r, b] = new Float32Array(wasm.memory.buffer, padding, 4);
        el.style.padding = [t, r, b, l].map(px).join(" ");
        const text = read(ptr, len);
        if (el.textContent !== text) el.textContent = text;
        if (kind === 3) {
            el.disabled = !enabled;
            el.style.cursor = enabled ? "pointer" : "default";
        }
    }

    const response = await fetch(new URL("./layout.wasm", import.meta.url));
    if (!response.ok) throw new Error("Failed to load DotNative layout");
    const { instance } = await WebAssembly.instantiate(await response.arrayBuffer(), { dom: { measure, present } });
    const wasm = instance.exports;
    runtime.setModuleImports("dotnative.dom", {
        schedule: () => queueMicrotask(() => host.Dispatch()),
        flush(bytes) {
            const ptr = wasm.reserve(bytes.length);
            if (!ptr) throw new RangeError("Invalid DotNative command length");
            new Uint8Array(wasm.memory.buffer, ptr, bytes.length).set(bytes);
            positions.clear();
            positions.set(0, 0);
            if (wasm.flush()) throw new Error("DotNative layout failed");
            for (const [id, el] of nodes) {
                if (!positions.has(id)) {
                    el.remove();
                    nodes.delete(id);
                }
            }
        }
    });
    await runtime.runMain();
    new ResizeObserver(() => host.Resize(root.clientWidth, root.clientHeight)).observe(root);
}
