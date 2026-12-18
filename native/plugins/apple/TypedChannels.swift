import Foundation

// Typed contract runtime (docs/plugin-channels.md).
// Generated `<Plugin>.Contracts.g.swift` files call exactly the members declared here.

@_silgen_name("dotnative_host_post")
private func hostPostNative(_ bytes: UnsafePointer<UInt8>, _ count: Int) -> Int32
@_silgen_name("dotnative_host_invoke")
private func hostInvokeNative(
  _ bytes: UnsafePointer<UInt8>, _ count: Int,
  _ reply: @convention(c) (UnsafeMutableRawPointer?, UnsafePointer<UInt8>?, Int) -> Void,
  _ context: UnsafeMutableRawPointer?
) -> Int32

// MARK: - Errors

/// Throw a conforming type from an implementation to reply with a declared error code.
protocol NativeChannelError: Error {
  var code: String { get }
  var message: String { get }
  var details: PluginValue { get }
}
extension NativeChannelError {
  var details: PluginValue { .null }
}

/// A channel error with an arbitrary code (host call failures, `wrong_thread`, ...).
struct ChannelFailure: NativeChannelError {
  let code: String
  let message: String
  var details: PluginValue
  init(_ code: String, _ message: String, details: PluginValue = .null) {
    self.code = code
    self.message = message
    self.details = details
  }
}

/// A request value that does not match its declared type. Becomes `invalid_argument`.
struct ChannelDecodeError: Error {
  let path: String
  let reason: String
  var message: String { path.isEmpty ? reason : "\(path): \(reason)" }
}

enum ChannelErrors {
  /// code, message and details of the reply for any thrown error.
  static func describe(_ error: Error) -> (code: String, message: String, details: PluginValue) {
    if let decode = error as? ChannelDecodeError {
      return ("invalid_argument", decode.message, .null)
    }
    if let channel = error as? NativeChannelError {
      return (channel.code, channel.message, channel.details)
    }
    return ("native_error", String(describing: error), .null)
  }
}

// MARK: - Contract identity

struct ChannelContract {
  let name: String
  let version: UInt32
  let hash: String
  let generator: Int64 = 1
  init(name: String, version: UInt32, hash: String) {
    self.name = name
    self.version = version
    self.hash = hash
  }
  var descriptor: ChannelDescriptor { ChannelDescriptor(name: name, version: version) }
  /// Event channel of a stream method: `name#method` at the contract version.
  func stream(_ method: String) -> ChannelDescriptor {
    ChannelDescriptor(name: name + "#" + method, version: version)
  }
}

// MARK: - Value types

/// `DateTimeOffset`: 100 ns ticks since the Unix epoch (UTC) and the offset in minutes.
struct ChannelDateTime: Equatable {
  var ticks: Int64
  var offsetMinutes: Int32
  static let ticksPerSecond: Double = 10_000_000
  init(ticks: Int64, offsetMinutes: Int32 = 0) {
    self.ticks = ticks
    self.offsetMinutes = offsetMinutes
  }
  init(_ date: Date, offsetMinutes: Int32 = 0) {
    self.init(
      ticks: Int64((date.timeIntervalSince1970 * Self.ticksPerSecond).rounded()),
      offsetMinutes: offsetMinutes)
  }
  var date: Date { Date(timeIntervalSince1970: Double(ticks) / Self.ticksPerSecond) }
}

/// `TimeSpan`: 100 ns ticks.
struct ChannelDuration: Equatable {
  var ticks: Int64
  init(ticks: Int64) { self.ticks = ticks }
  init(_ interval: TimeInterval) {
    self.init(ticks: Int64((interval * ChannelDateTime.ticksPerSecond).rounded()))
  }
  var timeInterval: TimeInterval { Double(ticks) / ChannelDateTime.ticksPerSecond }
}

// MARK: - Reader and codec protocol

protocol ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> Self
  var channelValue: PluginValue { get }
}
protocol ChannelNullable {}
extension Optional: ChannelNullable {}

/// Integer map keys travel as invariant decimal strings.
protocol ChannelMapKey: Hashable {
  init?(channelKey: String)
  var channelKey: String { get }
}

struct ChannelReader {
  let value: PluginValue
  let path: String

  init(_ value: PluginValue, path: String = "") {
    self.value = value
    self.path = path
  }

