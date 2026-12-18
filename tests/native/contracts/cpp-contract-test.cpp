// Drives the C++ typed runtime and the golden Contracts.g.hpp through the raw dispatch entry,
// with test doubles for the native C ABI (no Rust core needed).
#include <Contracts.g.hpp>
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

struct Impl : SampleApi {
  int pings = 0;
  std::atomic<bool> delay_cancelled{false};
  std::atomic<int> count_cancellations{0}, failing_cancellations{0};
  int32_t add(int32_t a, int32_t b) override { return a + b; }
  void reset() override { pings = 0; }
  std::string describe(const Point &point, Shade shade,
                       const std::optional<int32_t> &precision,
                       const std::string &prefix) override {
    return prefix + ":" + std::to_string(point.x).substr(0, 3) + ":" +
           std::to_string(int64_t(shade)) + ":" +
           (precision ? std::to_string(*precision) : "-");
  }
  Scalars echoScalars(const Scalars &value) override { return value; }
  Nullables echoNullables(const Nullables &value) override { return value; }
  Collections echoCollections(const Collections &value) override {
    return value;
  }
  std::string threadName() override { return ThreadLabel(); }
  int32_t failSync(const std::string &code) override {
    if (code == "not_found")
      throw SampleNotFoundException("no such thing", Value::Map{{"id", I(7)}});
    if (code == "rejected")
      throw SampleRejectedException("rejected");
    throw std::runtime_error("boom");
  }
  int32_t callbackSum(int32_t a, int32_t b) override {
    return SampleHost::add(a, b);
  }
  void ping(Completer<void> result) override {
    ++pings;
    result.Success();
  }
  void roundTripScalars(const Scalars &value,
                        Completer<Scalars> result) override {
    result.Success(value);
  }
  void roundTripCollections(const std::optional<Collections> &value,
                            Completer<std::optional<Collections>> result) override {
    result.Success(value);
  }
  void delay(int32_t milliseconds, Completer<int32_t> result) override {
    delay_cancelled = false;
    auto cancelled = std::make_shared<std::atomic<bool>>(false);
    result.OnCancel([this, cancelled] {
      delay_cancelled = true;
      *cancelled = true;
    });
    std::thread([result, cancelled, milliseconds] {
      for (int waited = 0; waited < milliseconds && !*cancelled; waited += 2)
        Sleep(2);
      if (!*cancelled)
        result.Success(milliseconds);
    }).detach();
  }
  void wasCancelled(Completer<bool> result) override {
    result.Success(delay_cancelled);
  }
  void backgroundThreadName(Completer<std::string> result) override {
    result.Success(ThreadLabel());
  }
  void fail(const std::string &code, const std::string &message,
            Completer<void> result) override {
    if (code == "sample.not_found")
      result.Failure(SampleNotFoundException(message));
    else
      result.Failure(ChannelError(code, message));
  }
  void callbackRoundTrip(const std::string &text,
                         Completer<std::string> result) override {
    auto cancel = SampleHost::decorate(text, [result](Result<std::string> r) {
      if (r.ok())
        result.Success(r.value());
      else
        result.Failure(r.error());
    });
    result.OnCancel(cancel);
  }
  void callbackError(const std::string &code,
                     Completer<std::string> result) override {
    SampleHost::fail(code, [result](Result<void> r) {
      result.Success(r.ok() ? "none" : r.error().code);
    });
  }
  void callbackThreadKind(Completer<std::string> result) override {
    std::thread([result] {
      try {
        result.Success(SampleHost::threadKind());
      } catch (...) {
        result.Failure(std::current_exception());
      }
    }).detach();
  }
  std::function<void()> count(int32_t total, int32_t interval,
                              StreamSink<Progress> sink) override {
    auto stop = std::make_shared<std::atomic<bool>>(false);
    std::thread([=] {
      for (int step = 1; step <= total; ++step) {
        if (*stop)
          return;
        sink.Success(Progress{step, total, "step " + std::to_string(step)});
        Sleep(interval);
      }
      if (!*stop)
        sink.EndOfStream();
    }).detach();
    return [this, stop] {
      ++count_cancellations;
      *stop = true;
    };
  }
  std::function<void()> failingStream(int32_t failAfter,
                                      StreamSink<int32_t> sink) override {
    for (int32_t i = 0; i < failAfter; ++i)
      sink.Success(i);
    sink.Failure(SampleRejectedException("boom"));
    return [this] { ++failing_cancellations; };
  }
};

