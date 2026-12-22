/* Standalone check that the documented C layout matches a local Cove implementation. */
#include "../core/cove.h"
#include <assert.h>
#include <string.h>

int main(void) {
    assert(cove_abi_version() == COVE_ABI_VERSION);
    Cove *core = cove_start();
    assert(core);
    const uint8_t invalid[] = { 0xff };
    CoveText input = {invalid, sizeof invalid};
    assert(cove_filter(core, input) == COVE_INVALID_UTF8);
    const uint8_t surrogate[] = { 0xed, 0xa0, 0x80 };
    CoveText malformed = {surrogate, sizeof surrogate};
    assert(cove_send(core, malformed) == COVE_INVALID_UTF8);
    CoveText empty = {NULL, 0};
    assert(cove_filter(core, empty) == COVE_OK);
    assert(cove_send(core, empty) == COVE_NO_CHAT);
    assert(cove_select(core, -2) == COVE_NO_CHAT);
    assert(cove_select(core, 1) == COVE_OK);
    const CoveView *view;
    void *owner = cove_snapshot(core, &view);
    cove_burst(core, 100);
    cove_free(core);

    /* A snapshot owns every borrowed span, independent of subsequent writes. */
    assert(view->selected == 1 && view->count == 5);
    assert(view->title.len == 8 && !memcmp(view->title.ptr, "Jon Bell", 8));
    assert(view->rows[1].id == 1 && view->rows[1].unread == 0);
    assert(view->length == 3 && view->total == 3 && view->lines[1].mine);
    assert(view->lines[2].body.len == view->rows[1].preview.len);
    assert(!memcmp(view->lines[2].body.ptr, view->rows[1].preview.ptr, view->lines[2].body.len));
    cove_release(owner);
    return 0;
}