  /// Root reader of a call's argument map (`null` means no arguments).
  static func arguments(_ value: PluginValue, method: String) -> ChannelReader {
    if case .null = value { return ChannelReader(.map([:]), path: method) }
    return ChannelReader(value, path: method)
  }

  var kind: String {
    switch value {
    case .null: return "null"
    case .bool: return "bool"
    case .integer: return "integer"
    case .double: return "double"
    case .string: return "string"
    case .bytes: return "bytes"
    case .map: return "map"
    case .list: return "list"
    }
  }

  func fail(_ reason: String) -> ChannelDecodeError { ChannelDecodeError(path: path, reason: reason) }
  func mismatch(_ expected: String) -> ChannelDecodeError {
    fail("expected \(expected), got \(kind)")
  }
  func child(_ name: String) -> String { path.isEmpty ? name : path + "." + name }

  /// Decodes member `name` of the map at this reader. A missing member is `null`
  /// for nullable types and an error otherwise.
  func read<T: ChannelValue>(_ type: T.Type, _ name: String) throws -> T {
    guard case .map(let members) = value else { throw mismatch("map") }
    guard let raw = members[name] else {
      if T.self is ChannelNullable.Type { return try T.decode(ChannelReader(.null, path: child(name))) }
      throw ChannelDecodeError(path: child(name), reason: "is required")
    }
    return try T.decode(ChannelReader(raw, path: child(name)))
  }

  /// Like `read`, but a missing member yields `fallback`.
  func read<T: ChannelValue>(_ type: T.Type, _ name: String, default fallback: @autoclosure () -> T)
    throws -> T
  {
    guard case .map(let members) = value else { throw mismatch("map") }
    guard let raw = members[name] else { return fallback() }
    return try T.decode(ChannelReader(raw, path: child(name)))
  }

  func integer<T: FixedWidthInteger>(_ type: T.Type) throws -> T {
    guard case .integer(let n) = value else { throw mismatch("integer") }
    guard let narrowed = T(exactly: n) else {
      throw fail("\(n) is out of range for \(String(describing: T.self))")
    }
    return narrowed
  }
  func int64() throws -> Int64 {
    guard case .integer(let n) = value else { throw mismatch("integer") }
    return n
  }
  func double() throws -> Double {
    switch value {
    case .double(let d): return d
    case .integer(let n): return Double(n)
    default: throw mismatch("number")
    }
  }
  func string() throws -> String {
    guard case .string(let s) = value else { throw mismatch("string") }
    return s
  }
  func list() throws -> [ChannelReader] {
    guard case .list(let items) = value else { throw mismatch("list") }
    return items.enumerated().map { ChannelReader($0.element, path: path + "[\($0.offset)]") }
  }
  func entries() throws -> [(key: String, reader: ChannelReader)] {
    guard case .map(let members) = value else { throw mismatch("map") }
    return members.map { ($0.key, ChannelReader($0.value, path: path + "[\($0.key)]")) }
  }
}

// MARK: - Conformances