static Value::Map ScalarWire(bool low) {
  return {
      {"flag", Value(!low)},
      {"i8", I(low ? -128 : 127)},
      {"i16", I(low ? -32768 : 32767)},
      {"i32", I(low ? std::numeric_limits<int32_t>::min()
                    : std::numeric_limits<int32_t>::max())},
      {"i64", I(low ? std::numeric_limits<int64_t>::min()
                    : std::numeric_limits<int64_t>::max())},
      {"u8", I(low ? 0 : 255)},
      {"u16", I(low ? 0 : 65535)},
      {"u32", I(low ? 0 : 4294967295LL)},
      {"u64", I(low ? 0 : -1)},
      {"f32", Value(low ? -std::numeric_limits<double>::infinity()
                        : double(std::numeric_limits<float>::max()))},
      {"f64", Value(low ? std::numeric_limits<double>::quiet_NaN()
                        : std::numeric_limits<double>::max())},
      {"money", Value(low ? "-79228162514264337593543950335"
                          : "0.0000000000000000000000000001")},
      {"text", Value(low ? "" : "čćž 😄")},
      {"blob", Value(Value::Bytes{0, 255})},
      {"memory", Value(Value::Bytes{})},
      {"when", Value(Value::List{I(low ? std::numeric_limits<int64_t>::min()
                                       : std::numeric_limits<int64_t>::max()),
                                 I(low ? -840 : 840)})},
      {"elapsed", I(low ? std::numeric_limits<int64_t>::min()
                        : std::numeric_limits<int64_t>::max())},
      {"id", Value("123e4567-e89b-12d3-a456-426614174000")},
      {"link", Value("https://example.com/a?b=1#c")},
      {"shade", I(low ? 0 : 77)},
      {"priority", I(low ? 0 : 200)},
  };
}
static bool Same(const Value &a, const Value &b) {
  return Codec::Encode(a) == Codec::Encode(b);
}
static const Value *Member(const Got &got, const char *name) {
  if (auto *map = std::get_if<Value::Map>(&got.value.data)) {
    auto it = map->find(name);
    if (it != map->end())
      return &it->second;
  }
  return nullptr;
}

static void TestSync() {
  auto r = Call(SampleApiContract, "add", {{"a", I(2)}, {"b", I(3)}});
  CHECK(r.status == 0 && Same(r.value, I(5)), "sync add");
  r = Call(SampleApiContract, "add", {{"a", I(2)}});
  CHECK(r.Code() == "invalid_argument" && r.Message() == "add.b: is required",
        "missing argument: " + r.Message());
  r = Call(SampleApiContract, "add", {{"a", Value("x")}, {"b", I(1)}});
  CHECK(r.Message() == "add.a: expected integer, got string",
        "type mismatch: " + r.Message());
  r = Call(SampleApiContract, "add", {{"a", I(2147483648LL)}, {"b", I(1)}});
  CHECK(r.Message() == "add.a: 2147483648 is out of range for Int32",
        "range: " + r.Message());
  auto point = ChannelCodec<Point>::Encode(Point{1.5, 2.5});
  r = Call(SampleApiContract, "describe", {{"point", point}});
  CHECK(Same(r.value, Value("p:1.5:1:-")), "defaults");
  r = Call(SampleApiContract, "describe",
           {{"point", point}, {"shade", I(99)}, {"precision", I(3)},
            {"prefix", Value("q")}});
  CHECK(Same(r.value, Value("q:1.5:99:3")), "explicit args, unknown enum value kept");
  r = Call(SampleApiContract, "describe",
           {{"point", point}, {"precision", Value()}});
  CHECK(Same(r.value, Value("p:1.5:1:-")), "explicit null");
  r = Call(SampleApiContract, "reset");
  CHECK(r.status == 0 && Same(r.value, Value()), "void sync");
  CHECK(Same(Call(SampleApiContract, "threadName").value, Value("main")),
        "sync handler on the UI thread");
  r = Call(SampleApiContract, "failSync", {{"code", Value("not_found")}});
  CHECK(r.Code() == "sample.not_found" && r.Message() == "no such thing" &&
            Same(r.Field("details"), Value(Value::Map{{"id", I(7)}})),
        "declared error");
  CHECK(Call(SampleApiContract, "failSync", {{"code", Value("rejected")}}).Code() ==
            "sample.rejected",
        "declared error 2");
  CHECK(Call(SampleApiContract, "failSync", {{"code", Value("x")}}).Code() ==
            "native_error",
        "other throw is native_error");
  CHECK(Call(SampleApiContract, "nope").status == 1, "unknown method errors");
}

