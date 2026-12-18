import Foundation

// Host test for the typed contract runtime (TypedChannels.swift) and the golden
// Contracts.g.swift. Requests are encoded by hand and pushed through
// NativeChannels.dispatch; replies and host calls are captured by the C stubs in
// tests/native/plugins/swift-sdk-stubs.c.

@_silgen_name("stub_take_reply") func stubTakeReply(_ buffer: UnsafeMutablePointer<UInt8>, _ capacity: Int) -> Int
@_silgen_name("stub_take_host_post") func stubTakeHostPost(_ buffer: UnsafeMutablePointer<UInt8>, _ capacity: Int) -> Int
@_silgen_name("stub_take_invoke_request") func stubTakeInvokeRequest(_ buffer: UnsafeMutablePointer<UInt8>, _ capacity: Int) -> Int
@_silgen_name("stub_set_post_status") func stubSetPostStatus(_ status: Int32)
@_silgen_name("stub_set_invoke") func stubSetInvoke(_ status: Int32, _ bytes: UnsafePointer<UInt8>, _ count: Int)
@_silgen_name("stub_invoke_calls") func stubInvokeCalls() -> Int32

final class Flag: @unchecked Sendable {
  private let lock = NSLock()
  private var value = false
  var isSet: Bool { lock.lock(); defer { lock.unlock() }; return value }
  func set() { lock.lock(); value = true; lock.unlock() }
}
struct Boom: Error {}

func shadeName(_ shade: Shade) -> String {
  switch shade {
  case .light: return "light"
  case .dark: return "dark"
  case .unknown(let raw): return "unknown(\(raw))"
  }
}

@MainActor final class SampleImpl: SampleApi {
  var pings = 0
  var delayCancelled = false
  var countCancellations = 0
  var failingCancellations = 0

  func add(a: Int32, b: Int32) throws -> Int32 { a &+ b }
  func reset() throws { pings = 0 }
  func describe(point: Point, shade: Shade, precision: Int32?, prefix: String) throws -> String {
    "\(prefix):\(point.x),\(point.y):\(shadeName(shade)):\(precision.map { String($0) } ?? "-")"
  }
  func echoScalars(value: Scalars) throws -> Scalars { value }
  func echoNullables(value: Nullables) throws -> Nullables { value }
  func echoCollections(value: Collections) throws -> Collections { value }
  func threadName() throws -> String { pthread_main_np() != 0 ? "main" : "background" }
  func failSync(code: String) throws -> Int32 {
    switch code {
    case "not_found": throw SampleNotFoundError("no such thing", details: .map(["id": .integer(7)]))
    case "rejected": throw SampleRejectedError("rejected")
    default: throw Boom()
    }
  }
  func callbackSum(a: Int32, b: Int32) throws -> Int32 { try SampleHost.add(a: a, b: b) }
  func ping() async throws { pings += 1 }
  func roundTripScalars(value: Scalars) async throws -> Scalars { value }
  func roundTripCollections(value: Collections?) async throws -> Collections? { value }
  func delay(milliseconds: Int32) async throws -> Int32 {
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
    if code == "sample.not_found" { throw SampleNotFoundError(message) }
    throw ChannelFailure(code, message)
  }
  func callbackRoundTrip(text: String) async throws -> String {
    try await SampleHost.decorate(text: text)
  }
  func callbackError(code: String) async throws -> String {
    do {
      try await SampleHost.fail(code: code)
      return "none"
    } catch let error as NativeChannelError { return error.code }
  }
  func callbackThreadKind() async throws -> String {
    try await Task.detached { try SampleHost.threadKind() }.value
  }
  func count(total: Int32, intervalMilliseconds: Int32, sink: NativeStreamSink<Progress>) throws
    -> NativeStreamCancellation
  {
    let stop = Flag()
    DispatchQueue.global().async {
      var step: Int32 = 1
      while step <= total {
        if stop.isSet { return }
        sink.success(Progress(step: step, total: total, msg: "step \(step)"))
        step += 1
        Thread.sleep(forTimeInterval: Double(intervalMilliseconds) / 1000)
      }
      if !stop.isSet { sink.endOfStream() }
    }
    return NativeStreamCancellation { [self] in
      countCancellations += 1
      stop.set()
    }
  }
  func failingStream(failAfter: Int32, sink: NativeStreamSink<Int32>) throws
    -> NativeStreamCancellation
  {
    for i in 0..<failAfter { sink.success(i) }
    sink.failure(SampleRejectedError("boom"))
    return NativeStreamCancellation { [self] in failingCancellations += 1 }
  }
}

