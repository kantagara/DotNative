/*
 * DotNative native core: complete public C ABI.
 *
 * Every `#[no_mangle] extern "C"` function in native/core/src is declared here;
 * a Rust unit test (`public_header_declares_every_c_export`) fails otherwise.
 * Runners should include this header instead of hand-declaring prototypes.
 * Android JNI entry points (`Java_com_dotnative_...`) are not part of this ABI.
 *
 * Versioning: see docs/protocol.md. The managed DotNative package and this
 * native core must come from the same release. The managed runtime checks
 * dotnative_protocol_version()/dotnative_min_protocol_version() at startup and
 * every command batch carries its protocol version in the DNTV header.
 *
 * Conventions unless stated otherwise:
 *  - "UI thread": the OS main thread that owns the engine. On Android it is the
 *    thread that ran NativeHost.start (calls before that are rejected); on other
 *    targets the first thread to touch the engine becomes the owner, so do not
 *    call dotnative_register_channel or dotnative_register_platform_view from a
 *    background thread before initialization. Calls from any other thread are
 *    rejected (-1 / 0 / ignored) or abort, as documented per function.
 *  - Pointer + length arguments are borrowed only for the duration of the call;
 *    the core copies what it keeps and never retains the pointer.
 *  - Output buffers: pass `capacity` writable bytes; when too small, the
 *    required length is returned and nothing is consumed.
 *  - Panics: release builds are compiled with panic=abort, so a Rust panic
 *    aborts the process. dotnative_flush returns 2 for errors after the batch
 *    was committed; debug builds may additionally report a caught panic as 2.
 *    Nothing else on this boundary reports panics through a status code.
 */
#ifndef DOTNATIVE_CORE_H
#define DOTNATIVE_CORE_H
#include <stddef.h>
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif

/* ---- Versioning (any thread, pure, callable before initialization) ---- */

/* Wire/ABI protocol version spoken by this core (currently 3). */
#define DOTNATIVE_PROTOCOL_VERSION 3u
uint32_t dotnative_protocol_version(void);
/* Oldest batch/managed protocol version this core still accepts (currently 1). */
uint32_t dotnative_min_protocol_version(void);

/* ---- Platform initialization (UI thread, once per process) ---- */

/* iOS only: `host` is a live UIView*, retained for the session. 0 = ok. */
int32_t dotnative_ios_initialize(void *host);
/* macOS only: `host` is a live NSView*, retained for the session. 0 = ok,
 * -1 when not on the main thread or `host` is null. */
int32_t dotnative_macos_initialize(void *host);
/* Initialize the platform before sending Text/Button content (it installs the
 * text measurer). */

/* ---- Command batches (UI thread, synchronous borrow) ---- */

/* buffer[0..len] is a DNTV batch; it must stay readable and unmodified until
 * return. Returns 0 = ok, 1 = rejected (state unchanged), 2 = fatal (recreate
 * the session). Read the message with dotnative_last_error. */
int32_t dotnative_flush(const uint8_t *buffer, size_t len);
/* Copies the UTF-8 message of the last failed flush on this thread. Returns the
 * full message length; writes nothing when `capacity` is smaller. */
size_t dotnative_last_error(uint8_t *buffer, size_t capacity);
/* Legacy void ABI: same as dotnative_flush but aborts the process on error. */
void flush_commands(const uint8_t *buffer, size_t len);

/* ---- Events (UI thread; aborts when called from another thread) ---- */

/* Pops one event: u32 id, u32 kind, f32 value, u32 text length, UTF-8 text.
 * Returns bytes written, the required size if `capacity` is too small (event
 * kept), or 0 when the queue is empty. */
size_t dotnative_poll_event(uint8_t *buffer, size_t capacity);
/* Legacy counter runners: id of the next click event (kind 1), 0 if none.
 * Discards non-click events. */
uint32_t dotnative_poll_click(void);
/* OS activation handoff (kind 20 = open URI, 21 = open notification); `text` is `length` UTF-8
 * bytes (<= 16384). Invalid input, or a call from a thread other than the UI
 * thread, is ignored. UI thread. */
void dotnative_open_activation(uint32_t kind, const uint8_t *text, size_t length);
/* Locale report for hosts without a built-in observer: `text` is `length` UTF-8
 * bytes of newline-separated BCP-47 tags (formatting locale first, then
 * preferred languages); direction 0 auto, 1 LTR, 2 RTL. Queues event kind 56
 * when the report changed. Returns 0, or -1 for invalid input (including a
 * call from a thread other than the UI thread). UI thread. */