static void TestValues() {
  for (bool low : {true, false}) {
    auto wire = ScalarWire(low);
    auto r = Call(SampleApiContract, "echoScalars", {{"value", Value(wire)}});
    CHECK(r.status == 0 && Same(r.value, Value(wire)),
          std::string("scalars echo low=") + (low ? "1" : "0"));
    r = Call(SampleApiContract, "roundTripScalars", {{"value", Value(wire)}});
    CHECK(r.status == 0 && Same(r.value, Value(wire)), "async scalars echo");
  }
  struct Bad {
    const char *member;
    Value value;
    const char *message;
  };
  for (auto &bad : std::vector<Bad>{
           {"u8", I(300), "echoScalars.value.u8: 300 is out of range for UInt8"},
           {"i8", I(128), "echoScalars.value.i8: 128 is out of range for Int8"},
           {"u32", I(4294967296LL),
            "echoScalars.value.u32: 4294967296 is out of range for UInt32"},
           {"text", I(1), "echoScalars.value.text: expected string, got integer"},
           {"priority", I(256),
            "echoScalars.value.priority: 256 is out of range for UInt8"}}) {
    auto wire = ScalarWire(false);
    wire[bad.member] = bad.value;
    auto r = Call(SampleApiContract, "echoScalars", {{"value", Value(wire)}});
    CHECK(r.Code() == "invalid_argument" && r.Message() == bad.message,
          std::string("range ") + bad.member + ": " + r.Message());
  }
  auto nulls =
      Call(SampleApiContract, "echoNullables", {{"value", Value(Value::Map{})}});
  bool all_null = nulls.status == 0;
  if (all_null)
    for (auto &item : std::get<Value::Map>(nulls.value.data))
      all_null = all_null && Same(item.second, Value());
  CHECK(all_null, "missing nullable members are null");
  Value::Map tree{{"name", Value("r")},
                  {"children", Value(Value::List{Value(Value::Map{
                                   {"name", Value("c")},
                                   {"children", Value(Value::List{})}})})}};
  Value::Map collections{
      {"numbers", Value(Value::List{I(-2147483648LL), I(0)})},
      {"names", Value(Value::List{Value("a")})},
      {"points", Value(Value::List{Value(Value::Map{
                     {"x", Value(std::numeric_limits<double>::infinity())},
                     {"y", Value(0.5)}})})},
      {"optional", Value(Value::List{Value("x"), Value()})},
      {"counts", Value(Value::Map{{"a", I(std::numeric_limits<int64_t>::max())}})},
      {"labels", Value(Value::Map{{"-1", Value("neg")}})},
      {"nested", Value(Value::Map{{"p", Value(Value::List{})}})},
      {"tree", Value(tree)}};
  auto r = Call(SampleApiContract, "echoCollections", {{"value", Value(collections)}});
  CHECK(r.status == 0 && Same(r.value, Value(collections)),
        "collections with nested tree");
  auto broken = collections;
  broken["labels"] = Value(Value::Map{{"x", Value("v")}});
  r = Call(SampleApiContract, "echoCollections", {{"value", Value(broken)}});
  CHECK(r.Message() ==
            "echoCollections.value.labels[x]: 'x' is not a valid Int32 key",
        "bad key: " + r.Message());
  r = Call(SampleApiContract, "roundTripCollections", {{"value", Value()}});
  CHECK(r.status == 0 && Same(r.value, Value()), "nullable async");
}

