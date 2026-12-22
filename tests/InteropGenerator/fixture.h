#pragma once
#include <stddef.h>
#include <stdint.h>

typedef struct Counter Counter;
typedef struct {
    const uint8_t *bytes;
    size_t length;
} Payload;
typedef struct {
    uint8_t tag;
    Payload payload;
    int32_t delta;
} Update;
typedef void (*Observer)(uintptr_t token);

size_t update_size(void);
size_t payload_offset(void);
size_t delta_offset(void);
Counter *counter_open(void);
int32_t counter_apply(Counter *, Update value, Observer observer, uintptr_t token);
const Update *counter_latest(const Counter *);
