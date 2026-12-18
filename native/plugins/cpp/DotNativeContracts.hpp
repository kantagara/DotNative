#pragma once
// Typed contract runtime (docs/plugin-channels.md). Generated
// <Plugin>.Contracts.g.hpp files use exactly the names declared here. Header-only, C++17.
#include "DotNativeEvents.hpp"
#include <charconv>
#include <chrono>
#include <cstdint>
#include <exception>
#include <limits>
#include <optional>
#include <ratio>
#include <set>
#include <sstream>

extern "C" {
// Async host call (any thread): 0 queued, -1 invalid, 2 queue full.
int32_t dotnative_host_post(const uint8_t *, size_t);
typedef void (*dotnative_host_reply_fn)(void *, const uint8_t *, size_t);
// Sync host call: 0 reply invoked once, 1 no host, 3 preview timeout, -1 invalid.
int32_t dotnative_host_invoke(const uint8_t *, size_t, dotnative_host_reply_fn,
                              void *);
}

namespace dotnative {

// ---------------------------------------------------------------- errors

// Throw a ChannelError (or a generated subclass) to reply with a stable code.
// Any other exception replies `native_error`.
struct ChannelError : std::runtime_error {
  std::string code;
  Value details;
  ChannelError(std::string error_code, const std::string &message,
               Value error_details = {})
      : std::runtime_error(message), code(std::move(error_code)),
        details(std::move(error_details)) {}
};

// A request value that does not match its declared type: `invalid_argument`.
struct DecodeError : ChannelError {
  DecodeError(const std::string &path, const std::string &reason)
      : ChannelError("invalid_argument",
                     path.empty() ? reason : path + ": " + reason) {}
};

namespace detail {
struct ErrorInfo {
  std::string code, message;
  Value details;
};
inline ErrorInfo Describe(std::exception_ptr error) {
  try {
    std::rethrow_exception(error);
  } catch (const ChannelError &e) {
    return {e.code, e.what(), e.details};
  } catch (const std::exception &e) {
    return {"native_error", e.what(), {}};
  } catch (...) {
    return {"native_error", "Native plugin threw an exception", {}};
  }
}
inline void Fail(const std::shared_ptr<Reply> &reply, std::exception_ptr error) {
  auto info = Describe(error);
  try {
    reply->Error(info.code, info.message, info.details);
  } catch (...) {
  }
}
} // namespace detail

// ---------------------------------------------------------------- values

// DateTimeOffset: 100 ns ticks since the Unix epoch (UTC) and the offset.
struct DateTime {
  using Ticks = std::chrono::duration<int64_t, std::ratio<1, 10000000>>;
  int64_t ticks = 0;
  int32_t offsetMinutes = 0;
  static DateTime FromTimePoint(std::chrono::system_clock::time_point time,
                                int32_t offset = 0) {
    return {std::chrono::duration_cast<Ticks>(time.time_since_epoch()).count(),
            offset};
  }
  std::chrono::system_clock::time_point ToTimePoint() const {
    return std::chrono::system_clock::time_point(
        std::chrono::duration_cast<std::chrono::system_clock::duration>(
            Ticks(ticks)));
  }
  bool operator==(const DateTime &o) const {
    return ticks == o.ticks && offsetMinutes == o.offsetMinutes;
  }
};
// TimeSpan: 100 ns ticks.
struct Duration {
  using Ticks = DateTime::Ticks;
  int64_t ticks = 0;
  template <class Rep, class Period>
  static Duration FromChrono(std::chrono::duration<Rep, Period> value) {
    return {std::chrono::duration_cast<Ticks>(value).count()};
  }
  Ticks ToChrono() const { return Ticks(ticks); }
  bool operator==(const Duration &o) const { return ticks == o.ticks; }
};

template <class T, class Enable = void> struct ChannelCodec;
template <class K, class Enable = void> struct ChannelKey;
template <class T> struct IsOptional : std::false_type {};
template <class T> struct IsOptional<std::optional<T>> : std::true_type {};

namespace detail {
template <class T> constexpr const char *IntegerName() {
  if constexpr (std::is_signed_v<T>)
    return sizeof(T) == 1 ? "Int8"
           : sizeof(T) == 2 ? "Int16"
           : sizeof(T) == 4 ? "Int32"
                            : "Int64";
  else
    return sizeof(T) == 1 ? "UInt8"
           : sizeof(T) == 2 ? "UInt16"
           : sizeof(T) == 4 ? "UInt32"
                            : "UInt64";
}
inline const Value &EmptyMap() {
  static const Value value{Value::Map{}};
  return value;
}
} // namespace detail

// A position inside a decoded request; failures carry its path.
class Reader {
  const Value *value_;
  std::string path_;

public:
  explicit Reader(const Value &value, std::string path = {})
      : value_(&value), path_(std::move(path)) {}
  // Root reader of a call's argument map (null means no arguments).
  static Reader Arguments(const Value &value, const std::string &method) {
    return Reader(std::holds_alternative<std::monostate>(value.data)
                      ? detail::EmptyMap()
                      : value,
                  method);
  }
  const Value &value() const { return *value_; }
  const std::string &path() const { return path_; }
  std::string Kind() const {
    static const char *names[] = {"null",  "bool", "integer", "double",
                                  "string", "bytes", "list",    "map"};
    return names[value_->data.index()];
  }
  DecodeError Fail(const std::string &reason) const {
    return DecodeError(path_, reason);
  }
  DecodeError Mismatch(const std::string &expected) const {
    return Fail("expected " + expected + ", got " + Kind());
  }
  std::string Child(std::string_view name) const {
    return path_.empty() ? std::string(name) : path_ + "." + std::string(name);
  }
  template <class T> T Decode() const { return ChannelCodec<T>::Decode(*this); }
  // Member `name` of the map at this reader. A missing member is null for
  // optional types and an error otherwise.
  template <class T> T Read(std::string_view name) const {
    const auto &map = Map();
    auto found = map.find(std::string(name));
    if (found == map.end()) {
      if constexpr (IsOptional<T>::value)
        return T{};
      else
        throw DecodeError(Child(name), "is required");
    }
    return Reader(found->second, Child(name)).Decode<T>();
  }
  // Like Read, but a missing member yields `fallback`.
  template <class T> T ReadOr(std::string_view name, T fallback) const {
    const auto &map = Map();
    auto found = map.find(std::string(name));
    if (found == map.end())
      return fallback;
    return Reader(found->second, Child(name)).Decode<T>();
  }
  const Value::Map &Map() const {
    if (auto *map = std::get_if<Value::Map>(&value_->data))
      return *map;
    throw Mismatch("map");
  }
  int64_t Int64() const {
    if (auto *n = std::get_if<int64_t>(&value_->data))
      return *n;
    throw Mismatch("integer");
  }
  double Double() const {
    if (auto *d = std::get_if<double>(&value_->data))
      return *d;
    if (auto *n = std::get_if<int64_t>(&value_->data))
      return double(*n);
    throw Mismatch("number");
  }
  const std::string &String() const {
    if (auto *s = std::get_if<std::string>(&value_->data))
      return *s;
    throw Mismatch("string");
  }
  template <class T> T Integer() const {
    auto n = Int64();
    if constexpr (std::is_unsigned_v<T> && sizeof(T) == 8) {
      return static_cast<T>(n); // ulong: two's-complement bit pattern
    } else {
      if (n < int64_t((std::numeric_limits<T>::min)()) ||
          n > int64_t((std::numeric_limits<T>::max)()))
        throw Fail(std::to_string(n) + " is out of range for " +
                   detail::IntegerName<T>());
      return static_cast<T>(n);
    }
  }
  std::vector<Reader> Elements() const {
    auto *list = std::get_if<Value::List>(&value_->data);
    if (!list)
      throw Mismatch("list");
    std::vector<Reader> result;
    for (size_t i = 0; i < list->size(); ++i)
      result.emplace_back((*list)[i], path_ + "[" + std::to_string(i) + "]");
    return result;
  }
  std::vector<std::pair<std::string, Reader>> Entries() const {
    std::vector<std::pair<std::string, Reader>> result;
    for (const auto &item : Map())
      result.emplace_back(item.first,
                          Reader(item.second, path_ + "[" + item.first + "]"));
    return result;
  }
};

// Generated types customise the codec through ADL: `ChannelDecode(reader, T*)`
// and `ChannelEncode(value)` declared next to the type.
template <class T, class Enable> struct ChannelCodec {
  static T Decode(const Reader &reader) {
    return ChannelDecode(reader, static_cast<T *>(nullptr));
  }
  static Value Encode(const T &value) { return ChannelEncode(value); }
};
template <> struct ChannelCodec<bool> {
  static bool Decode(const Reader &reader) {
    if (auto *b = std::get_if<bool>(&reader.value().data))
      return *b;
    throw reader.Mismatch("bool");
  }
  static Value Encode(bool value) { return Value(value); }
};
template <class T>
struct ChannelCodec<T, std::enable_if_t<std::is_integral_v<T> &&
                                        !std::is_same_v<T, bool>>> {
  static T Decode(const Reader &reader) { return reader.Integer<T>(); }
  static Value Encode(T value) { return Value(static_cast<int64_t>(value)); }
};
template <> struct ChannelCodec<float> {
  static float Decode(const Reader &reader) {
    return static_cast<float>(reader.Double());
  }
  static Value Encode(float value) { return Value(double(value)); }
};
template <> struct ChannelCodec<double> {
  static double Decode(const Reader &reader) { return reader.Double(); }
  static Value Encode(double value) { return Value(value); }
};
// string also carries decimal, Guid and Uri; they are not validated natively.
template <> struct ChannelCodec<std::string> {
  static std::string Decode(const Reader &reader) { return reader.String(); }
  static Value Encode(const std::string &value) { return Value(value); }
};
template <> struct ChannelCodec<std::vector<uint8_t>> {
  static std::vector<uint8_t> Decode(const Reader &reader) {
    if (auto *bytes = std::get_if<Value::Bytes>(&reader.value().data))
      return *bytes;
    throw reader.Mismatch("bytes");
  }
  static Value Encode(const std::vector<uint8_t> &value) { return Value(value); }
};
template <> struct ChannelCodec<DateTime> {
  static DateTime Decode(const Reader &reader) {
    auto items = reader.Elements();
    if (items.size() != 2)
      throw reader.Fail("expected [ticks, offsetMinutes]");
    auto offset = items[1].Decode<int32_t>();
    if (offset < -840 || offset > 840)
      throw items[1].Fail(std::to_string(offset) +
                          " is out of range for an offset in minutes");
    return {items[0].Int64(), offset};
  }
  static Value Encode(const DateTime &value) {
    return Value(Value::List{Value(value.ticks),
                             Value(int64_t(value.offsetMinutes))});
  }
};
template <> struct ChannelCodec<Duration> {
  static Duration Decode(const Reader &reader) { return {reader.Int64()}; }
  static Value Encode(const Duration &value) { return Value(value.ticks); }
};
template <class T> struct ChannelCodec<std::optional<T>> {
  static std::optional<T> Decode(const Reader &reader) {
    if (std::holds_alternative<std::monostate>(reader.value().data))
      return std::nullopt;
    return reader.Decode<T>();
  }
  static Value Encode(const std::optional<T> &value) {
    return value ? ChannelCodec<T>::Encode(*value) : Value();
  }
};
template <class T> struct ChannelCodec<std::vector<T>> {
  static std::vector<T> Decode(const Reader &reader) {
    std::vector<T> result;
    for (const auto &item : reader.Elements())
      result.push_back(item.Decode<T>());
    return result;
  }
  static Value Encode(const std::vector<T> &value) {
    Value::List list;
    for (const auto &item : value)
      list.push_back(ChannelCodec<T>::Encode(item));
    return Value(std::move(list));
  }
};
// Dictionary keys: string, or an integer as an invariant decimal string.
template <> struct ChannelKey<std::string> {
  static const char *Name() { return "String"; }
  static std::optional<std::string> Parse(const std::string &text) {
    return text;
  }
  static std::string Format(const std::string &key) { return key; }
};
template <class K>
struct ChannelKey<K, std::enable_if_t<std::is_integral_v<K> &&
                                      !std::is_same_v<K, bool>>> {
  static const char *Name() { return detail::IntegerName<K>(); }
  static std::optional<K> Parse(const std::string &text) {
    K key{};
    auto end = text.data() + text.size();
    auto parsed = std::from_chars(text.data(), end, key);
    if (parsed.ec != std::errc() || parsed.ptr != end)
      return std::nullopt;
    return key;
  }
  static std::string Format(K key) { return std::to_string(key); }
};
template <class K, class V> struct ChannelCodec<std::map<K, V>> {
  static std::map<K, V> Decode(const Reader &reader) {
    std::map<K, V> result;
    for (const auto &entry : reader.Entries()) {
      auto key = ChannelKey<K>::Parse(entry.first);
      if (!key)
        throw entry.second.Fail("'" + entry.first + "' is not a valid " +
                                ChannelKey<K>::Name() + " key");
      result.emplace(*key, entry.second.Decode<V>());
    }
    return result;
  }
  static Value Encode(const std::map<K, V> &value) {
    Value::Map map;
    for (const auto &item : value)
      map.emplace(ChannelKey<K>::Format(item.first),
                  ChannelCodec<V>::Encode(item.second));
    return Value(std::move(map));
  }
};

// ---------------------------------------------------------------- identity

struct ChannelContract {
  std::string name;
  uint32_t version;
  std::string hash;
  static constexpr int64_t generator = 1;
  uint32_t Id() const { return detail::ChannelIdentity(name, version); }
};

// Registers `name#contract` v1 with `describe` -> {version, hash, generator}.
inline void RegisterMeta(const PluginRegistrar &registrar,
                         const ChannelContract &contract) {
  registrar.Channel(contract.name + "#contract", 1)
      .Handle("describe", [contract](const Value &, std::shared_ptr<Reply> reply) {
        reply->Success(Value::Map{
            {"version", Value(int64_t(contract.version))},
            {"hash", Value(contract.hash)},
            {"generator", Value(ChannelContract::generator)}});
      });
}

// ---------------------------------------------------------------- calls

// Runs `body` (returns the encoded result) inline; errors become the reply.
template <class F>
void CallSync(const std::shared_ptr<Reply> &reply, F &&body) {
  try {
    reply->Success(body());
  } catch (...) {
    detail::Fail(reply, std::current_exception());
  }
}

namespace detail {
struct CompleterState {
  std::shared_ptr<Reply> reply;
  std::mutex mutex;
  bool cancelled = false;
  std::function<void()> on_cancel;
  void Install(const std::shared_ptr<CompleterState> &self) {
    std::weak_ptr<CompleterState> weak = self;
    reply->OnCancel = [weak] {
      auto state = weak.lock();
      if (!state)
        return;
      std::function<void()> handler;
      {
        std::lock_guard<std::mutex> lock(state->mutex);
        state->cancelled = true;
        handler = std::move(state->on_cancel);
        state->on_cancel = nullptr;
      }
      if (handler)
        handler();
    };
  }
};
} // namespace detail

// Completion of an async method: copyable, and any copy may complete from any
// thread. Only the first completion counts.
template <class T> class Completer {
  std::shared_ptr<detail::CompleterState> state_;

public:
  explicit Completer(std::shared_ptr<Reply> reply)
      : state_(std::make_shared<detail::CompleterState>()) {
    state_->reply = std::move(reply);
    state_->Install(state_);
  }
  void Success(const T &value) const {
    try {
      state_->reply->Success(ChannelCodec<T>::Encode(value));
    } catch (...) {
      detail::Fail(state_->reply, std::current_exception());
    }
  }
  void Failure(std::exception_ptr error) const {
    detail::Fail(state_->reply, std::move(error));
  }
  template <class E, class = std::enable_if_t<std::is_base_of_v<std::exception, E>>>
  void Failure(const E &error) const {
    Failure(std::make_exception_ptr(error));
  }
  void Failure(const std::string &code, const std::string &message,
               Value details = {}) const {
    Failure(ChannelError(code, message, std::move(details)));
  }
  // Registers the cancellation hook (kind 2 or session reset); runs
  // immediately when already cancelled. The last registration wins.
  void OnCancel(std::function<void()> handler) const {
    bool now;
    {
      std::lock_guard<std::mutex> lock(state_->mutex);
      now = state_->cancelled;
      if (!now)
        state_->on_cancel = handler;
    }
    if (now && handler)
      handler();
  }
  bool IsCancelled() const {
    std::lock_guard<std::mutex> lock(state_->mutex);
    return state_->cancelled;
  }
};
template <> class Completer<void> {
  std::shared_ptr<detail::CompleterState> state_;

public:
  explicit Completer(std::shared_ptr<Reply> reply)
      : state_(std::make_shared<detail::CompleterState>()) {
    state_->reply = std::move(reply);
    state_->Install(state_);
  }
  void Success() const {
    try {
      state_->reply->Success(Value());
    } catch (...) {
      detail::Fail(state_->reply, std::current_exception());
    }
  }
  void Failure(std::exception_ptr error) const {
    detail::Fail(state_->reply, std::move(error));
  }
  template <class E, class = std::enable_if_t<std::is_base_of_v<std::exception, E>>>
  void Failure(const E &error) const {
    Failure(std::make_exception_ptr(error));
  }
  void Failure(const std::string &code, const std::string &message,
               Value details = {}) const {
    Failure(ChannelError(code, message, std::move(details)));
  }
  void OnCancel(std::function<void()> handler) const {
    bool now;
    {
      std::lock_guard<std::mutex> lock(state_->mutex);
      now = state_->cancelled;
      if (!now)
        state_->on_cancel = handler;
    }
    if (now && handler)
      handler();
  }
  bool IsCancelled() const {
    std::lock_guard<std::mutex> lock(state_->mutex);
    return state_->cancelled;
  }
};

// Async method on the UI thread: `start` decodes the arguments and calls the
// implementation with the completer.
template <class T, class F>
void CallAsync(const std::shared_ptr<Reply> &reply, F &&start) {
  Completer<T> completer(reply);
  try {
    start(completer);
  } catch (...) {
    completer.Failure(std::current_exception());
  }
}

// [Background]: `prepare` decodes on the UI thread and returns the work, which
// runs on a worker thread; the completer may finish from there.
template <class T, class F>
void CallBackground(const std::shared_ptr<Reply> &reply, F &&prepare) {
  Completer<T> completer(reply);
  std::function<void(Completer<T>)> work;
  try {
    work = prepare();
  } catch (...) {
    completer.Failure(std::current_exception());
    return;
  }
  std::thread([work = std::move(work), completer] {
    try {
      work(completer);
    } catch (...) {
      completer.Failure(std::current_exception());
    }
  }).detach();
}

// ---------------------------------------------------------------- streams

// Typed event sink: usable from any thread (the event channel serialises).
template <class T> class StreamSink {
  EventSink sink_;

public:
  explicit StreamSink(EventSink sink) : sink_(std::move(sink)) {}
  void Success(const T &value) const {
    sink_.Success(ChannelCodec<T>::Encode(value));
  }
  // Terminates the stream with an error (typed errors keep their code).
  void Failure(std::exception_ptr error) const {
    auto info = detail::Describe(std::move(error));
    sink_.Error(info.code, info.message, info.details);
  }
  template <class E, class = std::enable_if_t<std::is_base_of_v<std::exception, E>>>
  void Failure(const E &error) const {
    Failure(std::make_exception_ptr(error));
  }
  void EndOfStream() const { sink_.EndOfStream(); }
};

namespace detail {
struct Subscription {
  std::mutex mutex;
  std::function<void()> cancel;
  bool finished = false;
};
} // namespace detail

// Registers the event channel `name#method` of a stream method. `listen`
// receives the raw `listen` arguments and a sink and returns the cancellation,
// which runs at most once, when the consumer unsubscribes or the session
// resets. Throwing from `listen` terminates the stream with the mapped error.
template <class T, class Listen>
void RegisterStream(const PluginRegistrar &registrar,
                    const ChannelContract &contract, const std::string &method,
                    Listen listen) {
  auto subscription = std::make_shared<detail::Subscription>();
  EventChannel(
      registrar, contract.name + "#" + method,
      [subscription, listen](const Value &arguments, EventSink sink) {
        {
          std::lock_guard<std::mutex> lock(subscription->mutex);
          subscription->cancel = nullptr;
          subscription->finished = false;
        }
        StreamSink<T> typed(std::move(sink));
        std::function<void()> cancel;
        try {
          cancel = listen(arguments, typed);
        } catch (...) {
          typed.Failure(std::current_exception());
          return;
        }
        bool now;
        {
          std::lock_guard<std::mutex> lock(subscription->mutex);
          now = subscription->finished;
          if (!now)
            subscription->cancel = cancel;
        }
        if (now && cancel)
          cancel();
      },
      [subscription](const Value &) {
        std::function<void()> cancel;
        {
          std::lock_guard<std::mutex> lock(subscription->mutex);
          subscription->finished = true;
          cancel = std::move(subscription->cancel);
          subscription->cancel = nullptr;
        }
        if (cancel)
          cancel();
      },
      contract.version);
}

// ---------------------------------------------------------------- host calls

enum class HostThread {
  Main, // the platform UI thread only (wrong_thread otherwise)
  Any
};

template <class T> class Result {
  std::optional<T> value_;
  std::optional<ChannelError> error_;

public:
  static Result Ok(T value) {
    Result r;
    r.value_ = std::move(value);
    return r;
  }
  static Result Fail(ChannelError error) {
    Result r;
    r.error_ = std::move(error);
    return r;
  }
  bool ok() const { return !error_; }
  const T &value() const { return *value_; }
  const ChannelError &error() const { return *error_; }
};
template <> class Result<void> {
  std::optional<ChannelError> error_;

public:
  static Result Ok() { return Result(); }
  static Result Fail(ChannelError error) {
    Result r;
    r.error_ = std::move(error);
    return r;
  }
  bool ok() const { return !error_; }
  const ChannelError &error() const { return *error_; }
};

inline bool IsUiThread() {
  return detail::ui_thread == std::thread::id() ||
         detail::ui_thread == std::this_thread::get_id();
}

namespace detail {
struct HostOutcome {
  std::optional<Value> value;
  std::optional<ChannelError> error;
};
inline HostOutcome MakeOutcome(uint32_t status, const Value &value) {
  if (status == 0)
    return {value, std::nullopt};
  if (status == 2)
    return {std::nullopt,
            ChannelError("cancelled", "The host call was cancelled")};
  const Value::Map *fields = std::get_if<Value::Map>(&value.data);
  auto text = [&](const char *key, const char *fallback) {
    if (fields) {
      auto it = fields->find(key);
      if (it != fields->end())
        if (auto *s = std::get_if<std::string>(&it->second.data))
          return *s;
    }
    return std::string(fallback);
  };
  Value details;
  if (fields && fields->count("details"))
    details = fields->at("details");
  return {std::nullopt,
          ChannelError(text("code", "host_error"),
                       text("message", "Host call failed"), details)};
}
struct HostPending {
  uint64_t id = 0;
  uint32_t channel = 0;
  std::mutex mutex;
  bool done = false;
  std::function<void(HostOutcome)> resolve;
  bool Finish(HostOutcome outcome) {
    std::function<void(HostOutcome)> callback;
    {
      std::lock_guard<std::mutex> lock(mutex);
      if (done)
        return false;
      done = true;
      callback = std::move(resolve);
    }
    if (callback)
      callback(std::move(outcome));
    return true;
  }
};
inline std::atomic<uint64_t> host_counter{0};
inline std::mutex host_mutex;
inline std::map<uint64_t, std::shared_ptr<HostPending>> host_pending;
inline std::set<uint32_t> host_registered;

inline Value::Bytes HostPacket(uint64_t id, uint32_t channel, uint32_t kind,
                               const Value::Bytes &payload = {}) {
  Value::Bytes packet;
  Codec::Number(packet, id, 8);
  Codec::Number(packet, channel, 4);
  Codec::Number(packet, kind, 4);
  packet.insert(packet.end(), payload.begin(), payload.end());
  return packet;
}
inline Value::Bytes HostRequest(uint64_t id, const ChannelContract &contract,
                                const std::string &method,
                                const Value::Map &arguments) {
  Value::Bytes payload;
  try {
    payload = Codec::Encode(Value::Map{{"method", Value(method)},
                                       {"arguments", Value(arguments)},
                                       {"hash", Value(contract.hash)}});
  } catch (const std::exception &) {
    throw ChannelError("invalid_request",
                       "Host call arguments exceed codec limits");
  }
  return HostPacket(id, contract.Id(), 1, payload);
}
inline std::shared_ptr<HostPending> TakeHostPending(uint64_t id) {
  std::lock_guard<std::mutex> lock(host_mutex);
  auto it = host_pending.find(id);
  if (it == host_pending.end())
    return nullptr;
  auto pending = it->second;
  host_pending.erase(it);
  return pending;
}
// Registers the contract's channel so kind 4 answers reach us. UI thread only;
// returns false when called elsewhere before the first registration.
inline bool EnsureHostChannel(const ChannelContract &contract) {
  auto id = contract.Id();
  {
    std::lock_guard<std::mutex> lock(host_mutex);
    if (host_registered.count(id))
      return true;
  }
  if (!IsUiThread())
    return false;
  auto &channel = PluginRegistrar(nullptr).Channel(id);
  channel.OnHostReply = [](uint64_t call, uint32_t status, const Value &value) {
    if (auto pending = TakeHostPending(call))
      pending->Finish(MakeOutcome(status, value));
  };
  channel.OnReset = [id] {
    std::vector<std::shared_ptr<HostPending>> failed;
    {
      std::lock_guard<std::mutex> lock(host_mutex);
      for (auto it = host_pending.begin(); it != host_pending.end();) {
        if (it->second->channel == id) {
          failed.push_back(it->second);
          it = host_pending.erase(it);
        } else
          ++it;
      }
    }
    for (auto &pending : failed)
      pending->Finish(
          {std::nullopt,
           ChannelError("session_reset",
                        "The native session was reset during a host call")});
  };
  std::lock_guard<std::mutex> lock(host_mutex);
  host_registered.insert(id);
  return true;
}
struct SyncBox {
  Value::Bytes reply;
};
inline void SyncReply(void *context, const uint8_t *bytes, size_t count) {
  if (context && bytes)
    static_cast<SyncBox *>(context)->reply.assign(bytes, bytes + count);
}
} // namespace detail

namespace HostCall {
// Registers the callback contract's channel; call once from the plugin entry
// (UI thread) before the first async host call from another thread.
inline void Register(const PluginRegistrar &, const ChannelContract &contract) {
  detail::EnsureHostChannel(contract);
}

// Synchronous host call (dotnative_host_invoke). Main requires the UI thread.
inline Value Invoke(const ChannelContract &contract, const std::string &method,
                    const Value::Map &arguments, HostThread thread) {
  if (thread == HostThread::Main && !IsUiThread())
    throw ChannelError("wrong_thread",
                       contract.name + "." + method +
                           " must be called on the platform UI thread");
  auto request = detail::HostRequest(++detail::host_counter, contract, method,
                                     arguments);
  detail::SyncBox box;
  auto status = dotnative_host_invoke(request.data(), request.size(),
                                      detail::SyncReply, &box);
  if (status == 1)
    throw ChannelError("missing_host",
                       "No C# host is registered for " + contract.name);
  if (status == 3)
    throw ChannelError("sync_timeout", "The sync host call " + contract.name +
                                           "." + method + " timed out");
  if (status != 0 || box.reply.size() < 12)
    throw ChannelError("host_post_failed", "The C# host rejected the call");
  Codec::Reader reader{box.reply.data(), box.reply.size()};
  reader.Number(8);
  auto code = uint32_t(reader.Number(4));
  Value value;
  try {
    value = reader.Read();
  } catch (const std::exception &) {
    throw ChannelError("invalid_reply", "Malformed host reply");
  }
  auto outcome = detail::MakeOutcome(code, value);
  if (outcome.error)
    throw *outcome.error;
  return *outcome.value;
}

// Asynchronous host call (dotnative_host_post, answered by a kind 4 packet).
// `callback` runs on the UI thread (or on the calling thread for immediate
// failures and cancellation). The returned function cancels the call: it
// posts kind 2 and completes the callback with a `cancelled` error.
template <class T>
std::function<void()>
InvokeAsync(const ChannelContract &contract, const std::string &method,
            const Value::Map &arguments,
            std::function<void(Result<T>)> callback) {
  auto finish = [callback, method](detail::HostOutcome outcome) {
    if (outcome.error)
      return callback(Result<T>::Fail(*outcome.error));
    try {
      if constexpr (std::is_void_v<T>)
        return callback(Result<T>::Ok());
      else
        return callback(Result<T>::Ok(
            ChannelCodec<T>::Decode(Reader(*outcome.value, method))));
    } catch (const ChannelError &error) {
      callback(Result<T>::Fail(error));
    } catch (const std::exception &error) {
      callback(Result<T>::Fail(ChannelError("native_error", error.what())));
    }
  };
  auto pending = std::make_shared<detail::HostPending>();
  pending->id = ++detail::host_counter;
  pending->channel = contract.Id();
  pending->resolve = finish;
  Value::Bytes request;
  try {
    request = detail::HostRequest(pending->id, contract, method, arguments);
  } catch (const ChannelError &error) {
    pending->Finish({std::nullopt, error});
    return [] {};
  }
  if (!detail::EnsureHostChannel(contract)) {
    pending->Finish(
        {std::nullopt,
         ChannelError("host_not_registered",
                      "Call " + contract.name +
                          "::Register on the UI thread before async host "
                          "calls from other threads")});
    return [] {};
  }
  {
    std::lock_guard<std::mutex> lock(detail::host_mutex);
    detail::host_pending[pending->id] = pending;
  }
  auto status = dotnative_host_post(request.data(), request.size());
  if (status != 0) {
    detail::TakeHostPending(pending->id);
    pending->Finish(
        {std::nullopt,
         ChannelError(status == 2 ? "host_queue_full" : "host_post_failed",
                      "The C# host rejected the call (status " +
                          std::to_string(status) + ")")});
    return [] {};
  }
  return [pending, channel = contract.Id()] {
    detail::TakeHostPending(pending->id);
    if (pending->Finish(
            {std::nullopt,
             ChannelError("cancelled", "The host call was cancelled")})) {
      auto packet = detail::HostPacket(pending->id, channel, 2);
      dotnative_host_post(packet.data(), packet.size());
    }
  };
}
} // namespace HostCall
} // namespace dotnative