static void TestAsync(Impl &impl) {
  auto r = Call(SampleApiContract, "ping");
  CHECK(r.status == 0 && Same(r.value, Value()) && impl.pings == 1, "async void");
  CHECK(Same(Call(SampleApiContract, "delay", {{"milliseconds", I(10)}}).value, I(10)),
        "async delay");
  auto id = Send(SampleApiContract, "delay", {{"milliseconds", I(10000)}});
  Sleep(20);
  Kind(SampleApiContract, id, 2);
  CHECK(Until([&] { return impl.delay_cancelled.load(); }),
        "cancellation hook ran (kind 2)");
  CHECK(Same(Call(SampleApiContract, "wasCancelled").value, Value(true)), "wasCancelled");
  CHECK(NoReply(id), "no reply for a cancelled call");
  auto reset = Send(SampleApiContract, "delay", {{"milliseconds", I(10000)}});
  Sleep(20);
  impl.delay_cancelled = false;
  Kind(SampleApiContract, 0, 3);
  CHECK(Until([&] { return impl.delay_cancelled.load(); }) && NoReply(reset),
        "session reset cancels pending async calls");
  CHECK(Call(SampleApiContract, "fail",
             {{"code", Value("sample.not_found")}, {"message", Value("m")}})
                .Code() == "sample.not_found",
        "async declared error");
  r = Call(SampleApiContract, "fail",
           {{"code", Value("custom.code")}, {"message", Value("m2")}});
  CHECK(r.Code() == "custom.code" && r.Message() == "m2", "async custom code");
  CHECK(Call(SampleApiContract, "fail", {{"code", I(1)}, {"message", Value("m")}})
                .Message() == "fail.code: expected string, got integer",
        "async invalid argument");
  CHECK(Same(Call(SampleApiContract, "backgroundThreadName").value, Value("background")),
        "[Background] runs off the UI thread");
}

static void TestMeta() {
  auto r = Call({SampleApiContract.name + "#contract", 1, ""}, "describe");
  CHECK(Same(r.value, Value(Value::Map{{"version", I(1)},
                                       {"hash", Value("45efeb0992b0c1a3")},
                                       {"generator", I(1)}})),
        "describe");
  auto packet = Packet(5, SampleApiContract.Id(), 9);
  dispatch(packet.data(), packet.size());
  HostAnswer(SampleHost::Contract, 424242, 0, Value("late"));
  Drain();
  CHECK(inbox.empty(), "unknown kinds are harmless");
}

static void TestStreams(Impl &impl) {
  auto count = Stream("count");
  CHECK(Call(count, "listen", {{"total", I(3)}, {"intervalMilliseconds", I(5)}}).status == 0,
        "listen");
  for (int step = 1; step <= 3; ++step) {
    auto e = Call(count, "next");
    auto *value = Member(e, "value");
    CHECK(Same(e.Field("event"), Value("data")) && value &&
              Same(std::get<Value::Map>(value->data).at("step"), I(step)) &&
              Same(std::get<Value::Map>(value->data).at("msg"),
                   Value("step " + std::to_string(step))),
          "stream data " + std::to_string(step));
  }
  CHECK(Same(Call(count, "next").Field("event"), Value("end")), "stream end");
  Call(count, "cancel");
  impl.count_cancellations = 0;
  Call(count, "listen", {{"total", I(1000)}, {"intervalMilliseconds", I(2)}});
  CHECK(Same(Call(count, "next").Field("event"), Value("data")), "running stream delivers");
  Call(count, "cancel");
  CHECK(impl.count_cancellations == 1, "unsubscribe invokes the cancellation");
  CHECK(Call(count, "next").Code() == "not_listening", "not listening after cancel");
  impl.count_cancellations = 0;
  Call(count, "listen", {{"total", I(1000)}, {"intervalMilliseconds", I(2)}});
  Kind(count, 0, 3);
  CHECK(impl.count_cancellations == 1, "reset invokes the cancellation");
  auto failing = Stream("failingStream");
  Call(failing, "listen", {{"failAfter", I(2)}});
  CHECK(Same(Call(failing, "next").Field("value"), I(0)) &&
            Same(Call(failing, "next").Field("value"), I(1)),
        "data before the error");
  auto e = Call(failing, "next");
  CHECK(Same(e.Field("event"), Value("error")) &&
            Same(e.Field("code"), Value("sample.rejected")) &&
            Same(e.Field("message"), Value("boom")),
        "typed stream error");
  Call(failing, "cancel");
  Call(count, "listen", {{"total", Value("x")}, {"intervalMilliseconds", I(1)}});
  auto invalid = Call(count, "next");
  CHECK(Same(invalid.Field("code"), Value("invalid_argument")) &&
            Same(invalid.Field("message"),
                 Value("count.total: expected integer, got string")),
        "stream invalid argument");
  Call(count, "cancel");
  Call(count, "listen", {{"total", I(1000)}, {"intervalMilliseconds", I(50)}});
  CHECK(Call(count, "listen", {{"total", I(1)}, {"intervalMilliseconds", I(1)}}).Code() ==
            "busy",
        "one consumer");
  Call(count, "cancel");
}