// MARK: Harness

var failures: [String] = []
var checks = 0
func check(_ condition: Bool, _ name: String, file: StaticString = #file, line: UInt = #line) {
  checks += 1
  if !condition {
    failures.append("\(name) (\(file):\(line))")
    print("FAIL \(name) line \(line)")
  }
}

func same(_ a: PluginValue, _ b: PluginValue) -> Bool {
  switch (a, b) {
  case (.null, .null): return true
  case (.bool(let x), .bool(let y)): return x == y
  case (.integer(let x), .integer(let y)): return x == y
  case (.double(let x), .double(let y)): return x.isNaN && y.isNaN || x.bitPattern == y.bitPattern
  case (.string(let x), .string(let y)): return x == y
  case (.bytes(let x), .bytes(let y)): return x == y
  case (.list(let x), .list(let y)): return x.count == y.count && zip(x, y).allSatisfy { same($0, $1) }
  case (.map(let x), .map(let y)):
    return x.count == y.count && x.allSatisfy { key, value in y[key].map { same(value, $0) } ?? false }
  default: return false
  }
}

struct Reply {
  let id: UInt64
  let status: UInt32
  let value: PluginValue
  var code: String? { value.fields["code"]?.string }
  var message: String { value.fields["message"]?.string ?? "" }
}

var nextId: UInt64 = 1000
var inbox: [Reply] = []

func packet(_ id: UInt64, _ channel: UInt32, _ kind: UInt32, _ payload: PluginValue? = nil, status: UInt32? = nil) -> Data {
  var data = Data()
  PluginCodec.append(id, count: 8, to: &data)
  PluginCodec.append(UInt64(channel), count: 4, to: &data)
  PluginCodec.append(UInt64(kind), count: 4, to: &data)
  if let status = status { PluginCodec.append(UInt64(status), count: 4, to: &data) }
  if let payload = payload { try! PluginCodec.encode(payload, into: &data) }
  return data
}

func drain() {
  var buffer = [UInt8](repeating: 0, count: 2_000_000)
  while true {
    let count = stubTakeReply(&buffer, buffer.count)
    if count < 0 { return }
    var reader = PluginCodec(Data(buffer[0..<count]))
    let id = try! reader.number(8)
    let status = UInt32(try! reader.number(4))
    inbox.append(Reply(id: id, status: status, value: try! reader.value()))
  }
}

func takeBytes(_ source: (UnsafeMutablePointer<UInt8>, Int) -> Int) -> Data? {
  var buffer = [UInt8](repeating: 0, count: 1_000_000)
  let count = source(&buffer, buffer.count)
  return count < 0 ? nil : Data(buffer[0..<count])
}

struct HostRequest {
  let id: UInt64
  let channel: UInt32
  let kind: UInt64
  let call: [String: PluginValue]
}
func parseHost(_ data: Data?) -> HostRequest? {
  guard let data = data else { return nil }
  var reader = PluginCodec(data)
  let id = try! reader.number(8)
  let channel = UInt32(try! reader.number(4))
  let kind = try! reader.number(4)
  let call = (try? reader.value())?.fields ?? [:]
  return HostRequest(id: id, channel: channel, kind: kind, call: call)
}

@MainActor func send(_ contract: ChannelContract, _ method: String, _ args: [String: PluginValue] = [:])
  -> UInt64
{
  nextId += 1
  sendRaw(contract.descriptor.id, nextId, method, args)
  return nextId
}
@MainActor func sendRaw(_ channel: UInt32, _ id: UInt64, _ method: String, _ args: [String: PluginValue]) {
  NativeChannels.dispatch(
    packet(id, channel, 1, .map(["method": .string(method), "arguments": .map(args)])))
}
@MainActor func waitReply(_ id: UInt64, timeout: Double = 5) async -> Reply? {
  let deadline = Date().addingTimeInterval(timeout)
  while Date() < deadline {
    drain()
    if let index = inbox.firstIndex(where: { $0.id == id }) { return inbox.remove(at: index) }
    try? await Task.sleep(nanoseconds: 2_000_000)
  }
  return nil
}
@MainActor func call(_ contract: ChannelContract, _ method: String, _ args: [String: PluginValue] = [:])
  async -> Reply
{
  let id = send(contract, method, args)
  return await waitReply(id) ?? Reply(id: id, status: 99, value: .null)
}
@MainActor func noReply(_ id: UInt64, for seconds: Double = 0.15) async -> Bool {
  try? await Task.sleep(nanoseconds: UInt64(seconds * 1e9))
  drain()
  return !inbox.contains { $0.id == id }
}
@MainActor func until(_ timeout: Double = 5, _ condition: () -> Bool) async -> Bool {
  let deadline = Date().addingTimeInterval(timeout)
  while Date() < deadline {
    if condition() { return true }
    try? await Task.sleep(nanoseconds: 2_000_000)
  }
  return condition()
}