extension Bool: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> Bool {
    guard case .bool(let b) = reader.value else { throw reader.mismatch("bool") }
    return b
  }
  var channelValue: PluginValue { .bool(self) }
}
extension Int8: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> Int8 { try reader.integer(Int8.self) }
  var channelValue: PluginValue { .integer(Int64(self)) }
}
extension Int16: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> Int16 { try reader.integer(Int16.self) }
  var channelValue: PluginValue { .integer(Int64(self)) }
}
extension Int32: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> Int32 { try reader.integer(Int32.self) }
  var channelValue: PluginValue { .integer(Int64(self)) }
}
extension Int64: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> Int64 { try reader.int64() }
  var channelValue: PluginValue { .integer(self) }
}
extension UInt8: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> UInt8 { try reader.integer(UInt8.self) }
  var channelValue: PluginValue { .integer(Int64(self)) }
}
extension UInt16: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> UInt16 { try reader.integer(UInt16.self) }
  var channelValue: PluginValue { .integer(Int64(self)) }
}
extension UInt32: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> UInt32 { try reader.integer(UInt32.self) }
  var channelValue: PluginValue { .integer(Int64(self)) }
}
extension UInt64: ChannelValue {
  /// `ulong` travels as the two's-complement bit pattern of an Int64.
  static func decode(_ reader: ChannelReader) throws -> UInt64 {
    UInt64(bitPattern: try reader.int64())
  }
  var channelValue: PluginValue { .integer(Int64(bitPattern: self)) }
}
extension Float: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> Float { Float(try reader.double()) }
  var channelValue: PluginValue { .double(Double(self)) }
}
extension Double: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> Double { try reader.double() }
  var channelValue: PluginValue { .double(self) }
}
extension String: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> String { try reader.string() }
  var channelValue: PluginValue { .string(self) }
}
extension Data: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> Data {
    guard case .bytes(let bytes) = reader.value else { throw reader.mismatch("bytes") }
    return bytes
  }
  var channelValue: PluginValue { .bytes(self) }
}
extension Decimal: ChannelValue {
  /// Invariant `decimal.ToString()` text. Trailing zeros of the scale are not preserved.
  static func decode(_ reader: ChannelReader) throws -> Decimal {
    let text = try reader.string()
    let digits = text.hasPrefix("-") ? text.dropFirst() : Substring(text)
    let parts = digits.split(separator: ".", omittingEmptySubsequences: false)
    guard (1...2).contains(parts.count),
      parts.allSatisfy({ !$0.isEmpty && $0.allSatisfy { $0 >= "0" && $0 <= "9" } }),
      let decimal = Decimal(string: text, locale: nil)
    else { throw reader.fail("'\(text)' is not a valid decimal") }
    return decimal
  }
  var channelValue: PluginValue { .string(NSDecimalNumber(decimal: self).description(withLocale: nil)) }
}
extension UUID: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> UUID {
    let text = try reader.string()
    guard let id = UUID(uuidString: text) else { throw reader.fail("'\(text)' is not a valid UUID") }
    return id
  }
  var channelValue: PluginValue { .string(uuidString.lowercased()) }
}
extension URL: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> URL {
    let text = try reader.string()
    guard let url = URL(string: text) else { throw reader.fail("'\(text)' is not a valid URI") }
    return url
  }
  var channelValue: PluginValue { .string(absoluteString) }
}
extension ChannelDateTime: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> ChannelDateTime {
    let items = try reader.list()
    guard items.count == 2 else { throw reader.fail("expected [ticks, offsetMinutes]") }
    let offset = try Int32.decode(items[1])
    guard (-840...840).contains(offset) else {
      throw items[1].fail("\(offset) is out of range for an offset in minutes")
    }
    return ChannelDateTime(ticks: try Int64.decode(items[0]), offsetMinutes: offset)
  }
  var channelValue: PluginValue { .list([.integer(ticks), .integer(Int64(offsetMinutes))]) }
}
extension ChannelDuration: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> ChannelDuration {
    ChannelDuration(ticks: try reader.int64())
  }
  var channelValue: PluginValue { .integer(ticks) }
}
extension Optional: ChannelValue where Wrapped: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> Wrapped? {
    if case .null = reader.value { return nil }
    return try Wrapped.decode(reader)
  }
  var channelValue: PluginValue {
    switch self {
    case .none: return .null
    case .some(let wrapped): return wrapped.channelValue
    }
  }
}
extension Array: ChannelValue where Element: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> [Element] {
    try reader.list().map { try Element.decode($0) }
  }
  var channelValue: PluginValue { .list(map { $0.channelValue }) }
}

extension String: ChannelMapKey {
  init?(channelKey: String) { self = channelKey }
  var channelKey: String { self }
}
extension ChannelMapKey where Self: FixedWidthInteger {
  init?(channelKey: String) { self.init(channelKey, radix: 10) }
  var channelKey: String { String(self) }
}
extension Int8: ChannelMapKey {}
extension Int16: ChannelMapKey {}
extension Int32: ChannelMapKey {}
extension Int64: ChannelMapKey {}
extension UInt8: ChannelMapKey {}
extension UInt16: ChannelMapKey {}
extension UInt32: ChannelMapKey {}
extension UInt64: ChannelMapKey {}

extension Dictionary: ChannelValue where Key: ChannelMapKey, Value: ChannelValue {
  static func decode(_ reader: ChannelReader) throws -> [Key: Value] {
    var result: [Key: Value] = [:]
    for (text, entry) in try reader.entries() {
      guard let key = Key(channelKey: text) else {
        throw entry.fail("'\(text)' is not a valid \(String(describing: Key.self)) key")
      }
      result[key] = try Value.decode(entry)
    }
    return result
  }
  var channelValue: PluginValue {
    var members: [String: PluginValue] = [:]
    for (key, value) in self { members[key.channelKey] = value.channelValue }
    return .map(members)
  }
}

