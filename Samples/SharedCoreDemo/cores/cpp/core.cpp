#include "../../core/cove.h"
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <unicode/utf8.h>
#include <vector>

using namespace std::chrono_literals;

struct Message {
  std::string body;
  bool mine;
};
struct Chat {
  std::string name;
  uint32_t unread;
  std::vector<Message> messages;
};
#include "data.h"

struct Cove {
  std::mutex mutex;
  std::condition_variable wake;
  bool stopped = false;
  uint32_t connection = COVE_CONNECTING;
  int32_t selected = -1;
  size_t seq = 0;
  std::vector<Chat> chats = seed();
  std::string filter;
  CoveCallback callback = nullptr;
  uintptr_t token = 0;
  std::thread worker;

  void notify() {
    if (callback)
      callback(token);
  }
  void receive() {
    auto i = seq % chats.size();
    auto &c = chats[i];
    c.messages.push_back({replies[seq % std::size(replies)], false});
    ++seq;
    if (selected != static_cast<int32_t>(i) && c.unread < UINT32_MAX)
      ++c.unread;
    notify();
  }
  void run() try {
    std::unique_lock lock(mutex);
    auto delay = 600ms;
    int ticks = 0;
    while (!wake.wait_for(lock, delay, [this] { return stopped; })) {
      if (connection != COVE_ONLINE) {
        connection = COVE_ONLINE;
        delay = 6s;
        notify();
      } else if (ticks == 7) {
        connection = COVE_OFFLINE;
        delay = 4s;
        ticks = 0;
        notify();
      } else {
        ++ticks;
        receive();
      }
    }
  } catch (...) {
    // Preserve an observable failure even when the worker cannot continue.
    failed = true;
  }
  std::atomic<bool> failed{false};
};

// The ABI exposes an opaque handle with interior mutability.
static Cove &store(const Cove *c) { return *const_cast<Cove *>(c); }
uint32_t cove_abi_version(void) { return COVE_ABI_VERSION; }
Cove *cove_start() try {
  auto c = std::make_unique<Cove>();
  c->worker = std::thread([p = c.get()] { p->run(); });
  return c.release();
} catch (...) {
  return nullptr;
}
void cove_free(Cove *c) try {
  if (!c)
    return;
  {
    std::lock_guard lock(c->mutex);
    c->stopped = true;
  }
  c->wake.notify_one();
  c->worker.join();
  delete c;
} catch (...) {
  // Void export. Never unwind into the C caller.
}
void cove_observe(const Cove *p, CoveCallback cb, uintptr_t token) try {
  auto &c = store(p);
  std::lock_guard lock(c.mutex);
  c.callback = cb;
  c.token = token;
} catch (...) {
  // Void export. Never unwind into the C caller.
}
uint32_t cove_connection(const Cove *p) try {
  auto &c = store(p);
  std::lock_guard lock(c.mutex);
  return c.failed ? static_cast<uint32_t>(COVE_OFFLINE) : c.connection;
} catch (...) {
  return COVE_OFFLINE;
}
int32_t cove_select(const Cove *p, int32_t id) try {
  auto &c = store(p);
  std::lock_guard lock(c.mutex);
  if (id < -1 || id >= static_cast<int32_t>(c.chats.size()))
    return COVE_NO_CHAT;
  if (id >= 0)
    c.chats[id].unread = 0;
  c.selected = id;
  c.notify();
  return COVE_OK;
} catch (...) {
  return COVE_INTERNAL;
}
static bool space(UChar32 x) {
  return (x >= 9 && x <= 13) || x == 32 || x == 0x85 || x == 0xa0 ||
         x == 0x1680 || (x >= 0x2000 && x <= 0x200a) || x == 0x2028 ||
         x == 0x2029 || x == 0x202f || x == 0x205f || x == 0x3000;
}
// Fixture names are ASCII. The Kelvin sign also folds to ASCII k.
static std::string lower(std::string s) {
  for (char &ch : s)
    if (ch >= 'A' && ch <= 'Z')
      ch += 'a' - 'A';
  for (size_t pos = 0; (pos = s.find("K", pos)) != std::string::npos; ++pos)
    s.replace(pos, 3, "k");
  return s;
}
static int32_t command(const Cove *p, CoveText t, bool send) try {
  if ((!t.ptr && t.len) || t.len > PTRDIFF_MAX)
    return COVE_INVALID_UTF8;
  size_t begin = t.len, end = 0, scalars = 0, trimmed = 0;
  for (size_t i = 0; i < t.len;) {
    size_t start = i;
    UChar32 x;
    U8_NEXT(t.ptr, i, t.len, x);
    if (x < 0)
      return COVE_INVALID_UTF8;
    if (!space(x)) {
      if (begin == t.len)
        begin = start;
      end = i;
      trimmed = scalars + 1;
    }
    if (begin < t.len)
      ++scalars;
  }
  std::string body;
  if (end)
    body.assign(reinterpret_cast<const char *>(t.ptr + begin), end - begin);
  auto &c = store(p);
  std::lock_guard lock(c.mutex);
  if (!send)
    c.filter = lower(std::move(body));
  else {
    if (c.selected < 0)
      return COVE_NO_CHAT;
    if (c.failed || c.connection != COVE_ONLINE)
      return COVE_DISCONNECTED;
    if (!trimmed)
      return COVE_EMPTY;
    if (trimmed > 280)
      return COVE_LONG;
    c.chats[c.selected].messages.push_back({std::move(body), true});
  }
  c.notify();
  return COVE_OK;
} catch (...) {
  return COVE_INTERNAL;
}
int32_t cove_send(const Cove *c, CoveText t) { return command(c, t, true); }
int32_t cove_filter(const Cove *c, CoveText t) { return command(c, t, false); }
void cove_burst(const Cove *p, uint32_t n) try {
  auto &c = store(p);
  while (n--) {
    std::lock_guard lock(c.mutex);
    c.receive();
  }
} catch (...) {
  // Void export. Never unwind into the C caller.
}
void cove_probe(CoveCallback cb, uint32_t n) try {
  while (n--)
    cb(0);
} catch (...) {
  // Void export. Never unwind into the C caller.
}