let api = SampleApiChannel.contract
let host = SampleHost.contract
let metaContract = ChannelContract(name: api.name + "#contract", version: 1, hash: "")

func streamContract(_ method: String) -> ChannelContract {
  ChannelContract(name: api.name + "#" + method, version: 1, hash: "")
}

// MARK: Fixtures

func scalars(low: Bool) -> Scalars {
  let when = ChannelDateTime(ticks: low ? Int64.min : Int64.max, offsetMinutes: low ? -840 : 840)
  return Scalars(
    flag: !low,
    i8: low ? Int8.min : Int8.max, i16: low ? Int16.min : Int16.max,
    i32: low ? Int32.min : Int32.max, i64: low ? Int64.min : Int64.max,
    u8: low ? 0 : UInt8.max, u16: low ? 0 : UInt16.max, u32: low ? 0 : UInt32.max,
    u64: low ? 0 : UInt64.max,
    f32: low ? -Float.infinity : Float.greatestFiniteMagnitude,
    f64: low ? Double.nan : Double.greatestFiniteMagnitude,
    money: Decimal(string: low ? "-79228162514264337593543950335" : "0.45efeb0992b0c1a3000000000001")!,
    text: low ? "" : "čćž 😄 \u{0}end",
    blob: low ? Data() : Data([0, 255, 1]), memory: low ? Data() : Data([9, 8, 7]),
    when: when, elapsed: ChannelDuration(ticks: low ? Int64.min : Int64.max),
    id: UUID(uuidString: low ? "00000000-0000-0000-0000-000000000000" : "123E4567-E89B-12D3-A456-426614174000")!,
    link: URL(string: low ? "relative/path?x=1" : "https://example.com/a?b=1#c")!,
    shade: low ? .light : .unknown(77), priority: low ? .low : .unknown(5))
}

func tree(_ depth: Int) -> Tree {
  Tree(name: "n\(depth)", children: depth == 0 ? [] : [tree(depth - 1), Tree(name: "leaf", children: [])])
}

// MARK: Tests

@MainActor func testSync(_ impl: SampleImpl) async {
  var reply = await call(api, "add", ["a": .integer(2), "b": .integer(3)])
  check(reply.status == 0 && same(reply.value, .integer(5)), "sync add")
  reply = await call(api, "add", ["a": .integer(2)])
  check(reply.status == 1 && reply.code == "invalid_argument" && reply.message == "add.b: is required", "missing arg: \(reply.message)")
  reply = await call(api, "add", ["a": .string("x"), "b": .integer(1)])
  check(reply.code == "invalid_argument" && reply.message == "add.a: expected integer, got string", "wrong type: \(reply.message)")
  reply = await call(api, "add", ["a": .integer(Int64(Int32.max) + 1), "b": .integer(1)])
  check(reply.code == "invalid_argument" && reply.message.contains("add.a: 2147483648 is out of range for Int32"), "int32 range: \(reply.message)")
  let id = send(api, "add", ["a": .integer(1), "b": .integer(1)])
  drain()
  check(inbox.contains { $0.id == id } , "sync reply is produced before dispatch returns")
  inbox.removeAll()

  // Defaults for omitted optional parameters.
  let point = Point(x: 1.5, y: 2.5).channelValue
  reply = await call(api, "describe", ["point": point])
  check(same(reply.value, .string("p:1.5,2.5:dark:-")), "defaults: \(reply.value)")
  reply = await call(api, "describe", ["point": point, "shade": .integer(99), "precision": .integer(3), "prefix": .string("q")])
  check(same(reply.value, .string("q:1.5,2.5:unknown(99):3")), "explicit args and unknown enum: \(reply.value)")
  reply = await call(api, "describe", ["point": point, "precision": .null])
  check(same(reply.value, .string("p:1.5,2.5:dark:-")), "explicit null optional")
  reply = await call(api, "describe", ["point": .map(["x": .integer(1), "y": .double(2)])])
  check(same(reply.value, .string("p:1.0,2.0:dark:-")), "double accepts integer: \(reply.value)")
  reply = await call(api, "reset")
  check(reply.status == 0 && same(reply.value, .null), "void sync returns null")
  reply = await call(api, "threadName")
  check(same(reply.value, .string("main")), "sync handler runs on the main thread")

  // Errors.
  reply = await call(api, "failSync", ["code": .string("not_found")])
  check(reply.status == 1 && reply.code == "sample.not_found" && reply.message == "no such thing" && same(reply.value.fields["details"] ?? .null, .map(["id": .integer(7)])), "declared error not_found")
  reply = await call(api, "failSync", ["code": .string("rejected")])
  check(reply.code == "sample.rejected", "declared error rejected")
  reply = await call(api, "failSync", ["code": .string("other")])
  check(reply.status == 1 && reply.code == "native_error", "other throw is native_error")
  reply = await call(api, "nope")
  check(reply.code == "not_implemented", "unknown method")
  reply = await call(api, "add", [:])
  check(reply.code == "invalid_argument", "empty arguments")
}

