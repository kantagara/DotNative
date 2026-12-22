#pragma once
#include <stdint.h>
#include <stddef.h>
#ifdef __cplusplus
extern "C" {
#endif

/* Native alignment, C calling convention, 64-bit targets. All text is UTF-8
   with byte counts. Inputs are borrowed only during the call. NULL data is
   valid for zero bytes. Embedded NUL is data. */
typedef struct Cove Cove;
typedef struct { const uint8_t *ptr; size_t len; } CoveText;
typedef struct { int32_t id; uint32_t unread; CoveText name, preview; } CoveRow;
typedef struct { CoveText body; uint32_t mine; } CoveLine;
typedef struct {
    uint32_t connection;
    int32_t selected;
    CoveText title;
    const CoveRow *rows;
    size_t count;
    const CoveLine *lines;
    size_t length, total;
} CoveView;

enum { COVE_CONNECTING, COVE_ONLINE, COVE_OFFLINE };
enum { COVE_OK, COVE_NO_CHAT, COVE_DISCONNECTED, COVE_EMPTY, COVE_LONG, COVE_INVALID_UTF8, COVE_INTERNAL };

/* Recoverable internal failures return COVE_INTERNAL for commands, OFFLINE
   for status, or NULL for start/snapshot (snapshot clears *out). Dispose
   a failed instance. Void operations have no error channel. */

/* Permanent bootstrap signature. Require an exact match before any other
   call. Increment for changes to required exports, layout or ownership. */
enum { COVE_ABI_VERSION = 1 };
uint32_t cove_abi_version(void);

/* NULL on worker startup failure. Use a live handle for every operation.
   Serialize owner calls. Free once after all calls return. Joins the worker. */
Cove *cove_start(void);
void cove_free(Cove *);
uint32_t cove_connection(const Cove *);
int32_t cove_select(const Cove *, int32_t id); /* -1 closes the thread */
int32_t cove_filter(const Cove *, CoveText query);
/* Live mode queues the send. The message appears in a snapshot only after
   the server echoes it. COVE_DISCONNECTED also covers a full outbound queue. */
int32_t cove_send(const Cove *, CoveText body);

/* One observer per instance. The callback can run on the calling thread or
   worker while the store is locked. Only enqueue a refresh. Do not reenter,
   block, throw or unwind. The token must stay valid until replacement or
   unsubscribe (NULL callback) returns. Both wait for in-flight callbacks.
   Take an initial snapshot after subscribing. */
typedef void (*CoveCallback)(uintptr_t token);
void cove_observe(const Cove *, CoveCallback, uintptr_t token);

/* Pass a writable out pointer. All view data remains immutable until you pass
   the returned owner (not *out) to cove_release exactly once. The view can
   outlive the core. Rows are filtered. Lines are the last 40 in chronological
   order. Only read array elements within count/length. */
void *cove_snapshot(const Cove *, const CoveView **out);
void cove_release(void *owner);

/* Measurement only. Inject count incoming messages or invoke callback(0)
   synchronously count times. The probe requires a non-null callback. */
void cove_burst(const Cove *, uint32_t count);
void cove_probe(CoveCallback callback, uint32_t count);

#ifdef __cplusplus
}
#endif