struct Snapshot {
  CoveView view{};
  std::vector<CoveRow> rows;
  std::vector<CoveLine> lines;
  // Deque keeps even short inline strings stable while appending.
  std::deque<std::string> strings;
  CoveText copy(const std::string &s) {
    auto &text = strings.emplace_back(s);
    return {reinterpret_cast<const uint8_t *>(text.data()), text.size()};
  }
};
void *cove_snapshot(const Cove *p, const CoveView **out) try {
  auto &c = store(p);
  std::lock_guard lock(c.mutex);
  auto s = std::make_unique<Snapshot>();
  for (size_t i = 0; i < c.chats.size(); ++i) {
    const auto &chat = c.chats[i];
    if (lower(chat.name).find(c.filter) != std::string::npos)
      s->rows.push_back({static_cast<int32_t>(i), chat.unread,
                         s->copy(chat.name),
                         s->copy(chat.messages.back().body)});
  }
  size_t total = 0;
  std::string title;
  if (c.selected >= 0) {
    const auto &chat = c.chats[c.selected];
    title = chat.name;
    total = chat.messages.size();
    s->lines.reserve(40);
    for (size_t i = total > 40 ? total - 40 : 0; i < total; ++i) {
      const auto &m = chat.messages[i];
      s->lines.push_back({s->copy(m.body), m.mine});
    }
  }
  if (c.failed) {
    *out = nullptr;
    return nullptr;
  }
  s->view = {c.connection,   c.selected,      s->copy(title),  s->rows.data(),
             s->rows.size(), s->lines.data(), s->lines.size(), total};
  *out = &s->view;
  return s.release();
} catch (...) {
  *out = nullptr;
  return nullptr;
}
void cove_release(void *owner) { delete static_cast<Snapshot *>(owner); }