@MainActor func testValues() async {
  for low in [true, false] {
    let value = scalars(low: low)
    let reply = await call(api, "echoScalars", ["value": value.channelValue])
    check(reply.status == 0 && same(reply.value, value.channelValue), "scalars echo low=\(low)")
    if !low, let decoded = try? Scalars.decode(ChannelReader(reply.value)) { check(decoded == value, "scalars decode equal") }
    let async = await call(api, "roundTripScalars", ["value": value.channelValue])
    check(async.status == 0 && same(async.value, value.channelValue), "async scalars echo low=\(low)")
  }
  // u64 max travels as -1.
  let u64 = scalars(low: false).channelValue.fields["u64"]
  check(same(u64 ?? .null, .integer(-1)), "u64 max is the bit pattern -1")
  // f32 narrowing and double widening.
  var members = scalars(low: false).channelValue.fields
  members["f32"] = .double(0.1)
  var reply = await call(api, "echoScalars", ["value": .map(members)])
  check(same(reply.value.fields["f32"] ?? .null, .double(Double(Float(0.1)))), "f32 narrowed")
  members["f32"] = .integer(3)
  reply = await call(api, "echoScalars", ["value": .map(members)])
  check(same(reply.value.fields["f32"] ?? .null, .double(3)), "f32 accepts integer")
  members["extra"] = .string("ignored")
  reply = await call(api, "echoScalars", ["value": .map(members)])
  check(reply.status == 0 && reply.value.fields["extra"] == nil, "unknown record keys are ignored")

  // Range and type failures name the path.
  for (member, bad, expected) in [
    ("u8", PluginValue.integer(300), "echoScalars.value.u8: 300 is out of range for UInt8"),
    ("u8", .integer(-1), "echoScalars.value.u8: -1 is out of range for UInt8"),
    ("i8", .integer(128), "echoScalars.value.i8: 128 is out of range for Int8"),
    ("u16", .integer(65536), "echoScalars.value.u16: 65536 is out of range for UInt16"),
    ("u32", .integer(4_294_967_296), "echoScalars.value.u32: 4294967296 is out of range for UInt32"),
    ("text", .integer(1), "echoScalars.value.text: expected string, got integer"),
    ("flag", .null, "echoScalars.value.flag: expected bool, got null"),
    ("link", .string("http://exa mple"), "echoScalars.value.link: 'http://exa mple' is not a valid URI"),
    ("id", .string("nope"), "echoScalars.value.id: 'nope' is not a valid UUID"),
    ("money", .string("1e5"), "echoScalars.value.money: '1e5' is not a valid decimal"),
    ("when", .list([.integer(1)]), "echoScalars.value.when: expected [ticks, offsetMinutes]"),
    ("priority", .integer(256), "echoScalars.value.priority: 256 is out of range for UInt8"),
  ] {
    var broken = scalars(low: false).channelValue.fields
    broken[member] = bad
    reply = await call(api, "echoScalars", ["value": .map(broken)])
    check(reply.status == 1 && reply.code == "invalid_argument" && reply.message == expected, "range \(member): \(reply.message)")
  }
  var broken = scalars(low: false).channelValue.fields
  broken["text"] = nil
  reply = await call(api, "echoScalars", ["value": .map(broken)])
  check(reply.message == "echoScalars.value.text: is required", "missing member: \(reply.message)")

  // Nullables.
  let empty = Nullables(flag: nil, i32: nil, u64: nil, f64: nil, money: nil, text: nil, blob: nil, when: nil, elapsed: nil, id: nil, link: nil, shade: nil, point: nil, scalars: nil)
  reply = await call(api, "echoNullables", ["value": empty.channelValue])
  check(same(reply.value, empty.channelValue), "nullables all null")
  reply = await call(api, "echoNullables", ["value": .map([:])])
  check(reply.status == 0 && same(reply.value, empty.channelValue), "missing nullable members are null")
  let full = Nullables(flag: false, i32: Int32.min, u64: UInt64.max, f64: -Double.infinity, money: Decimal(string: "12.5"), text: "", blob: Data(), when: ChannelDateTime(ticks: 0, offsetMinutes: 0), elapsed: ChannelDuration(ticks: -1), id: UUID(), link: URL(string: "x:y"), shade: .dark, point: Point(x: -0.0, y: 1e300), scalars: scalars(low: false))
  reply = await call(api, "echoNullables", ["value": full.channelValue])
  check(same(reply.value, full.channelValue), "nullables all set")

  // Collections.
  let none = Collections(numbers: [], names: [], points: [], optional: [], counts: [:], labels: [:], nested: [:], tree: nil)
  reply = await call(api, "echoCollections", ["value": none.channelValue])
  check(same(reply.value, none.channelValue), "empty collections")
  let some = Collections(
    numbers: [Int32.min, 0, Int32.max], names: ["a", "", "čć"], points: [Point(x: 1, y: 2), Point(x: .infinity, y: -.infinity)],
    optional: ["x", nil, ""], counts: ["a": Int64.min, "b": Int64.max], labels: [Int32.min: "min", -1: "neg", Int32.max: "max"],
    nested: ["p": [Point(x: 0, y: 0)], "q": []], tree: tree(3))
  reply = await call(api, "echoCollections", ["value": some.channelValue])
  check(reply.status == 0 && same(reply.value, some.channelValue), "populated collections with nested tree")
  if let decoded = try? Collections.decode(ChannelReader(reply.value)) { check(decoded == some, "collections decode equal") } else { check(false, "collections decode") }
  check(some.channelValue.fields["labels"]?.fields["-1"] != nil, "integer map keys are decimal strings")
  reply = await call(api, "echoCollections", ["value": some.channelValue.withMember("labels", .map(["x": .string("v")]))])
  check(reply.code == "invalid_argument" && reply.message == "echoCollections.value.labels[x]: 'x' is not a valid Int32 key", "bad int key: \(reply.message)")
  reply = await call(api, "echoCollections", ["value": some.channelValue.withMember("numbers", .list([.integer(1), .integer(1 << 40)]))])
  check(reply.message == "echoCollections.value.numbers[1]: 1099511627776 is out of range for Int32", "list index path: \(reply.message)")
  reply = await call(api, "echoCollections", ["value": some.channelValue.withMember("tree", .map(["name": .string("r"), "children": .list([.map(["name": .integer(1), "children": .list([])])])]))])
  check(reply.message == "echoCollections.value.tree.children[0].name: expected string, got integer", "nested path: \(reply.message)")
  reply = await call(api, "roundTripCollections", ["value": .null])
  check(reply.status == 0 && same(reply.value, .null), "nullable async argument and result")
}

