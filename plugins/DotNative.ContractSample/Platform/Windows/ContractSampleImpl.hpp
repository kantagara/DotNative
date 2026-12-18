#pragma once
// Native side of the reference contract (tests/contracts/ReferenceContract.cs) for the C++
// platforms. No GTK or Win32 dependency: timers are std::thread based and results go through the
// SDK's completers and sinks, which marshal back to the UI thread. Platform/Linux and
// Platform/Windows carry identical copies of this header.
#include "DotNative.ContractSample.Contracts.g.hpp"

#include <atomic>
#include <chrono>
#include <cstdio>
#include <memory>
#include <string>
#include <thread>

namespace DotNative::ContractSample {

class ContractSampleImpl : public SampleApi {
public:
  int32_t add(int32_t a, int32_t b) override {
    return static_cast<int32_t>(static_cast<uint32_t>(a) + static_cast<uint32_t>(b));
  }
  void reset() override { delay_cancelled_ = false; }
  std::string describe(const Point &point, Shade shade, const std::optional<int32_t> &precision,
                       const std::string &prefix) override {
    return prefix + ":" + Coordinate(point.x, precision) + ":" + Coordinate(point.y, precision) +
           ":" + std::to_string(static_cast<int64_t>(shade)) + ":" +
           (precision ? std::to_string(*precision) : std::string("-"));
  }
  Scalars echoScalars(const Scalars &value) override { return value; }
  Nullables echoNullables(const Nullables &value) override { return value; }
  Collections echoCollections(const Collections &value) override { return value; }
  std::string threadName() override { return ThreadLabel(); }
  int32_t failSync(const std::string &code) override {
    throw dotnative::ChannelError(code, "sync failure: " + code, dotnative::Value("detail"));
  }
  int32_t callbackSum(int32_t a, int32_t b) override { return SampleHost::add(a, b); }
  void ping(dotnative::Completer<void> result) override { result.Success(); }
  void roundTripScalars(const Scalars &value, dotnative::Completer<Scalars> result) override {
    result.Success(value);
  }
  void roundTripCollections(const std::optional<Collections> &value,
                            dotnative::Completer<std::optional<Collections>> result) override {
    result.Success(value);
  }
  void delay(int32_t milliseconds, dotnative::Completer<int32_t> result) override {
    if (milliseconds < 0) {
      result.Failure(SampleNotFoundException("A delay cannot be negative."));
      return;
    }
    delay_cancelled_ = false;
    auto cancelled = std::make_shared<std::atomic<bool>>(false);
    auto flag = &delay_cancelled_;
    result.OnCancel([flag, cancelled] {
      *flag = true;
      *cancelled = true;
    });
    std::thread([result, cancelled, milliseconds] {
      for (int waited = 0; waited < milliseconds && !*cancelled; waited += 2)
        std::this_thread::sleep_for(std::chrono::milliseconds(2));
      if (!*cancelled)
        result.Success(milliseconds);
    }).detach();
  }
  void wasCancelled(dotnative::Completer<bool> result) override {
    result.Success(delay_cancelled_.load());
  }
  void backgroundThreadName(dotnative::Completer<std::string> result) override {
    result.Success(ThreadLabel());
  }
  void fail(const std::string &code, const std::string &message,
            dotnative::Completer<void> result) override {
    result.Failure(dotnative::ChannelError(code, message));
  }
  void callbackRoundTrip(const std::string &text,
                         dotnative::Completer<std::string> result) override {
    auto cancel = SampleHost::decorate(text, [result](dotnative::Result<std::string> outcome) {
      if (outcome.ok())
        result.Success(outcome.value());
      else
        result.Failure(outcome.error());
    });
    result.OnCancel(cancel);
  }
  void callbackError(const std::string &code, dotnative::Completer<std::string> result) override {
    SampleHost::fail(code, [result](dotnative::Result<void> outcome) {
      result.Success(outcome.ok() ? std::string("none") : outcome.error().code);
    });
  }
  void callbackThreadKind(dotnative::Completer<std::string> result) override {
    std::thread([result] {
      try {
        result.Success(SampleHost::threadKind());
      } catch (...) {
        result.Failure(std::current_exception());
      }
    }).detach();
  }
  std::function<void()> count(int32_t total, int32_t intervalMilliseconds,
                              dotnative::StreamSink<Progress> sink) override {
    auto stop = std::make_shared<std::atomic<bool>>(false);
    std::thread([=] {
      for (int32_t step = 1; step <= total; ++step) {
        if (*stop)
          return;
        sink.Success(Progress{step, total, "step " + std::to_string(step)});
        if (intervalMilliseconds > 0)
          std::this_thread::sleep_for(std::chrono::milliseconds(intervalMilliseconds));
      }
      if (!*stop)
        sink.EndOfStream();
    }).detach();
    return [stop] { *stop = true; };
  }
  std::function<void()> failingStream(int32_t failAfter,
                                      dotnative::StreamSink<int32_t> sink) override {
    for (int32_t i = 0; i < failAfter; ++i)
      sink.Success(i);
    sink.Failure(SampleNotFoundException("stream failed after " + std::to_string(failAfter)));
    return [] {};
  }

private:
  static std::string ThreadLabel() { return dotnative::IsUiThread() ? "main" : "background"; }
  static std::string Coordinate(double value, const std::optional<int32_t> &precision) {
    char text[512];
    if (precision && *precision >= 0)
      std::snprintf(text, sizeof text, "%.*f", *precision > 100 ? 100 : *precision, value);
    else
      std::snprintf(text, sizeof text, "%.15g", value);
    return text;
  }
  std::atomic<bool> delay_cancelled_{false};
};

} // namespace DotNative::ContractSample