static Value::Bytes HostReply(uint32_t status, const Value &value) {
  Value::Bytes bytes;
  Codec::Number(bytes, 1, 8);
  Codec::Number(bytes, status, 4);
  auto body = Codec::Encode(value);
  bytes.insert(bytes.end(), body.begin(), body.end());
  return bytes;
}
struct HostReq {
  uint64_t id = 0;
  uint32_t channel = 0, kind = 0;
  Value call;
};
static std::optional<HostReq> TakeFrom(std::deque<Value::Bytes> &queue) {
  Value::Bytes bytes;
  {
    std::lock_guard<std::mutex> lock(stub_mutex);
    if (queue.empty())
      return std::nullopt;
    bytes = queue.front();
    queue.pop_front();
  }
  Codec::Reader r{bytes.data(), bytes.size()};
  HostReq req;
  req.id = r.Number(8);
  req.channel = uint32_t(r.Number(4));
  req.kind = uint32_t(r.Number(4));
  if (bytes.size() > 16)
    req.call = r.Read();
  return req;
}
static void SetInvoke(int mode, Value::Bytes reply) {
  std::lock_guard<std::mutex> lock(stub_mutex);
  invoke_mode = mode;
  invoke_reply = std::move(reply);
}
static const Value &Field(const Value &map, const char *name) {
  return std::get<Value::Map>(map.data).at(name);
}

