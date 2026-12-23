# Cove Studio

This is the portable C# UI from the [Redmi A3 recording](../../web/public/cove/redmi.mp4).
It uses a local script, five pixel avatars and two lighthouse illustrations.
You can send a local reply and toggle reactions. Restarting resets the conversation.

Follow [Build the Cove group chat](../../docs/cove.md) for the template, embedded
resource names and Android settings. Keep the generated project outside this
folder. The recording used native controls and RC7 on 32-bit Android.
For RC6 on a supported target, omit the line setting `EndTolerance` in the copy.

The [shared-core sample](../SharedCoreDemo/README.md) covers Rust and network
integration separately. This screen uses no backend, authentication or storage.