int32_t dotnative_report_locale(const uint8_t *text, size_t length, int32_t direction);
/* Latest locale report as [direction u8][UTF-8 tags]. Returns the required
 * size (nothing written if `capacity` is smaller) or 0 before any report or
 * when called from a thread other than the UI thread. UI thread. */
size_t dotnative_current_locale(uint8_t *buffer, size_t capacity);

/* ---- Memory ---- */

/* Collects platform garbage and returns freed allocator pages to the system on Android and
 * iOS; does nothing elsewhere. Takes milliseconds. Any thread, but not the UI thread while
 * it is animating. */
void dotnative_release_memory(void);

/* ---- Application assets ---- */

/* Opens the packaged asset `name` (UTF-8, `name_len` <= 4096 bytes; longer
 * names return NULL / 0). Android: an APK asset, read through
 * AAssetManager (mapped when stored uncompressed, inflated once otherwise). Other
 * platforms have no asset store and return NULL. On success sets *data and *length
 * to the whole asset, valid until dotnative_asset_close. NULL when missing.
 * Any thread, once NativeHost.start has run. */
void* dotnative_asset_open(const uint8_t *name, size_t name_len, const uint8_t **data, uint64_t *length);
/* 1 when the packaged asset `name` exists, else 0; reads nothing (a compressed asset is
 * not inflated). Any thread, once NativeHost.start has run. */
int32_t dotnative_asset_exists(const uint8_t *name, size_t name_len);
/* Releases a handle from dotnative_asset_open (NULL is ignored). */
void dotnative_asset_close(void *handle);

/* ---- Plugin channels ---- */

/* Request bytes are borrowed only during the callback. Invoked on the UI thread. */
typedef void (*dotnative_channel_handler)(const uint8_t *bytes, size_t len);
/* UI thread. Registers a native channel handler for `id` (nonzero, max 256
 * channels, no re-registration). The callback must stay valid for the process.
 * 0 = ok, -1 = rejected. */
int32_t dotnative_register_channel(uint32_t id, dotnative_channel_handler callback);
/* UI thread. Ends the plugin session: drops pending requests/replies and
 * notifies each handler with a cancel message. Registrations survive. */
int32_t dotnative_plugins_reset(void);
/* UI thread. Managed -> native request (16-byte header + payload, <= 1 MiB).
 * 0 = ok, -1 = rejected. */
int32_t dotnative_send_plugin(const uint8_t *bytes, size_t len);
/* Any thread. Native -> managed reply, copied into a bounded queue.
 * 0 = ok, 1 = ignored (no pending request with that id, for example already
 * answered or cancelled), 2 = accepted but queue is overloaded (an error reply
 * is queued instead), -1 = rejected. */
int32_t dotnative_plugin_reply(const uint8_t *bytes, size_t len);
/* Any thread. Pops one queued reply; same size contract as poll_event. */
size_t dotnative_poll_plugin(uint8_t *buffer, size_t capacity);

/* ---- Host calls (native -> managed) ---- */

/* Request: [call id u64 != 0][channel u32][kind u32][payload <= 1 MiB]; kind 1 = invoke, 2 = cancel
 * (no payload). Reply: [call id u64][status u32][value]; status 0 ok, 1 error map, 2 cancelled.
 * Call ids are allocated by the native SDK. A managed answer to an async call arrives through
 * dotnative_send_plugin as kind 4: [call id u64][channel u32][4][status u32 <= 2][value], delivered on
 * the UI thread to the handler registered for that channel (silently dropped when there is none). */

/* Any thread. Queues an async host request (copied; 256 entries / 16 MiB).
 * 0 = queued, 2 = queue full, -1 = invalid. */
int32_t dotnative_host_post(const uint8_t *request, size_t length);
/* Managed polls queued host requests (UI thread); same contract as dotnative_poll_plugin. */
size_t dotnative_poll_host(uint8_t *buffer, size_t capacity);

typedef void (*dotnative_host_reply_fn)(void *context, const uint8_t *reply, size_t length);
typedef void (*dotnative_host_handler)(const uint8_t *request, size_t length,
                                       dotnative_host_reply_fn reply, void *context);
/* Managed registers the synchronous host handler once; NULL clears. Returns 0. The handler must call
 * `reply` exactly once before returning. */
int32_t dotnative_register_host(dotnative_host_handler handler);
/* Any thread, on the calling thread. Synchronous host call (kind 1 request).
 * 0 = `reply` was invoked exactly once before returning (inline in the registered handler, or after
 *     the preview host answered). 1 = no host (`reply` not invoked).
 * 3 = preview round trip timed out after 10 s (`reply` not invoked). -1 = invalid request.
 * No lock is held across the handler: it may call dotnative_send_plugin or nest another invoke. */