// MARK: - Calls

@MainActor enum ChannelCall {
  /// Runs `body` inline and replies with its value or the mapped error.
  static func sync(_ reply: PluginReply, _ body: () throws -> PluginValue) {
    do { reply.success(try body()) } catch { fail(reply, error) }
  }

  /// Decodes on the UI thread, then runs the returned closure in a `Task` on the main
  /// actor. Cancellation (kind 2, session reset) cancels that `Task`.
  static func async(
    _ reply: PluginReply, _ prepare: () throws -> @MainActor () async throws -> PluginValue
  ) {
    let run: @MainActor () async throws -> PluginValue
    do { run = try prepare() } catch {
      fail(reply, error)
      return
    }
    let task = Task { @MainActor in
      do { reply.success(try await run()) } catch { fail(reply, error) }
    }
    reply.onCancel = { task.cancel() }
  }

  /// `[Background]`: decodes on the UI thread, runs the returned closure on a detached
  /// task and marshals the reply back to the main actor.
  static func background(
    _ reply: PluginReply, _ prepare: () throws -> @Sendable () async throws -> PluginValue
  ) {
    let run: @Sendable () async throws -> PluginValue
    do { run = try prepare() } catch {
      fail(reply, error)
      return
    }
    let task = Task.detached {
      let outcome: Result<PluginValue, Error>
      do { outcome = .success(try await run()) } catch { outcome = .failure(error) }
      await MainActor.run {
        switch outcome {
        case .success(let value): reply.success(value)
        case .failure(let error): fail(reply, error)
        }
      }
    }
    reply.onCancel = { task.cancel() }
  }

  static func fail(_ reply: PluginReply, _ error: Error) {
    let described = ChannelErrors.describe(error)
    reply.failure(described.code, described.message, described.details)
  }
}

// MARK: - Meta channel

@MainActor enum ChannelMeta {
  /// Registers `name#contract` v1 with `describe` -> `{version, hash, generator}`.
  static func register(_ contract: ChannelContract) {
    let channel = NativeChannels.channel(contract.name + "#contract", version: 1)
    channel.handle("describe") { _, reply in
      reply.success(
        .map([
          "version": .integer(Int64(contract.version)),
          "hash": .string(contract.hash),
          "generator": .integer(contract.generator),
        ]))
    }
  }
}

// MARK: - Streams

/// Stops a stream producer. Invoked at most once per subscription, on the main actor,
/// when the consumer unsubscribes, the session resets or the producer terminates.
struct NativeStreamCancellation {
  let cancel: () -> Void
  init(_ cancel: @escaping () -> Void) { self.cancel = cancel }
  static let none = NativeStreamCancellation {}
}

/// Typed event sink. Usable from any thread; events are marshalled to the main actor.
final class NativeStreamSink<Value: ChannelValue>: @unchecked Sendable {
  private let sink: NativeEventSink
  fileprivate init(_ sink: NativeEventSink) { self.sink = sink }

  func success(_ value: Value) {
    let encoded = value.channelValue
    onMain { [sink] in sink.success(encoded) }
  }
  /// Terminates the stream with an error (typed errors keep their code).
  func failure(_ error: Error) {
    let described = ChannelErrors.describe(error)
    onMain { [sink] in sink.failure(described.code, described.message, described.details) }
  }
  func endOfStream() { onMain { [sink] in sink.endOfStream() } }

  private func onMain(_ work: @escaping @MainActor () -> Void) {
    if Thread.isMainThread {
      MainActor.assumeIsolated(work)
    } else {
      DispatchQueue.main.async { MainActor.assumeIsolated(work) }
    }
  }
}

@MainActor enum ChannelStream {
  private final class Subscription {
    var cancellation: NativeStreamCancellation?
    var finished = false
    func reset() {
      cancellation = nil
      finished = false
    }
    func attach(_ value: NativeStreamCancellation) {
      if finished { value.cancel() } else { cancellation = value }
    }
    func finish() {
      finished = true
      let value = cancellation
      cancellation = nil
      value?.cancel()
    }
  }
  private static var retained: [NativeEventChannel] = []