extension PluginValue {
  func withMember(_ name: String, _ value: PluginValue) -> PluginValue {
    var members = fields
    members[name] = value
    return .map(members)
  }
}

@MainActor func testAsync(_ impl: SampleImpl) async {
  var reply = await call(api, "ping")
  check(reply.status == 0 && same(reply.value, .null) && impl.pings == 1, "async void")
  reply = await call(api, "delay", ["milliseconds": .integer(10)])
  check(same(reply.value, .integer(10)), "async delay")
  var id = send(api, "delay", ["milliseconds": .integer(10_000)])
  check(NativeChannels.pending[id] != nil, "async call is pending")
  try? await Task.sleep(nanoseconds: 30_000_000)
  NativeChannels.dispatch(packet(id, api.descriptor.id, 2))
  _ = await until { impl.delayCancelled }
  reply = await call(api, "wasCancelled")
  check(same(reply.value, .bool(true)), "cancellation hook ran (kind 2 cancels the Task)")
  check(await noReply(id), "no reply for a cancelled call")
  check(NativeChannels.pending[id] == nil, "cancelled call is not pending")
  id = send(api, "delay", ["milliseconds": .integer(10_000)])
  try? await Task.sleep(nanoseconds: 30_000_000)
  NativeChannels.dispatch(packet(0, api.descriptor.id, 3))
  _ = await until { impl.delayCancelled }
  reply = await call(api, "wasCancelled")
  check(same(reply.value, .bool(true)) && NativeChannels.pending.isEmpty, "session reset cancels pending async calls")
  reply = await call(api, "fail", ["code": .string("sample.not_found"), "message": .string("m")])
  check(reply.code == "sample.not_found" && reply.message == "m", "async declared error")
  reply = await call(api, "fail", ["code": .string("custom.code"), "message": .string("m2")])
  check(reply.code == "custom.code" && reply.message == "m2", "async ChannelFailure")
  reply = await call(api, "fail", ["code": .integer(1), "message": .string("m2")])
  check(reply.code == "invalid_argument" && reply.message == "fail.code: expected string, got integer", "async invalid argument: \(reply.message)")
  // [Background]: runs off the main thread and still replies.
  reply = await call(api, "backgroundThreadName")
  check(reply.status == 0 && same(reply.value, .string("background")), "background method runs off the main thread: \(reply.value)")
  id = send(api, "backgroundThreadName")
  check(NativeChannels.pending[id] != nil, "background call is pending until marshalled back")
  _ = await waitReply(id)
}

