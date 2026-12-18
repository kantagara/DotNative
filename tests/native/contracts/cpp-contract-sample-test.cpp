// Drives the DotNative.ContractSample C++ implementation (ContractSampleImpl) through the raw dispatch
// entry, with test doubles for the native C ABI (no Rust core needed).
#include <ContractSampleImpl.hpp>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <deque>
#include <iostream>
#include <limits>
#include <thread>

using namespace dotnative;
using namespace DotNative::ContractSample;

static void (*dispatch)(const uint8_t *, size_t);
static std::mutex stub_mutex;
static std::deque<Value::Bytes> replies, posts, invokes;
static int32_t post_status = 0;
static int invoke_mode = 0; // 0 canned reply, 1 no host, 3 timeout
static Value::Bytes invoke_reply;
static int invoke_calls = 0;

extern "C" int32_t dotnative_register_channel(uint32_t,
                                              void (*callback)(const uint8_t *,
                                                               size_t)) {
  dispatch = callback;
  return 0;
}
extern "C" int32_t dotnative_plugin_reply(const uint8_t *bytes, size_t count) {
  std::lock_guard<std::mutex> lock(stub_mutex);
  replies.emplace_back(bytes, bytes + count);
  return 0;
}
extern "C" int32_t dotnative_host_post(const uint8_t *bytes, size_t count) {
  std::lock_guard<std::mutex> lock(stub_mutex);
  if (post_status == 0)
    posts.emplace_back(bytes, bytes + count);
  return post_status;
}
extern "C" int32_t dotnative_host_invoke(const uint8_t *bytes, size_t count,
                                         dotnative_host_reply_fn reply,
                                         void *context) {
  Value::Bytes copy;
  int mode;
  Value::Bytes canned;
  {
    std::lock_guard<std::mutex> lock(stub_mutex);
    ++invoke_calls;
    invokes.emplace_back(bytes, bytes + count);
    mode = invoke_mode;
    canned = invoke_reply;
  }
  if (mode == 1)
    return 1;
  if (mode == 3)
    return 3;
  reply(context, canned.data(), canned.size());
  return 0;
}

static int checks = 0, failures = 0;
#define CHECK(cond, name)                                                      \
  do {                                                                         \
    ++checks;                                                                  \
    if (!(cond)) {                                                             \
      ++failures;                                                              \
      std::cout << "FAIL " << (name) << " (line " << __LINE__ << ")\n";        \
    }                                                                          \
  } while (0)

struct Got {
  uint64_t id = 0;
  uint32_t status = 99;
  Value value;
  std::string Code() const {
    if (auto *map = std::get_if<Value::Map>(&value.data)) {
      auto it = map->find("code");
      if (it != map->end())
        return it->second.As<std::string>();
    }
    return "";
  }
  std::string Message() const {
    if (auto *map = std::get_if<Value::Map>(&value.data)) {
      auto it = map->find("message");
      if (it != map->end())
        return it->second.As<std::string>();
    }
    return "";
  }
  const Value &Field(const std::string &name) const {
    return std::get<Value::Map>(value.data).at(name);
  }
};
static std::deque<Got> inbox;

static void Drain() {
  std::lock_guard<std::mutex> lock(stub_mutex);
  while (!replies.empty()) {
    auto bytes = replies.front();
    replies.pop_front();
    Codec::Reader r{bytes.data(), bytes.size()};
    Got got;
    got.id = r.Number(8);
    got.status = uint32_t(r.Number(4));
    got.value = r.Read();
    inbox.push_back(std::move(got));
  }
}

static void Sleep(int ms) {
  std::this_thread::sleep_for(std::chrono::milliseconds(ms));
}
template <class F> static bool Until(F condition, int timeout = 5000) {
  for (int waited = 0; waited < timeout; waited += 2) {
    if (condition())
      return true;
    Sleep(2);
  }
  return condition();
}