int32_t dotnative_host_invoke(const uint8_t *request, size_t length,
                              dotnative_host_reply_fn reply, void *context);

/* ---- Platform views (UI thread) ---- */

/* Returns the native view (a UIView or NSView pointer) for node `id`, or NULL.
 * The returned view is +1 retained: ownership passes to the core, which hands
 * it back to `detach` and then releases it. Return an owning reference, not an
 * autoreleased or borrowed one. */
typedef void *(*dotnative_platform_view_create)(uint32_t id, void *context);
typedef void (*dotnative_platform_view_detach)(uint32_t id, void *view, void *context);
typedef void (*dotnative_platform_view_rebind)(uint32_t old_id, uint32_t new_id, void *view,
                                               void *context);
/* Registers a factory for a platform view type name (`name_len` <= 64 bytes of
 * UTF-8). Callbacks and `context` must stay valid until process exit and are
 * invoked only on the UI thread. `create` is required. 0 = ok, -1 = rejected. */
int32_t dotnative_register_platform_view(const uint8_t *name, size_t name_len,
                                         dotnative_platform_view_create create,
                                         dotnative_platform_view_detach detach,
                                         dotnative_platform_view_rebind rebind, void *context);

/* ---- In-process managed host bridge (feature "managed-host") ----
 * Mono/CoreCLR runners register managed callbacks once; the dotnative_app_*
 * entry points then forward to them. With feature "dev-host" the same
 * dotnative_app_* symbols instead drive the loopback preview client.
 * All dotnative_app_* functions run on the UI thread and return -1 when no
 * host is registered, otherwise the callback's status. */

#define DOTNATIVE_MANAGED_HOST_VERSION 3u
typedef struct dotnative_managed_callbacks {
    int32_t (*start)(float width, float height);
    int32_t (*resize)(float width, float height);
    int32_t (*tick)(void);
    int32_t (*stop)(void);
    int32_t (*activity)(int32_t activity);
    int32_t (*theme)(int32_t theme);
    int32_t (*accessibility)(int32_t motion, float scale, int32_t contrast);
    int32_t (*insets)(float top, float bottom, float keyboard);
    /* Version 3: drain the dispatcher, plugin replies and native events without
     * advancing the animation frame (desktop input wake-ups between frames). */
    int32_t (*pump)(void);
} dotnative_managed_callbacks;
/* Once per process. `version` must be DOTNATIVE_MANAGED_HOST_VERSION and
 * `size` sizeof(dotnative_managed_callbacks); every callback is required and
 * must stay alive for the process. A version 2 table (the struct without
 * `pump`, with its size) is still accepted. 0 = ok, -1 = rejected or already
 * set. */
int32_t dotnative_register_managed_host(uint32_t version, size_t size,
                                        const dotnative_managed_callbacks *callbacks);
int32_t dotnative_app_start(float width, float height);
int32_t dotnative_app_resize(float width, float height);
int32_t dotnative_app_insets(float top, float bottom, float keyboard);
int32_t dotnative_app_tick(void);
int32_t dotnative_app_stop(void);
/* Development runner menu command. Call on the UI thread. */
void dotnative_preview_menu(uint32_t command);
/* 0 active, 1 inactive, 2 background, 4 memory warning, 5 critical memory pressure */
int32_t dotnative_app_activity(int32_t activity);
int32_t dotnative_app_system_theme(int32_t theme);
int32_t dotnative_app_accessibility(int32_t motion, float scale, int32_t contrast);

/* ---- Windows/Linux in-process application (features "desktop,managed-host") ----
 * The managed executable registers its callbacks, optionally names the window,
 * then hands its main thread to dotnative_runner_main, which owns the Win32/WinUI
 * or GTK event loop until the window closes. No socket or dev host is involved. */

/* Before dotnative_runner_main. `title` is `title_len` UTF-8 bytes (null with 0
 * keeps the default); width/height are the initial client size in device-
 * independent pixels, 0 keeps the default. 0 = ok, -1 = invalid arguments. */
int32_t dotnative_desktop_configure(const uint8_t *title, size_t title_len,
                                    float width, float height);
/* Runs the application on the calling (main) thread. Returns the process exit
 * code: 0 after a normal close, 1 when startup or the application failed. The
 * arguments are reserved and ignored. */
int32_t dotnative_runner_main(int32_t argc, const char *const *argv);

#ifdef __cplusplus
}
#endif
#endif
