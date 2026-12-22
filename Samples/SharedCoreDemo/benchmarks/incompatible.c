#include "../core/cove.h"
#include <stdlib.h>

#if !LEGACY
uint32_t cove_abi_version(void) { return UINT32_MAX; }
#endif

Cove *cove_start(void) { abort(); }