static uint64_t next_id = 1000;
static Value::Bytes Packet(uint64_t id, uint32_t channel, uint32_t kind,
                           const Value::Bytes &payload = {}) {
  Value::Bytes packet;
  Codec::Number(packet, id, 8);
  Codec::Number(packet, channel, 4);
  Codec::Number(packet, kind, 4);
  packet.insert(packet.end(), payload.begin(), payload.end());
  return packet;
}
static uint64_t Send(const ChannelContract &contract, const std::string &method,
                     Value::Map args = {}) {
  auto id = ++next_id;
  auto payload = Codec::Encode(
      Value::Map{{"method", method}, {"arguments", Value(std::move(args))}});
  auto packet = Packet(id, contract.Id(), 1, payload);
  dispatch(packet.data(), packet.size());
  return id;
}
static void Kind(const ChannelContract &contract, uint64_t id, uint32_t kind) {
  auto packet = Packet(id, contract.Id(), kind);
  dispatch(packet.data(), packet.size());
}
static void HostAnswer(const ChannelContract &contract, uint64_t id,
                       uint32_t status, const Value &value) {
  Value::Bytes payload;
  Codec::Number(payload, status, 4);
  auto body = Codec::Encode(value);
  payload.insert(payload.end(), body.begin(), body.end());
  auto packet = Packet(id, contract.Id(), 4, payload);
  dispatch(packet.data(), packet.size());
}
static std::optional<Got> Take(uint64_t id, int timeout = 5000) {
  std::optional<Got> found;
  Until(
      [&] {
        Drain();
        for (auto it = inbox.begin(); it != inbox.end(); ++it)
          if (it->id == id) {
            found = *it;
            inbox.erase(it);
            return true;
          }
        return false;
      },
      timeout);
  return found;
}
static Got Call(const ChannelContract &contract, const std::string &method,
                Value::Map args = {}) {
  auto got = Take(Send(contract, method, std::move(args)));
  return got ? *got : Got{};
}
static bool NoReply(uint64_t id) {
  Sleep(150);
  Drain();
  for (auto &g : inbox)
    if (g.id == id)
      return false;
  return true;
}
static ChannelContract Stream(const std::string &method) {
  return {SampleApiContract.name + "#" + method, 1, ""};
}
static Value I(int64_t v) { return Value(v); }

static std::string ThreadLabel() {
  return IsUiThread() ? "main" : "background";
}


static Value Scalar(const Value &v) { return v; }
void ContractSamplePlugin(const dotnative::PluginRegistrar &registrar);
int main() {
  PluginRegistrar registrar(nullptr);
  ContractSamplePlugin(registrar);
  auto r = Call(SampleApiContract, "add", {{"a", I(2)}, {"b", I(3)}});
  CHECK(r.status == 0 && std::get<int64_t>(r.value.data) == 5, "add");
  auto point = ChannelCodec<Point>::Encode(Point{1.5, 2.5});
  r = Call(SampleApiContract, "describe", {{"point", point}});
  CHECK(r.status == 0 && r.value.As<std::string>() == "p:1.5:2.5:1:-", "describe defaults");
  r = Call(SampleApiContract, "describe",
           {{"point", ChannelCodec<Point>::Encode(Point{1, 2})}, {"precision", I(2)}, {"prefix", Value("q")}});
  CHECK(r.value.As<std::string>() == "q:1.00:2.00:1:2", "describe " + (r.status ? r.Message() : r.value.As<std::string>()));
  CHECK(Call(SampleApiContract, "threadName").value.As<std::string>() == "main", "sync handler on the UI thread");
  CHECK(Call(SampleApiContract, "failSync", {{"code", Value("sample.not_found")}}).Code() == "sample.not_found", "not_found");
  CHECK(Call(SampleApiContract, "failSync", {{"code", Value("sample.rejected")}}).Code() == "sample.rejected", "rejected");
  CHECK(Call(SampleApiContract, "backgroundThreadName").value.As<std::string>() == "background", "background method");
  CHECK(std::get<int64_t>(Call(SampleApiContract, "delay", {{"milliseconds", I(10)}}).value.data) == 10, "delay");
  auto id = Send(SampleApiContract, "delay", {{"milliseconds", I(10000)}});
  Sleep(50);
  Kind(SampleApiContract, id, 2);
  CHECK(NoReply(id), "no reply for a cancelled call");
  CHECK(std::get<bool>(Call(SampleApiContract, "wasCancelled").value.data), "cancellation hook ran");
  auto count = Stream("count");
  CHECK(count.name.size() > 0, "stream contract");
  Sleep(50);
  if (failures == 0) {
    std::cout << "PASS ContractSample C++ implementation: " << checks << " checks\n";
    return 0;
  }
  std::cout << "FAILED " << failures << " of " << checks << " checks\n";
  return 1;
}
