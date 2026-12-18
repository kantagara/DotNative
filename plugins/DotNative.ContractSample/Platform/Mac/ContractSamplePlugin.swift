import Foundation

// Native side of the reference contract (tests/contracts/ReferenceContract.cs). It implements the
// generated `SampleApi` protocol; the behaviour is documented next to each method in the contract
// and exercised by tests/native/ContractApp. iOS and macOS share this file's content: it needs
// nothing from UIKit or AppKit.

private func formatCoordinate(_ value: Double, precision: Int32?) -> String {
  if let precision = precision, precision >= 0 {
    return String(format: "%.\(precision)f", value)
  }
  if value.isFinite, value == value.rounded(), abs(value) < 1e15 { return String(Int64(value)) }
  return "\(value)"
}

private func shadeNumber(_ shade: Shade) -> Int64 { shade.raw }

private final class StopFlag: @unchecked Sendable {
  private let lock = NSLock()
  private var value = false
  var isSet: Bool {
    lock.lock()
    defer { lock.unlock() }
    return value
  }
  func set() {
    lock.lock()
    value = true
    lock.unlock()
  }
}

@MainActor private final class ContractSampleImpl: SampleApi {
  var delayCancelled = false

  func add(a: Int32, b: Int32) throws -> Int32 { a &+ b }
  func reset() throws { delayCancelled = false }
  func describe(point: Point, shade: Shade, precision: Int32?, prefix: String) throws -> String {
    let x = formatCoordinate(point.x, precision: precision)
    let y = formatCoordinate(point.y, precision: precision)
    return "\(prefix):\(x):\(y):\(shadeNumber(shade)):\(precision.map { String($0) } ?? "-")"
  }
  func echoScalars(value: Scalars) throws -> Scalars { value }
  func echoNullables(value: Nullables) throws -> Nullables { value }
  func echoCollections(value: Collections) throws -> Collections { value }
  func threadName() throws -> String { pthread_main_np() != 0 ? "main" : "background" }
  func failSync(code: String) throws -> Int32 {
    throw ChannelFailure(code, "sync failure: \(code)", details: .string("detail"))
  }
  func callbackSum(a: Int32, b: Int32) throws -> Int32 { try SampleHost.add(a: a, b: b) }
  func ping() async throws {}
  func roundTripScalars(value: Scalars) async throws -> Scalars { value }
  func roundTripCollections(value: Collections?) async throws -> Collections? { value }
  func delay(milliseconds: Int32) async throws -> Int32 {
    if milliseconds < 0 { throw SampleNotFoundError("A delay cannot be negative.") }
    delayCancelled = false
    do {
      try await Task.sleep(nanoseconds: UInt64(milliseconds) * 1_000_000)
      return milliseconds
    } catch {
      delayCancelled = true
      throw error
    }
  }
  func wasCancelled() async throws -> Bool { delayCancelled }
  nonisolated func backgroundThreadName() async throws -> String {
    pthread_main_np() != 0 ? "main" : "background"
  }
  func fail(code: String, message: String) async throws {
    throw ChannelFailure(code, message)
  }
  func callbackRoundTrip(text: String) async throws -> String {
    try await SampleHost.decorate(text: text)
  }
  func callbackError(code: String) async throws -> String {
    do {
      try await SampleHost.fail(code: code)
      return "none"
    } catch is CancellationError {
      return "cancelled"
    } catch {
      return ChannelErrors.describe(error).code
    }
  }
  func callbackThreadKind() async throws -> String {
    try await Task.detached { try SampleHost.threadKind() }.value
  }
  func count(total: Int32, intervalMilliseconds: Int32, sink: NativeStreamSink<Progress>) throws
    -> NativeStreamCancellation
  {
    let stop = StopFlag()
    DispatchQueue.global().async {
      var step: Int32 = 1
      while step <= total {
        if stop.isSet { return }
        sink.success(Progress(step: step, total: total, msg: "step \(step)"))
        step += 1
        if intervalMilliseconds > 0 {
          Thread.sleep(forTimeInterval: Double(intervalMilliseconds) / 1000)
        }
      }
      if !stop.isSet { sink.endOfStream() }
    }
    return NativeStreamCancellation { stop.set() }
  }
  func failingStream(failAfter: Int32, sink: NativeStreamSink<Int32>) throws
    -> NativeStreamCancellation
  {
    for i in 0..<max(failAfter, 0) { sink.success(i) }
    sink.failure(SampleNotFoundError("stream failed after \(failAfter)"))
    return NativeStreamCancellation {}
  }
}

@MainActor final class ContractSamplePlugin {
  private static var instance: ContractSampleImpl?
  static func register() {
    guard instance == nil else { return }
    let implementation = ContractSampleImpl()
    instance = implementation
    SampleApiChannel.register(implementation)
  }
}