  /// Registers the event channel `name#method` of a stream method. `listen` receives the
  /// raw `listen` argument map; throwing terminates the stream with the mapped error.
  static func register<Value: ChannelValue>(
    _ contract: ChannelContract, method: String, of type: Value.Type,
    listen: @escaping (PluginValue, NativeStreamSink<Value>) throws -> NativeStreamCancellation
  ) {
    let subscription = Subscription()
    let channel = NativeEventChannel(
      contract.stream(method),
      onListen: { arguments, sink in
        subscription.reset()
        let typed = NativeStreamSink<Value>(sink)
        do { subscription.attach(try listen(arguments, typed)) } catch { typed.failure(error) }
      },
      onCancel: { _ in subscription.finish() })
    retained.append(channel)
  }
}

// MARK: - Host calls (native to C#)

enum HostThread {
  /// The platform UI thread only (`wrong_thread` otherwise).
  case main
  /// Any thread.
  case any
}

private final class HostSlot {
  let lock = NSLock()
  let id: UInt64
  let channel: UInt32
  var continuation: CheckedContinuation<PluginValue, Error>?
  var finished = false
  var posted = false
  init(id: UInt64, channel: UInt32) {
    self.id = id
    self.channel = channel
  }

  /// Stores the continuation and posts the request atomically with respect to `cancel`.
  func start(_ continuation: CheckedContinuation<PluginValue, Error>, request: Data) {
    lock.lock()
    if finished {
      lock.unlock()
      continuation.resume(throwing: CancellationError())
      return
    }
    self.continuation = continuation
    HostCalls.add(self)
    posted = true
    let status = request.withUnsafeBytes {
      hostPostNative($0.bindMemory(to: UInt8.self).baseAddress!, request.count)
    }
    lock.unlock()
    if status != 0 {
      finish(
        .failure(
          ChannelFailure(
            status == 2 ? "host_queue_full" : "host_post_failed",
            "The C# host rejected the call (status \(status))")))
    }
  }

  func finish(_ result: Result<PluginValue, Error>) {
    lock.lock()
    guard !finished else {
      lock.unlock()
      return
    }
    finished = true
    let continuation = continuation
    self.continuation = nil
    lock.unlock()
    HostCalls.remove(id)
    continuation?.resume(with: result)
  }

  func cancel() {
    lock.lock()
    guard !finished else {
      lock.unlock()
      return
    }
    finished = true
    let continuation = continuation
    self.continuation = nil
    let wasPosted = posted
    lock.unlock()
    HostCalls.remove(id)
    if wasPosted { HostCalls.postCancel(id: id, channel: channel) }
    continuation?.resume(throwing: CancellationError())
  }
}

private enum HostCalls {
  static let lock = NSLock()
  static var pending: [UInt64: HostSlot] = [:]
  static var counter: UInt64 = 0

  static func nextId() -> UInt64 {
    lock.lock()
    defer { lock.unlock() }
    counter += 1
    return counter
  }
  static func add(_ slot: HostSlot) {
    lock.lock()
    pending[slot.id] = slot
    lock.unlock()
  }
  static func remove(_ id: UInt64) {
    lock.lock()
    pending.removeValue(forKey: id)
    lock.unlock()
  }
  static func take(_ id: UInt64) -> HostSlot? {
    lock.lock()
    defer { lock.unlock() }
    return pending.removeValue(forKey: id)
  }
  static func takeAll(channel: UInt32) -> [HostSlot] {
    lock.lock()
    defer { lock.unlock() }
    let slots = pending.values.filter { $0.channel == channel }
    for slot in slots { pending.removeValue(forKey: slot.id) }
    return slots
  }

  static func packet(id: UInt64, channel: UInt32, kind: UInt32, payload: Data = Data()) -> Data {
    var data = Data()
    PluginCodec.append(id, count: 8, to: &data)
    PluginCodec.append(UInt64(channel), count: 4, to: &data)
    PluginCodec.append(UInt64(kind), count: 4, to: &data)
    data.append(payload)
    return data
  }
  static func request(
    id: UInt64, contract: ChannelContract, method: String, arguments: [String: PluginValue]
  ) throws -> Data {
    var payload = Data()
    do {
      try PluginCodec.encode(
        .map([
          "method": .string(method), "arguments": .map(arguments),
          "hash": .string(contract.hash),
        ]), into: &payload)
    } catch {
      throw ChannelFailure("invalid_request", "Host call arguments exceed codec limits")
    }
    return packet(id: id, channel: contract.descriptor.id, kind: 1, payload: payload)
  }
  static func postCancel(id: UInt64, channel: UInt32) {
    let data = packet(id: id, channel: channel, kind: 2)
    _ = data.withUnsafeBytes {
      hostPostNative($0.bindMemory(to: UInt8.self).baseAddress!, data.count)
    }
  }

