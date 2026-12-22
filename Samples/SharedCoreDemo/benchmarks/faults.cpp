// Standalone C++ boundary test. Fail one allocation on the calling thread.
#include "../core/cove.h"
#include <cassert>
#include <cstdlib>
#include <new>

static thread_local bool fail;
void *operator new(std::size_t size) {
  if (!fail)
    if (auto *p = std::malloc(size ? size : 1))
      return p;
  fail = false;
  throw std::bad_alloc();
}
void operator delete(void *p) noexcept { std::free(p); }
void operator delete(void *p, std::size_t) noexcept { std::free(p); }

int main() {
  fail = true;
  assert(!cove_start());
  auto *core = cove_start();
  assert(core);
  const uint8_t text[128] = {'x'};
  fail = true;
  assert(cove_filter(core, {text, sizeof text}) == COVE_INTERNAL);
  CoveView sentinel{};
  const CoveView *out = &sentinel;
  fail = true;
  assert(!cove_snapshot(core, &out) && !out);
  cove_free(core);
}
