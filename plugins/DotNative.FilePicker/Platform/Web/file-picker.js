// The browser grants access to a File, never a local path. Open streams
// retain their own reference, independent of the PickedFile lifetime.
const files = new Map();
const streams = new Map();
let next = 1;
let pending;

export const pick = operation => choose(operation, false);
export const pickMany = operation => choose(operation, true);

function choose(operation, multiple) {
    if (pending) return Promise.reject(new Error("File picker already open"));
    return new Promise((resolve, reject) => {
        const input = document.createElement("input");
        input.type = "file";
        input.multiple = multiple;
        input.hidden = true;
        document.body.append(input);
        function finish(selection, error) {
            if (pending?.operation !== operation) return;
            pending = undefined;
            input.onchange = input.oncancel = null;
            input.remove();
            if (error) return reject(error);
            const ids = Array.from(selection ?? [], file => {
                const id = next++;
                files.set(id, file);
                return id;
            });
            resolve(multiple ? ids.join(",") : (ids[0] ?? 0));
        }
        pending = { operation, finish };
        input.onchange = () => finish(input.files);
        input.oncancel = () => finish();
        try {
            // Stay in the original user activation, before any await.
            if (navigator.userActivation && !navigator.userActivation.isActive)
                throw new Error("Open the file picker from a user action");
            input.click();
        } catch (error) {
            finish(null, error);
        }
    });
}

export function cancel(operation) {
    if (pending?.operation === operation) pending.finish();
}

export const name = id => files.get(id).name;
export const length = id => files.get(id).size;
export const release = id => files.delete(id);

export function open(id) {
    const file = files.get(id);
    if (!file) throw new Error("File released");
    const stream = next++;
    streams.set(stream, { file, offset: 0 });
    return stream;
}

export async function read(id, count) {
    if (!Number.isInteger(count) || count < 1 || count > 65536) throw new RangeError("Invalid read size");
    const stream = streams.get(id);
    if (!stream) throw new Error("Stream closed");
    const { file, offset } = stream;
    const chunk = await file.slice(offset, offset + count).arrayBuffer();
    stream.offset += chunk.byteLength;
    return chunk;
}

export const bytes = chunk => new Uint8Array(chunk);
export const close = id => streams.delete(id);
