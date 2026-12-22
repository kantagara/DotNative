#include "_cgo_export.h"
struct Cove {
  uintptr_t key;
};

uint32_t cove_abi_version(void) { return COVE_ABI_VERSION; }
Cove *cove_start(void) {
  Cove *c = malloc(sizeof *c);
  if (c && !(c->key = goStart())) {
    free(c);
    return NULL;
  }
  return c;
}
void cove_free(Cove *c) {
  if (c) {
    goStop(c->key);
    free(c);
  }
}
void cove_observe(const Cove *c, CoveCallback cb, uintptr_t token) {
  goObserve(c->key, cb, token);
}
uint32_t cove_connection(const Cove *c) { return goConnection(c->key); }
int32_t cove_select(const Cove *c, int32_t id) { return goSelect(c->key, id); }
int32_t cove_filter(const Cove *c, CoveText q) {
  return goCommand(c->key, q, 0);
}
int32_t cove_send(const Cove *c, CoveText t) { return goCommand(c->key, t, 1); }
void cove_burst(const Cove *c, uint32_t count) { goBurst(c->key, count); }
void *cove_snapshot(const Cove *c, const CoveView **out) {
  CoveView *v = goSnapshot(c->key);
  *out = v;
  return v;
}
void cove_release(void *owner) { free(owner); }
void cove_probe(CoveCallback cb, uint32_t count) { goProbe(cb, count); }
