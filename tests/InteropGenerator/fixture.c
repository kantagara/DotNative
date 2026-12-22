#include "fixture.h"

struct Counter {
    Update latest;
    int32_t total;
};

size_t update_size(void) { return sizeof(Update); }
size_t payload_offset(void) { return offsetof(Update, payload); }
size_t delta_offset(void) { return offsetof(Update, delta); }

Counter *counter_open(void) {
    static Counter instance;
    return &instance;
}

int32_t counter_apply(Counter *counter, Update value, Observer observer, uintptr_t token) {
    counter->latest = value;
    counter->total += value.delta;
    observer(token);
    return counter->total;
}

const Update *counter_latest(const Counter *counter) { return &counter->latest; }
