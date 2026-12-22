# Cove Live · one chat room across devices

The [Axum server](server/src/main.rs) runs on one computer. Every client uses the [Rust worker](core/src/live.rs) for HTTP, WebSocket, retry and state. The DotNative app still uses the same C# bridge and view. The terminal can join the same room.

Use a trusted private LAN and disposable messages. HTTP and WebSocket traffic travels in cleartext, including the shared room key. Builds and local Cargo artifacts contain the key. Anyone with it can read the room and claim any display name. Keep the server off the public internet. There are no accounts, persistent storage, push notifications or end-to-end encryption.

## Try a two-client demo on one Mac

On Apple Silicon with the [sample prerequisites](README.md#run-with-the-dotnative-cli), Python 3 and OpenSSL, run from the repository root

~~~sh
Samples/SharedCoreDemo/demo-mac.sh
~~~

Once the terminal shows **Online**, type `send 0 Hello from Rust!` and press Return. Watch the message arrive in Cove, then reply in the Mac window. The terminal prints the reply. Type `quit` in the terminal to close both clients and the server.

The script uses an ephemeral loopback port and a new room key. It ignores existing LAN settings. The Rust CLI joins as Relay and the NativeAOT app joins as Mac. Both builds contain the disposable credentials. Use [the offline ZIP](README.md#package-the-offline-demo-on-apple-silicon) for a local demo without a room.

## Verify delivery locally

From the repository root on macOS or Linux with the pinned Rust and .NET SDKs, Bash and OpenSSL, run

~~~sh
Samples/SharedCoreDemo/live-tests/run.sh
~~~

The script starts a temporary loopback server with its own port, key and Cargo target directory. Two independent Rust workers use the same display name and the same generated bindings and C# bridge as the app. One posts 18,000 numbered UTF-8 messages. Each batch waits for callbacks and checks the ordered payloads on both connections. The batch size of 32 fits the outbox and the 40-message snapshot. After both clients shut down, a new client checks the cursor and the final 40 messages from HTTP history.

This is a correctness check with backpressure. It does not measure UI rendering, throughput or phone performance. The private Cove live delivery workflow runs it on Linux for changes to the transport, bindings, bridge or test on `codex/rc6`.

## Start the server

Run from the repository root. Use the [sample prerequisites](README.md#run-with-the-dotnative-cli) for each client. Choose the server computer's reachable LAN IPv4 address and a free TCP port. Phones need a route to that address, typically through the same Wi-Fi. A USB deployment cable alone does not provide that route.

~~~sh
export COVE_SERVER=192.168.1.20:8787
export COVE_KEY=$(openssl rand -hex 24)
cargo run --locked --manifest-path Samples/SharedCoreDemo/Cargo.toml -p cove-server
~~~

Allow inbound TCP on the chosen port for the private network. The server prints the bound address and sequence number and author for each accepted post. Ctrl+C ends the room. Restart with the same address and key to reconnect existing builds to an empty room.

## Join from a device

Set the **same** COVE_SERVER and COVE_KEY in each build shell. Generate the key only once. One way to share the environment locally is to export both values before starting the server and run the server in the background with `&` in that shell. Transfer the key privately to a separate Linux build host.

Run the matching command per device. The name identifies your own bubbles, so use distinct names with 1–24 ASCII letters, digits or hyphens. The macOS and iPhone builds run on the Mac. For the iPhone set PHONE_ID and DOTNATIVE_APPLE_TEAM as in the [device instructions](README.md). Allow Local Network access when prompted. A denied permission can be changed in Settings under Privacy & Security → Local Network. The Android build declares INTERNET. Linux uses GTK 4.

~~~sh
unset COVE_WORKLOAD
app=Samples/SharedCoreDemo/dotnative-app
COVE_NAME=Mac dotnet run --project tools/DotNative.Cli -- run mac --bindings --project "$app"
COVE_NAME=iPhone dotnet run --project tools/DotNative.Cli -- run ios --bindings --project "$app" --device "$PHONE_ID" --team "$DOTNATIVE_APPLE_TEAM"
COVE_NAME=Android dotnet run --project tools/DotNative.Cli -- run android --bindings --release --project "$app"
COVE_NAME=Linux dotnet run --project tools/DotNative.Cli -- run linux --bindings --project "$app"
~~~

Confirm that the title says **Cove Live** and the status reads **Online**. Send a short message from each device. The author appears in the bubble. Close one client, send from a second, then reopen the first to check history. If a client stays offline, check network access, the server log, the shared key and Wi-Fi client isolation.

For a terminal participant, wait for Online and enter `send 0 Hello`, then `list`.

~~~sh
COVE_NAME=Terminal cargo run --locked --manifest-path Samples/SharedCoreDemo/Cargo.toml -p cove-cli --features cove/live
~~~

For the original simulation or benchmarks, run `unset COVE_SERVER COVE_KEY COVE_NAME` before rebuilding. The default app build omits the live dependencies.

## Delivery and limits

- Both `GET /history` and the `/live` WebSocket upgrade require `Authorization: Bearer <room key>`. The server subscribes the socket before returning the upgrade. The worker then fetches history over HTTP. It skips overlapping sequence numbers and reconnects on gaps.
- A WebSocket post contains `id` (random u64), `author` and `body`. The server validates the author and 1–280 Unicode scalar values of nonblank text, assigns a sequence number and broadcasts `{seq, post}` to everyone including the sender. It retains 200 deliveries. Snapshots expose up to 40 messages and the total sequence count.
- The app queues a send only while online and displays it on server echo. The worker can hold 32 pending posts plus 32 queued. A full queue returns the disconnected status. The worker retries after one second and replays pending posts absent from the snapshot. Duplicate suppression only covers the retained history. Closing the client loses pending sends.
- The server sends a ping every five seconds. Background suspension and slow consumers can cause disconnects. Reopening the app restores the retained history while the server is alive. Mobile OS background delivery is outside this demo.

## Verification

Run `cargo test --workspace --locked --manifest-path Samples/SharedCoreDemo/Cargo.toml` with the live environment unset. The loopback test covers an unavailable server, automatic connection, key rejection, HTTP history, Unicode, sender echo, unread counts and replies. The room test checks validation, replay and eviction.

On 18 December 2026 a Pixel 7, Mac, Linux ARM64 VM (GTK 4 on Sway), iPhone 17 Pro Max simulator and physical iPhone 13 each sent a message through the UI, in that order. A cold Android relaunch restored the first four. The physical iPhone connected after Local Network access was granted. Its fifth message appeared on Android, macOS and Linux. The captures show the same room from two sides.

| iPhone 13 | Mac |
| --- | --- |
| ![Cove Live on a physical iPhone](live-iphone.png) | ![Cove Live on macOS](live-mac.png) |