@MainActor func testMeta() async {
  let reply = await call(metaContract, "describe")
  check(reply.status == 0 && same(reply.value, .map(["version": .integer(1), "hash": .string("45efeb0992b0c1a3"), "generator": .integer(1)])), "describe: \(reply.value)")
  // Unknown kinds and stray kind 4 packets are harmless.
  NativeChannels.dispatch(packet(5, api.descriptor.id, 9, .null))
  NativeChannels.dispatch(packet(424242, host.descriptor.id, 4, .string("late"), status: 0))
  NativeChannels.dispatch(packet(5, 999, 4, .null, status: 0))
  drain()
  check(inbox.isEmpty, "unknown kinds produce no replies")
}

@MainActor func testStreams(_ impl: SampleImpl) async {
  let count = streamContract("count")
  var reply = await call(count, "listen", ["total": .integer(3), "intervalMilliseconds": .integer(5)])
  check(reply.status == 0, "listen replies success")
  for step in 1...3 {
    reply = await call(count, "next")
    let event = reply.value.fields
    check(event["event"]?.string == "data" && same(event["value"]?.fields["step"] ?? .null, .integer(Int64(step))) && same(event["value"]?.fields["msg"] ?? .null, .string("step \(step)")), "stream data \(step): \(reply.value)")
  }
  reply = await call(count, "next")
  check(reply.value.fields["event"]?.string == "end", "stream end")
  check(await until { impl.countCancellations == 1 }, "cancellation closure runs when the producer ends the stream")
  reply = await call(count, "cancel")
  check(reply.status == 0 && impl.countCancellations == 1, "cancellation closure runs at most once")

  // Consumer cancels a running stream.
  impl.countCancellations = 0
  _ = await call(count, "listen", ["total": .integer(1000), "intervalMilliseconds": .integer(2)])
  reply = await call(count, "next")
  check(reply.value.fields["event"]?.string == "data", "running stream delivers")
  reply = await call(count, "cancel")
  check(reply.status == 0 && impl.countCancellations == 1, "unsubscribe invokes the cancellation closure")
  reply = await call(count, "next")
  check(reply.code == "not_listening", "no subscription after cancel")

  // Session reset.
  impl.countCancellations = 0
  _ = await call(count, "listen", ["total": .integer(1000), "intervalMilliseconds": .integer(2)])
  NativeChannels.dispatch(packet(0, count.descriptor.id, 3))
  check(impl.countCancellations == 1, "reset invokes the cancellation closure")

  // Producer error.
  let failing = streamContract("failingStream")
  _ = await call(failing, "listen", ["failAfter": .integer(2)])
  var values: [Int64] = []
  for _ in 0..<2 {
    reply = await call(failing, "next")
    values.append(reply.value.fields["value"]?.integer ?? -1)
  }
  check(values == [0, 1], "failing stream data before the error")
  reply = await call(failing, "next")
  let event = reply.value.fields
  check(event["event"]?.string == "error" && event["code"]?.string == "sample.rejected" && event["message"]?.string == "boom", "stream error carries the typed code: \(reply.value)")
  check(impl.failingCancellations == 1, "terminal error stops the producer")
  _ = await call(failing, "cancel")

  // Invalid listen arguments terminate the stream with invalid_argument.
  _ = await call(count, "listen", ["total": .string("x"), "intervalMilliseconds": .integer(1)])
  reply = await call(count, "next")
  check(reply.value.fields["event"]?.string == "error" && reply.value.fields["code"]?.string == "invalid_argument" && reply.value.fields["message"]?.string == "count.total: expected integer, got string", "stream invalid argument: \(reply.value)")
  _ = await call(count, "cancel")
  // Second consumer is rejected.
  _ = await call(count, "listen", ["total": .integer(1000), "intervalMilliseconds": .integer(50)])
  reply = await call(count, "listen", ["total": .integer(1), "intervalMilliseconds": .integer(1)])
  check(reply.code == "busy", "one consumer per stream")
  _ = await call(count, "cancel")
}