static void TestHost() {
  SetInvoke(0, HostReply(0, I(5)));
  auto r = Call(SampleApiContract, "callbackSum", {{"a", I(2)}, {"b", I(3)}});
  CHECK(Same(r.value, I(5)), "sync host call");
  auto request = TakeFrom(invokes);
  CHECK(request && request->id > 0 && request->channel == SampleHost::Contract.Id() &&
            request->kind == 1,
        "sync host request header");
  CHECK(request && Same(Field(request->call, "method"), Value("add")) &&
            Same(Field(request->call, "hash"), Value("6901a07a9c0951ac")) &&
            Same(Field(request->call, "arguments"),
                 Value(Value::Map{{"a", I(2)}, {"b", I(3)}})),
        "sync host request payload");
  SetInvoke(1, {});
  CHECK(Call(SampleApiContract, "callbackSum", {{"a", I(1)}, {"b", I(1)}}).Code() ==
            "missing_host",
        "no host is missing_host");
  SetInvoke(3, {});
  CHECK(Call(SampleApiContract, "callbackSum", {{"a", I(1)}, {"b", I(1)}}).Code() ==
            "sync_timeout",
        "status 3 is sync_timeout");
  SetInvoke(0, HostReply(1, Value::Map{{"code", Value("exception")},
                                       {"message", Value("host failed")},
                                       {"details", Value("T")}}));
  r = Call(SampleApiContract, "callbackSum", {{"a", I(1)}, {"b", I(1)}});
  CHECK(r.Code() == "exception" && r.Message() == "host failed" &&
            Same(r.Field("details"), Value("T")),
        "host error keeps code, message and details");
  SetInvoke(0, HostReply(0, Value("nope")));
  CHECK(Call(SampleApiContract, "callbackSum", {{"a", I(1)}, {"b", I(1)}}).Message() ==
            "add: expected integer, got string",
        "host result decode failure");

  int before;
  {
    std::lock_guard<std::mutex> lock(stub_mutex);
    before = invoke_calls;
  }
  std::string wrong;
  std::thread([&] {
    try {
      wrong = std::to_string(SampleHost::add(1, 2));
    } catch (const ChannelError &e) {
      wrong = e.code;
    }
  }).join();
  int after;
  {
    std::lock_guard<std::mutex> lock(stub_mutex);
    after = invoke_calls;
  }
  CHECK(wrong == "wrong_thread" && after == before,
        "main-thread host call off the UI thread is wrong_thread");
  SetInvoke(0, HostReply(0, Value("background-ok")));
  std::string kind;
  std::thread([&] { kind = SampleHost::threadKind(); }).join();
  CHECK(kind == "background-ok", "background host call from any thread");
  CHECK(Same(Call(SampleApiContract, "callbackThreadKind").value, Value("background-ok")),
        "callbackThreadKind");

  // Async host call resolved by kind 4.
  while (TakeFrom(posts)) {
  }
  auto id = Send(SampleApiContract, "callbackRoundTrip", {{"text", Value("hi")}});
  std::optional<HostReq> post;
  CHECK(Until([&] { return bool(post = TakeFrom(posts)); }), "async host request posted");
  CHECK(post && post->kind == 1 && post->channel == SampleHost::Contract.Id() &&
            Same(Field(post->call, "method"), Value("decorate")) &&
            Same(Field(post->call, "hash"), Value("6901a07a9c0951ac")) &&
            Same(Field(post->call, "arguments"), Value(Value::Map{{"text", Value("hi")}})),
        "async host request payload");
  CHECK(NoReply(id), "caller waits for kind 4");
  HostAnswer(SampleHost::Contract, post->id, 0, Value("hi!"));
  auto got = Take(id);
  CHECK(got && Same(got->value, Value("hi!")), "kind 4 resolves the async host call");
  HostAnswer(SampleHost::Contract, post->id, 0, Value("again"));
  Drain();
  CHECK(inbox.empty(), "duplicate kind 4 is ignored");
  id = Send(SampleApiContract, "callbackError", {{"code", Value("x")}});
  CHECK(Until([&] { return bool(post = TakeFrom(posts)); }), "async host request 2 posted");
  HostAnswer(SampleHost::Contract, post->id, 1,
             Value::Map{{"code", Value("host.fail")}, {"message", Value("m")},
                        {"details", Value()}});
  got = Take(id);
  CHECK(got && Same(got->value, Value("host.fail")), "host error maps to a typed code");

  // Native cancellation posts kind 2 and ignores the late reply.
  id = Send(SampleApiContract, "callbackRoundTrip", {{"text", Value("slow")}});
  CHECK(Until([&] { return bool(post = TakeFrom(posts)); }), "async host request 3 posted");
  Kind(SampleApiContract, id, 2);
  std::optional<HostReq> cancel;
  CHECK(Until([&] { return bool(cancel = TakeFrom(posts)); }), "cancel is posted");
  CHECK(cancel && cancel->kind == 2 && cancel->id == post->id &&
            cancel->channel == SampleHost::Contract.Id(),
        "cancel post header");
  HostAnswer(SampleHost::Contract, post->id, 0, Value("late"));
  CHECK(NoReply(id), "late reply after cancel is ignored");

  {
    std::lock_guard<std::mutex> lock(stub_mutex);
    post_status = 2;
  }
  id = Send(SampleApiContract, "callbackRoundTrip", {{"text", Value("full")}});
  got = Take(id);
  CHECK(got && got->Code() == "host_queue_full", "queue full status");
  {
    std::lock_guard<std::mutex> lock(stub_mutex);
    post_status = 0;
  }

  // Session reset fails pending host calls.
  std::optional<std::string> outcome;
  SampleHost::decorate("reset", [&](Result<std::string> result) {
    outcome = result.ok() ? "ok" : result.error().code;
  });
  CHECK(Until([&] { return bool(TakeFrom(posts)); }), "async host request 4 posted");
  Kind(SampleHost::Contract, 0, 3);
  CHECK(outcome && *outcome == "session_reset", "reset fails pending host calls");

  // A typed result.
  std::optional<Point> point;
  SampleHost::midpoint(Point{0, 0}, Point{2, 2}, [&](Result<Point> result) {
    if (result.ok())
      point = result.value();
  });
  CHECK(Until([&] { return bool(post = TakeFrom(posts)); }), "async host request 5 posted");
  CHECK(post && Same(Field(post->call, "arguments"),
                     Value(Value::Map{{"a", ChannelCodec<Point>::Encode(Point{0, 0})},
                                      {"b", ChannelCodec<Point>::Encode(Point{2, 2})}})),
        "typed host arguments");
  HostAnswer(SampleHost::Contract, post->id, 0, ChannelCodec<Point>::Encode(Point{1, 1}));
  CHECK(point && point->x == 1 && point->y == 1, "typed host result");
}

int main() {
  PluginRegistrar registrar(nullptr);
  auto impl = std::make_shared<Impl>();
  RegisterSampleApi(registrar, impl);
  SampleHost::Register(registrar);
  TestSync();
  TestValues();
  TestAsync(*impl);
  TestMeta();
  TestStreams(*impl);
  TestHost();
  Sleep(50);
  if (failures == 0) {
    std::cout << "PASS C++ typed contracts: " << checks << " checks\n";
    return 0;
  }
  std::cout << "FAILED " << failures << " of " << checks << " checks\n";
  return 1;
}
