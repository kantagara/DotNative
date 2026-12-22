// Stand in for the Rust channel registrar. The test uses real native handlers,
// menu objects and codec replies. Record the command returned by "next".
#include <assert.h>
#include <stdint.h>
#include <string.h>

static int64_t command;
int64_t menu_command(void) { return command; }
int32_t dotnative_register_channel(uint32_t id, void (*callback)(const uint8_t *, size_t)) {
  return id && callback ? 0 : -1;
}
int32_t dotnative_plugin_reply(const uint8_t *bytes, size_t length) {
  assert(length >= 13 && !bytes[8]);
  if (length == 21)
    memcpy(&command, bytes + 13, sizeof command);
  return 0;
}
int32_t dotnative_register_platform_view(const char *name, size_t length, void *create,
                                        void *detach, void *rebind, void *context) {
  return -1;
}