func hostReply(status: UInt32, _ value: PluginValue) -> [UInt8] {
  var data = Data()
  PluginCodec.append(1, count: 8, to: &data)
  PluginCodec.append(UInt64(status), count: 4, to: &data)
  try! PluginCodec.encode(value, into: &data)
  return Array(data)
}
func setInvoke(_ status: Int32, _ bytes: [UInt8] = []) { stubSetInvoke(status, bytes, bytes.count) }

@MainActor func testHost() async {
  // Sync host call from the main thread.
  setInvoke(0, hostReply(status: 0, .integer(5)))
  var reply = await call(api, "callbackSum", ["a": .integer(2), "b": .integer(3)])
  check(reply.status == 0 && same(reply.value, .integer(5)), "sync host call result: \(reply.value)")
  if let request = parseHost(takeBytes(stubTakeInvokeRequest)) {
    check(request.id > 0 && request.channel == host.descriptor.id && request.kind == 1, "sync host request header")
    check(request.call["method"]?.string == "add" && request.call["hash"]?.string == "6901a07a9c0951ac", "sync host request method and hash")
    check(same(request.call["arguments"] ?? .null, .map(["a": .integer(2), "b": .integer(3)])), "sync host request arguments")
  } else { check(false, "sync host request captured") }
  setInvoke(1)
  reply = await call(api, "callbackSum", ["a": .integer(2), "b": .integer(3)])
  check(reply.code == "missing_host", "status 1 is missing_host: \(reply.value)")
  setInvoke(3)
  reply = await call(api, "callbackSum", ["a": .integer(2), "b": .integer(3)])
  check(reply.code == "sync_timeout", "status 3 is sync_timeout")
  setInvoke(0, hostReply(status: 1, .map(["code": .string("exception"), "message": .string("host failed"), "details": .string("InvalidOperationException")])))
  reply = await call(api, "callbackSum", ["a": .integer(2), "b": .integer(3)])
  check(reply.code == "exception" && reply.message == "host failed" && same(reply.value.fields["details"] ?? .null, .string("InvalidOperationException")), "sync host error reply keeps code/message/details")
  setInvoke(0, hostReply(status: 0, .string("not a number")))
  reply = await call(api, "callbackSum", ["a": .integer(2), "b": .integer(3)])
  check(reply.code == "invalid_argument" && reply.message == "add: expected integer, got string", "sync host result decode failure: \(reply.message)")

  // [MainThread] default is enforced; [Background] works anywhere.
  let before = stubInvokeCalls()
  setInvoke(0, hostReply(status: 0, .integer(1)))
  let wrong = await Task.detached { () -> String in
    do { _ = try SampleHost.add(a: 1, b: 2); return "no error" } catch let error as NativeChannelError { return error.code } catch { return "other" }
  }.value
  check(wrong == "wrong_thread" && stubInvokeCalls() == before, "main-thread host call off the UI thread is wrong_thread")
  setInvoke(0, hostReply(status: 0, .string("background-ok")))
  let kind = await Task.detached { try? SampleHost.threadKind() }.value
  check(kind == "background-ok" && stubInvokeCalls() == before + 1, "background host call from any thread")
  reply = await call(api, "callbackThreadKind")
  check(same(reply.value, .string("background-ok")), "callbackThreadKind: \(reply.value)")

  // Async host calls resolved by kind 4.
  _ = takeBytes(stubTakeHostPost)
  var id = send(api, "callbackRoundTrip", ["text": .string("hi")])
  check(await until { stubPostPending() }, "async host request posted")
  guard let post = parseHost(takeBytes(stubTakeHostPost)) else { check(false, "host post"); return }
  check(post.kind == 1 && post.id > 0 && post.channel == host.descriptor.id, "async host request header")
  check(post.call["method"]?.string == "decorate" && post.call["hash"]?.string == "6901a07a9c0951ac" && same(post.call["arguments"] ?? .null, .map(["text": .string("hi")])), "async host request payload")
  drain()
  check(!inbox.contains { $0.id == id }, "caller waits for kind 4")
  NativeChannels.dispatch(packet(post.id, host.descriptor.id, 4, .string("hi!"), status: 0))
  var outer = await waitReply(id)
  check(outer?.status == 0 && same(outer?.value ?? .null, .string("hi!")), "kind 4 resolves the async host call")
  NativeChannels.dispatch(packet(post.id, host.descriptor.id, 4, .string("again"), status: 0))
  drain()
  check(inbox.isEmpty, "duplicate kind 4 is ignored")

  id = send(api, "callbackError", ["code": .string("x")])
  check(await until { stubPostPending() }, "async host request 2 posted")
  let second = parseHost(takeBytes(stubTakeHostPost))!
  NativeChannels.dispatch(packet(second.id, host.descriptor.id, 4, .map(["code": .string("host.fail"), "message": .string("m"), "details": .null]), status: 1))
  outer = await waitReply(id)
  check(same(outer?.value ?? .null, .string("host.fail")), "host error reply maps to a typed code: \(String(describing: outer?.value))")

  // Cancellation: the native task is cancelled, kind 2 is posted, a late reply is ignored.
  id = send(api, "callbackRoundTrip", ["text": .string("slow")])
  check(await until { stubPostPending() }, "async host request 3 posted")
  let third = parseHost(takeBytes(stubTakeHostPost))!
  NativeChannels.dispatch(packet(id, api.descriptor.id, 2))
  check(await until { stubPostPending() }, "native cancel posts kind 2")
  let cancel = parseHost(takeBytes(stubTakeHostPost))
  check(cancel?.kind == 2 && cancel?.id == third.id && cancel?.channel == host.descriptor.id, "cancel post header")
  NativeChannels.dispatch(packet(third.id, host.descriptor.id, 4, .string("late"), status: 0))
  check(await noReply(id), "late reply after cancel is ignored")

  // Post failures.
  stubSetPostStatus(2)
  id = send(api, "callbackRoundTrip", ["text": .string("full")])
  outer = await waitReply(id)
  check(outer?.code == "host_queue_full", "queue full status: \(String(describing: outer?.value))")
  stubSetPostStatus(0)

  // Session reset fails pending host calls.
  let pending = Task { @MainActor () -> String in
    do { return try await SampleHost.decorate(text: "reset") } catch let error as NativeChannelError { return error.code } catch { return "other" }
  }
  check(await until { stubPostPending() }, "async host request 4 posted")
  _ = takeBytes(stubTakeHostPost)
  NativeChannels.dispatch(packet(0, host.descriptor.id, 3))
  check(await pending.value == "session_reset", "reset fails pending host calls")

  // Task cancellation of a direct caller.
  let direct = Task { @MainActor () -> Bool in
    do { _ = try await SampleHost.midpoint(a: Point(x: 0, y: 0), b: Point(x: 2, y: 2)); return false } catch is CancellationError { return true } catch { return false }
  }
  check(await until { stubPostPending() }, "async host request 5 posted")
  let fifth = parseHost(takeBytes(stubTakeHostPost))!
  direct.cancel()
  check(await direct.value, "task cancellation throws CancellationError")
  let cancelPost = parseHost(takeBytes(stubTakeHostPost))
  check(cancelPost?.kind == 2 && cancelPost?.id == fifth.id, "task cancellation posts kind 2")
  // A typed result.
  let typed = Task { @MainActor () -> Point? in try? await SampleHost.midpoint(a: Point(x: 0, y: 0), b: Point(x: 2, y: 2)) }
  check(await until { stubPostPending() }, "async host request 6 posted")
  let sixth = parseHost(takeBytes(stubTakeHostPost))!
  check(same(sixth.call["arguments"] ?? .null, .map(["a": Point(x: 0, y: 0).channelValue, "b": Point(x: 2, y: 2).channelValue])), "typed host arguments")
  NativeChannels.dispatch(packet(sixth.id, host.descriptor.id, 4, Point(x: 1, y: 1).channelValue, status: 0))
  check(await typed.value == Point(x: 1, y: 1), "typed host result")
}

@_silgen_name("stub_host_post_pending") func stubHostPostPendingRaw() -> Int32
func stubPostPending() -> Bool { stubHostPostPendingRaw() != 0 }

@main @MainActor struct ContractTests {
  static func main() async {
    let impl = SampleImpl()
    SampleApiChannel.register(impl)
    check(stubInvokeCalls() == 0, "no host call at registration")
    await testSync(impl)
    await testValues()
    await testAsync(impl)
    await testMeta()
    await testStreams(impl)
    await testHost()
    drain()
    check(NativeChannels.pending.isEmpty, "no pending calls left")
    if failures.isEmpty {
      print("PASS Swift typed contracts: \(checks) checks (sync, defaults, values, ranges, errors, async, cancel, background, streams, describe, host calls)")
      exit(0)
    }
    print("FAILED \(failures.count) of \(checks) checks")
    exit(1)
  }
}