  /// `status` and `value` of a C# reply to an error map, a cancellation or a value.
  static func result(status: UInt32, value: PluginValue) -> Result<PluginValue, Error> {
    switch status {
    case 0: return .success(value)
    case 2: return .failure(CancellationError())
    default:
      let fields = value.fields
      return .failure(
        ChannelFailure(
          fields["code"]?.string ?? "host_error", fields["message"]?.string ?? "Host call failed",
          details: fields["details"] ?? .null))
    }
  }
}

@MainActor private enum HostChannels {
  static var registered: Set<UInt32> = []
  static func ensure(_ contract: ChannelContract) {
    let descriptor = contract.descriptor
    guard registered.insert(descriptor.id).inserted else { return }
    let channel = NativeChannels.channel(descriptor)
    let id = descriptor.id
    channel.hostReplyHandler = { callId, status, value in
      HostCalls.take(callId)?.finish(HostCalls.result(status: status, value: value))
    }
    channel.onReset = {
      for slot in HostCalls.takeAll(channel: id) {
        slot.finish(
          .failure(ChannelFailure("session_reset", "The native session was reset during a host call")))
      }
    }
  }
}

enum HostCall {
  /// Synchronous host call (`dotnative_host_invoke`). `.main` requires the UI thread.
  static func invoke(
    _ contract: ChannelContract, _ method: String, _ arguments: [String: PluginValue],
    thread: HostThread
  ) throws -> PluginValue {
    if thread == .main && !Thread.isMainThread {
      throw ChannelFailure(
        "wrong_thread", "\(contract.name).\(method) must be called on the platform UI thread")
    }
    final class Box { var reply: Data? }
    let box = Box()
    let request = try HostCalls.request(
      id: HostCalls.nextId(), contract: contract, method: method, arguments: arguments)
    let status: Int32 = request.withUnsafeBytes { raw in
      hostInvokeNative(
        raw.bindMemory(to: UInt8.self).baseAddress!, request.count,
        { context, bytes, count in
          guard let context = context, let bytes = bytes else { return }
          Unmanaged<Box>.fromOpaque(context).takeUnretainedValue().reply = Data(
            bytes: bytes, count: count)
        }, Unmanaged.passUnretained(box).toOpaque())
    }
    switch status {
    case 0: break
    case 1:
      throw ChannelFailure("missing_host", "No C# host is registered for \(contract.name)")
    case 3:
      throw ChannelFailure(
        "sync_timeout", "The sync host call \(contract.name).\(method) timed out")
    default:
      throw ChannelFailure("host_post_failed", "The C# host rejected the call (status \(status))")
    }
    guard let reply = box.reply else {
      throw ChannelFailure("host_post_failed", "The C# host did not reply")
    }
    var reader = PluginCodec(reply)
    guard let _ = try? reader.number(8), let code = try? reader.number(4),
      let value = try? reader.value(), reader.exhausted
    else { throw ChannelFailure("invalid_reply", "Malformed host reply") }
    return try HostCalls.result(status: UInt32(code), value: value).get()
  }

  /// Asynchronous host call (`dotnative_host_post`, resolved by a kind 4 packet).
  /// Cancelling the calling task posts kind 2 and throws `CancellationError`.
  static func invokeAsync(
    _ contract: ChannelContract, _ method: String, _ arguments: [String: PluginValue]
  ) async throws -> PluginValue {
    await HostChannels.ensure(contract)
    let id = HostCalls.nextId()
    let request = try HostCalls.request(
      id: id, contract: contract, method: method, arguments: arguments)
    let slot = HostSlot(id: id, channel: contract.descriptor.id)
    return try await withTaskCancellationHandler {
      try await withCheckedThrowingContinuation { continuation in
        slot.start(continuation, request: request)
      }
    } onCancel: {
      slot.cancel()
    }
  }
}
