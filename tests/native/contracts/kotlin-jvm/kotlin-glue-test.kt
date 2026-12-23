package com.dotnative.contractsample.test

import android.os.Looper
import com.dotnative.contractsample.*
import com.dotnative.plugins.*
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import kotlin.system.exitProcess

// Runs the Kotlin SDK and the golden Contracts.g.kt on a plain JVM: android.* is replaced by
// the shims next to this file and the JNI bridge by jni-stubs.c. The test thread is the main looper.

object Stubs {
    @JvmStatic external fun takeReply(): ByteArray?

    @JvmStatic external fun takeHostPost(): ByteArray?

    @JvmStatic external fun takeInvokeRequest(): ByteArray?

    @JvmStatic external fun setPostStatus(status: Int)

    @JvmStatic external fun setInvoke(mode: Int, reply: ByteArray)

    @JvmStatic external fun invokeCalls(): Int
}

var checks = 0
val failures = mutableListOf<String>()

fun check(condition: Boolean, name: String) {
    checks++
    if (!condition) {
        failures.add(name)
        println("FAIL $name")
    }
}

fun sameWire(a: Any?, b: Any?): Boolean =
    when {
        a is ByteArray && b is ByteArray -> a.contentEquals(b)
        a is Double && b is Double -> (a.isNaN() && b.isNaN()) || a.toRawBits() == b.toRawBits()
        a is Map<*, *> && b is Map<*, *> -> a.size == b.size && a.all { (k, v) -> b.containsKey(k) && sameWire(v, b[k]) }
        a is List<*> && b is List<*> -> a.size == b.size && a.indices.all { sameWire(a[it], b[it]) }
        else -> a == b
    }

class Reply(val id: Long, val status: Int, val value: Any?) {
    val fields: Map<*, *>? get() = value as? Map<*, *>
    val code: String? get() = fields?.get("code") as? String
    val message: String get() = fields?.get("message") as? String ?: ""
}

class Flag {
    private val set = AtomicBoolean(false)
    val isSet get() = set.get()
    fun set() = set.set(true)
}

fun packet(id: Long, channel: Int, kind: Int, payload: Any? = null, status: Int? = null, hasPayload: Boolean = payload != null || status != null): ByteArray {
    val body = if (hasPayload) PluginCodec.encode(payload) else ByteArray(0)
    val extra = if (status != null) 4 else 0
    val buffer = ByteBuffer.allocate(16 + extra + body.size).order(ByteOrder.LITTLE_ENDIAN)
    buffer.putLong(id).putInt(channel).putInt(kind)
    if (status != null) buffer.putInt(status)
    buffer.put(body)
    return buffer.array()
}

val inbox = mutableListOf<Reply>()
var nextId = 1000L
val api = SampleApiChannel.contract
val host = SampleHost.contract

fun pump(milliseconds: Long = 2) {
    val queue = Looper.getMainLooper().queue
    val first = queue.poll(milliseconds, java.util.concurrent.TimeUnit.MILLISECONDS) ?: return
    first.run()
    while (true) (queue.poll() ?: break).run()
}

fun drain() {
    while (true) {
        val bytes = Stubs.takeReply() ?: return
        val buffer = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
        val id = buffer.long
        val status = buffer.int
        inbox.add(Reply(id, status, PluginCodec.decode(bytes.copyOfRange(12, bytes.size))))
    }
}

fun send(contract: ChannelContract, method: String, args: Map<String, Any?> = emptyMap()): Long {
    nextId++
    NativeChannels.dispatch(packet(nextId, contract.descriptor.id, 1, mapOf("method" to method, "arguments" to args)))
    return nextId
}

fun waitReply(id: Long, timeout: Long = 5000): Reply? {
    val deadline = System.currentTimeMillis() + timeout
    while (System.currentTimeMillis() < deadline) {
        drain()
        inbox.indexOfFirst { it.id == id }.let { if (it >= 0) return inbox.removeAt(it) }
        pump()
    }
    return null
}

fun call(contract: ChannelContract, method: String, args: Map<String, Any?> = emptyMap()): Reply =
    waitReply(send(contract, method, args)) ?: Reply(-1, 99, null)

fun until(timeout: Long = 5000, condition: () -> Boolean): Boolean {
    val deadline = System.currentTimeMillis() + timeout
    while (System.currentTimeMillis() < deadline) {
        if (condition()) return true
        pump()
    }
    return condition()
}

fun noReply(id: Long): Boolean {
    val end = System.currentTimeMillis() + 150
    while (System.currentTimeMillis() < end) pump()
    drain()
    return inbox.none { it.id == id }
}

fun streamContract(method: String) = ChannelContract(api.name + "#" + method, 1, "")

class Impl : SampleApi {
    var pings = 0
    @Volatile var delayCancelled = false
    val countCancellations = AtomicInteger()
    val failingCancellations = AtomicInteger()

    private fun thread() = if (Looper.myLooper() === Looper.getMainLooper()) "main" else "background"

    override fun add(a: Int, b: Int) = a + b
    override fun reset() { pings = 0 }
    override fun describe(point: Point, shade: Shade, precision: Int?, prefix: String) =
        "$prefix:${point.x},${point.y}:${(shade as? Shade.Unknown)?.let { "unknown(${it.raw})" } ?: shade.javaClass.simpleName}:${precision ?: "-"}"
    override fun echoScalars(value: Scalars) = value
    override fun echoNullables(value: Nullables) = value
    override fun echoCollections(value: Collections) = value
    override fun threadName() = thread()
    override fun failSync(code: String): Int =
        when (code) {
            "not_found" -> throw SampleNotFoundException("no such thing", mapOf("id" to 7L))
            "rejected" -> throw SampleRejectedException("rejected")
            else -> throw IllegalStateException("boom")
        }
    override fun callbackSum(a: Int, b: Int) = SampleHost.add(a, b)
    override fun ping(result: NativeResult<Unit>) { pings++; result.success(Unit) }
    override fun roundTripScalars(value: Scalars, result: NativeResult<Scalars>) = result.success(value)
    override fun roundTripCollections(value: Collections?, result: NativeResult<Collections?>) = result.success(value)
    override fun delay(milliseconds: Int, result: NativeResult<Int>) {
        delayCancelled = false
        val worker = Thread {
            try {
                Thread.sleep(milliseconds.toLong())
                result.success(milliseconds)
            } catch (_: InterruptedException) {
            }
        }
        result.onCancel {
            delayCancelled = true
            worker.interrupt()
        }
        worker.start()
    }
    override fun wasCancelled(result: NativeResult<Boolean>) = result.success(delayCancelled)
    override fun backgroundThreadName(result: NativeResult<String>) = result.success(thread())
    override fun fail(code: String, message: String, result: NativeResult<Unit>) =
        result.failure(if (code == "sample.not_found") SampleNotFoundException(message) else NativeChannelException(code, message))
    override fun callbackRoundTrip(text: String, result: NativeResult<String>) {
        val handle = SampleHost.decorate(text) { outcome -> outcome.fold({ result.success(it) }, { result.failure(it) }) }
        result.onCancel { handle.cancel() }
    }
    override fun callbackError(code: String, result: NativeResult<String>) {
        SampleHost.fail(code) { outcome -> result.success((outcome.exceptionOrNull() as? NativeChannelException)?.code ?: "none") }
    }
    override fun callbackThreadKind(result: NativeResult<String>) {
        Thread {
            try {
                result.success(SampleHost.threadKind())
            } catch (error: Exception) {
                result.failure(error)
            }
        }.start()
    }
    override fun count(total: Int, intervalMilliseconds: Int, sink: NativeStreamSink<Progress>): NativeCancellable {
        val stop = Flag()
        Thread {
            var step = 1
            while (step <= total) {
                if (stop.isSet) return@Thread
                sink.success(Progress(step, total, "step $step"))
                step++
                Thread.sleep(intervalMilliseconds.toLong())
            }
            if (!stop.isSet) sink.endOfStream()
        }.start()
        return NativeCancellable {
            countCancellations.incrementAndGet()
            stop.set()
        }
    }
    override fun failingStream(failAfter: Int, sink: NativeStreamSink<Int>): NativeCancellable {
        for (i in 0 until failAfter) sink.success(i)
        sink.failure(SampleRejectedException("boom"))
        return NativeCancellable { failingCancellations.incrementAndGet() }
    }
}

fun scalars(low: Boolean) = ScalarsCodec.decode(ChannelReader(ScalarsFixtures.wire(low)))

object ScalarsFixtures {
    fun wire(low: Boolean): Map<String, Any?> =
        mapOf(
            "flag" to !low, "i8" to if (low) -128L else 127L, "i16" to if (low) -32768L else 32767L,
            "i32" to if (low) Int.MIN_VALUE.toLong() else Int.MAX_VALUE.toLong(), "i64" to if (low) Long.MIN_VALUE else Long.MAX_VALUE,
            "u8" to if (low) 0L else 255L, "u16" to if (low) 0L else 65535L, "u32" to if (low) 0L else 4294967295L, "u64" to if (low) 0L else -1L,
            "f32" to if (low) Double.NEGATIVE_INFINITY else Float.MAX_VALUE.toDouble(), "f64" to if (low) Double.NaN else Double.MAX_VALUE,
            "money" to if (low) "-79228162514264337593543950335" else "0.0000000000000000000000000001",
            "text" to if (low) "" else "čćž 😄", "blob" to byteArrayOf(0, -1), "memory" to ByteArray(0),
            "when" to listOf(if (low) Long.MIN_VALUE else Long.MAX_VALUE, if (low) -840L else 840L),
            "elapsed" to if (low) Long.MIN_VALUE else Long.MAX_VALUE,
            "id" to "123e4567-e89b-12d3-a456-426614174000", "link" to "https://example.com/a?b=1#c",
            "shade" to if (low) 0L else 77L, "priority" to if (low) 0L else 5L,
        )
}

fun testSync() {
    var reply = call(api, "add", mapOf("a" to 2L, "b" to 3L))
    check(reply.status == 0 && reply.value == 5L, "sync add")
    reply = call(api, "add", mapOf("a" to 2L))
    check(reply.code == "invalid_argument" && reply.message == "add.b: is required", "missing argument: ${reply.message}")
    reply = call(api, "add", mapOf("a" to "x", "b" to 1L))
    check(reply.message == "add.a: expected integer, got string", "type mismatch: ${reply.message}")
    reply = call(api, "add", mapOf("a" to 2147483648L, "b" to 1L))
    check(reply.message == "add.a: 2147483648 is out of range for Int32", "int32 range: ${reply.message}")
    val id = send(api, "add", mapOf("a" to 1L, "b" to 1L))
    drain()
    check(inbox.any { it.id == id }, "sync reply is produced before dispatch returns")
    inbox.clear()
    val point = PointCodec.encode(Point(1.5, 2.5))
    check(call(api, "describe", mapOf("point" to point)).value == "p:1.5,2.5:Dark:-", "defaults")
    check(call(api, "describe", mapOf("point" to point, "shade" to 99L, "precision" to 3L, "prefix" to "q")).value == "q:1.5,2.5:unknown(99):3", "explicit args")
    check(call(api, "describe", mapOf("point" to point, "precision" to null)).value == "p:1.5,2.5:Dark:-", "explicit null")
    check(call(api, "reset").let { it.status == 0 && it.value == null }, "void sync")
    check(call(api, "threadName").value == "main", "sync handler on the main looper")
    reply = call(api, "failSync", mapOf("code" to "not_found"))
    check(reply.code == "sample.not_found" && reply.message == "no such thing" && reply.fields?.get("details") == mapOf("id" to 7L), "declared error")
    check(call(api, "failSync", mapOf("code" to "rejected")).code == "sample.rejected", "declared error 2")
    check(call(api, "failSync", mapOf("code" to "x")).code == "native_error", "other throw is native_error")
    check(call(api, "nope").code == "not_implemented", "unknown method")
}

fun testValues() {
    for (low in listOf(true, false)) {
        val wire = ScalarsFixtures.wire(low)
        var reply = call(api, "echoScalars", mapOf("value" to wire))
        check(reply.status == 0 && sameWire(reply.value, ScalarsCodec.encode(scalars(low))), "scalars echo low=$low")
        reply = call(api, "roundTripScalars", mapOf("value" to wire))
        check(reply.status == 0 && sameWire(reply.value, ScalarsCodec.encode(scalars(low))), "async scalars echo low=$low")
    }
    check((call(api, "echoScalars", mapOf("value" to ScalarsFixtures.wire(false))).value as Map<*, *>)["u64"] == -1L, "u64 max is -1 on the wire")
    for ((member, bad, expected) in listOf(
        Triple("u8", 300L, "echoScalars.value.u8: 300 is out of range for UInt8"),
        Triple("i8", 128L, "echoScalars.value.i8: 128 is out of range for Int8"),
        Triple("u32", 4294967296L, "echoScalars.value.u32: 4294967296 is out of range for UInt32"),
        Triple("text", 1L, "echoScalars.value.text: expected string, got integer"),
        Triple("link", "http://exa mple", "echoScalars.value.link: 'http://exa mple' is not a valid URI"),
        Triple("priority", 256L, "echoScalars.value.priority: 256 is out of range for UInt8"),
    )) {
        val broken = ScalarsFixtures.wire(false).toMutableMap().also { it[member] = bad }
        val reply = call(api, "echoScalars", mapOf("value" to broken))
        check(reply.code == "invalid_argument" && reply.message == expected, "range $member: ${reply.message}")
    }
    val nulls = call(api, "echoNullables", mapOf("value" to emptyMap<String, Any?>()))
    check(nulls.status == 0 && (nulls.value as Map<*, *>).values.all { it == null }, "missing nullable members are null")
    val tree = mapOf("name" to "r", "children" to listOf(mapOf("name" to "c", "children" to emptyList<Any?>())))
    val collections = mapOf(
        "numbers" to listOf(-2147483648L, 0L), "names" to listOf("a"), "points" to listOf(mapOf("x" to Double.POSITIVE_INFINITY, "y" to 0.5)),
        "optional" to listOf("x", null), "counts" to mapOf("a" to Long.MAX_VALUE), "labels" to mapOf("-1" to "neg"),
        "nested" to mapOf("p" to listOf<Any?>()), "tree" to tree,
    )
    val reply = call(api, "echoCollections", mapOf("value" to collections))
    check(sameWire(reply.value, collections), "collections with nested tree")
    val bad = call(api, "echoCollections", mapOf("value" to collections + ("labels" to mapOf("x" to "v"))))
    check(bad.message == "echoCollections.value.labels[x]: 'x' is not a valid Int32 key", "bad key: ${bad.message}")
    check(call(api, "roundTripCollections", mapOf("value" to null)).let { it.status == 0 && it.value == null }, "nullable async")
}

fun testAsync(impl: Impl) {
    check(call(api, "ping").let { it.status == 0 && it.value == null && impl.pings == 1 }, "async void")
    check(call(api, "delay", mapOf("milliseconds" to 10L)).value == 10L, "async delay")
    val id = send(api, "delay", mapOf("milliseconds" to 10_000L))
    check(until { true }, "tick")
    NativeChannels.dispatch(packet(id, api.descriptor.id, 2, hasPayload = false))
    check(until { impl.delayCancelled }, "cancellation hook ran (kind 2)")
    check(call(api, "wasCancelled").value == true, "wasCancelled")
    check(noReply(id), "no reply for a cancelled call")
    val reset = send(api, "delay", mapOf("milliseconds" to 10_000L))
    impl.delayCancelled = false
    NativeChannels.dispatch(packet(0, api.descriptor.id, 3, hasPayload = false))
    check(until { impl.delayCancelled } && noReply(reset), "session reset cancels pending async calls")
    check(call(api, "fail", mapOf("code" to "sample.not_found", "message" to "m")).code == "sample.not_found", "async declared error")
    check(call(api, "fail", mapOf("code" to "custom.code", "message" to "m2")).let { it.code == "custom.code" && it.message == "m2" }, "async custom code")
    check(call(api, "fail", mapOf("code" to 1L, "message" to "m")).message == "fail.code: expected string, got integer", "async invalid argument")
    check(call(api, "backgroundThreadName").value == "background", "[Background] runs off the main looper")
}

fun testMeta() {
    val reply = call(ChannelContract(api.name + "#contract", 1, ""), "describe")
    check(reply.value == mapOf("version" to 1L, "hash" to "45efeb0992b0c1a3", "generator" to 1L), "describe: ${reply.value}")
    NativeChannels.dispatch(packet(5, api.descriptor.id, 9, null))
    NativeChannels.dispatch(packet(424242, host.descriptor.id, 4, "late", status = 0))
    drain()
    check(inbox.isEmpty(), "unknown kinds are harmless")
}

fun testStreams(impl: Impl) {
    val count = streamContract("count")
    check(call(count, "listen", mapOf("total" to 3L, "intervalMilliseconds" to 5L)).status == 0, "listen")
    for (step in 1..3) {
        val event = call(count, "next").fields
        check(event?.get("event") == "data" && (event["value"] as Map<*, *>)["step"] == step.toLong() && (event["value"] as Map<*, *>)["msg"] == "step $step", "stream data $step")
    }
    check(call(count, "next").fields?.get("event") == "end", "stream end")
    check(until { impl.countCancellations.get() == 1 }, "cancellation runs when the producer ends")
    call(count, "cancel")
    check(impl.countCancellations.get() == 1, "cancellation at most once")
    impl.countCancellations.set(0)
    call(count, "listen", mapOf("total" to 1000L, "intervalMilliseconds" to 2L))
    check(call(count, "next").fields?.get("event") == "data", "running stream delivers")
    call(count, "cancel")
    check(impl.countCancellations.get() == 1, "unsubscribe invokes the cancellation")
    check(call(count, "next").code == "not_listening", "not listening after cancel")
    impl.countCancellations.set(0)
    call(count, "listen", mapOf("total" to 1000L, "intervalMilliseconds" to 2L))
    NativeChannels.dispatch(packet(0, count.descriptor.id, 3, hasPayload = false))
    check(impl.countCancellations.get() == 1, "reset invokes the cancellation")
    val failing = streamContract("failingStream")
    call(failing, "listen", mapOf("failAfter" to 2L))
    check(call(failing, "next").fields?.get("value") == 0L && call(failing, "next").fields?.get("value") == 1L, "data before the error")
    val event = call(failing, "next").fields
    check(event?.get("event") == "error" && event["code"] == "sample.rejected" && event["message"] == "boom", "typed stream error: $event")
    check(impl.failingCancellations.get() == 1, "terminal error stops the producer")
    call(failing, "cancel")
    call(count, "listen", mapOf("total" to "x", "intervalMilliseconds" to 1L))
    val invalid = call(count, "next").fields
    check(invalid?.get("code") == "invalid_argument" && invalid["message"] == "count.total: expected integer, got string", "stream invalid argument: $invalid")
    call(count, "cancel")
    call(count, "listen", mapOf("total" to 1000L, "intervalMilliseconds" to 50L))
    check(call(count, "listen", mapOf("total" to 1L, "intervalMilliseconds" to 1L)).code == "busy", "one consumer")
    call(count, "cancel")
}

fun hostReply(status: Int, value: Any?): ByteArray {
    val body = PluginCodec.encode(value)
    return ByteBuffer.allocate(12 + body.size).order(ByteOrder.LITTLE_ENDIAN).putLong(1).putInt(status).put(body).array()
}

class HostRequest(bytes: ByteArray) {
    val id: Long
    val channel: Int
    val kind: Int
    val call: Map<*, *>?
    init {
        val buffer = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
        id = buffer.long
        channel = buffer.int
        kind = buffer.int
        call = if (bytes.size > 16) PluginCodec.decode(bytes.copyOfRange(16, bytes.size)) as? Map<*, *> else null
    }
}

fun testHost() {
    Stubs.setInvoke(0, hostReply(0, 5L))
    check(call(api, "callbackSum", mapOf("a" to 2L, "b" to 3L)).value == 5L, "sync host call")
    val request = Stubs.takeInvokeRequest()?.let { HostRequest(it) }
    check(request != null && request.id > 0 && request.channel == host.descriptor.id && request.kind == 1, "sync host request header")
    check(request?.call?.get("method") == "add" && request.call["hash"] == "6901a07a9c0951ac" && request.call["arguments"] == mapOf("a" to 2L, "b" to 3L), "sync host request payload")
    Stubs.setInvoke(1, ByteArray(0))
    check(call(api, "callbackSum", mapOf("a" to 1L, "b" to 1L)).code == "missing_host", "no host is missing_host")
    Stubs.setInvoke(3, ByteArray(0))
    check(call(api, "callbackSum", mapOf("a" to 1L, "b" to 1L)).code == "sync_timeout", "status 3 is sync_timeout")
    Stubs.setInvoke(0, hostReply(1, mapOf("code" to "exception", "message" to "host failed", "details" to "T")))
    val error = call(api, "callbackSum", mapOf("a" to 1L, "b" to 1L))
    check(error.code == "exception" && error.message == "host failed" && error.fields?.get("details") == "T", "host error keeps code, message and details")
    Stubs.setInvoke(0, hostReply(0, "nope"))
    check(call(api, "callbackSum", mapOf("a" to 1L, "b" to 1L)).message == "add: expected integer, got string", "host result decode failure")

    // [MainThread] default is enforced, [Background] works anywhere.
    val before = Stubs.invokeCalls()
    var wrong: String? = null
    Thread {
        wrong = try { SampleHost.add(1, 2).toString() } catch (e: NativeChannelException) { e.code }
    }.also { it.start(); it.join() }
    check(wrong == "wrong_thread" && Stubs.invokeCalls() == before, "main-thread host call off the UI thread is wrong_thread")
    Stubs.setInvoke(0, hostReply(0, "background-ok"))
    var kind: String? = null
    Thread { kind = SampleHost.threadKind() }.also { it.start(); it.join() }
    check(kind == "background-ok" && Stubs.invokeCalls() == before + 1, "background host call from any thread")
    check(call(api, "callbackThreadKind").value == "background-ok", "callbackThreadKind")

    // Async host call resolved by kind 4.
    while (Stubs.takeHostPost() != null) { }
    var id = send(api, "callbackRoundTrip", mapOf("text" to "hi"))
    var post: HostRequest? = null
    check(until { Stubs.takeHostPost()?.let { post = HostRequest(it) } != null }, "async host request posted")
    check(post!!.kind == 1 && post!!.channel == host.descriptor.id && post!!.call?.get("method") == "decorate" && post!!.call?.get("hash") == "6901a07a9c0951ac" && post!!.call?.get("arguments") == mapOf("text" to "hi"), "async host request payload")
    drain()
    check(inbox.none { it.id == id }, "caller waits for kind 4")
    NativeChannels.dispatch(packet(post!!.id, host.descriptor.id, 4, "hi!", status = 0))
    check(waitReply(id)?.value == "hi!", "kind 4 resolves the async host call")
    NativeChannels.dispatch(packet(post!!.id, host.descriptor.id, 4, "again", status = 0))
    drain()
    check(inbox.isEmpty(), "duplicate kind 4 is ignored")
    id = send(api, "callbackError", mapOf("code" to "x"))
    check(until { Stubs.takeHostPost()?.let { post = HostRequest(it) } != null }, "async host request 2 posted")
    NativeChannels.dispatch(packet(post!!.id, host.descriptor.id, 4, mapOf("code" to "host.fail", "message" to "m", "details" to null), status = 1))
    check(waitReply(id)?.value == "host.fail", "host error maps to a typed code")

    // Native cancellation posts kind 2 and ignores the late reply.
    id = send(api, "callbackRoundTrip", mapOf("text" to "slow"))
    check(until { Stubs.takeHostPost()?.let { post = HostRequest(it) } != null }, "async host request 3 posted")
    NativeChannels.dispatch(packet(id, api.descriptor.id, 2, hasPayload = false))
    var cancel: HostRequest? = null
    check(until { Stubs.takeHostPost()?.let { cancel = HostRequest(it) } != null }, "cancel is posted")
    check(cancel?.kind == 2 && cancel?.id == post!!.id && cancel?.channel == host.descriptor.id, "cancel post header")
    NativeChannels.dispatch(packet(post!!.id, host.descriptor.id, 4, "late", status = 0))
    check(noReply(id), "late reply after cancel is ignored")

    Stubs.setPostStatus(2)
    id = send(api, "callbackRoundTrip", mapOf("text" to "full"))
    check(waitReply(id)?.code == "host_queue_full", "queue full status")
    Stubs.setPostStatus(0)

    // Session reset fails pending host calls.
    var outcome: Result<String>? = null
    SampleHost.decorate("reset") { outcome = it }
    check(until { Stubs.takeHostPost() != null }, "async host request 4 posted")
    NativeChannels.dispatch(packet(0, host.descriptor.id, 3, hasPayload = false))
    check(until { outcome != null } && (outcome!!.exceptionOrNull() as? NativeChannelException)?.code == "session_reset", "reset fails pending host calls")

    // A typed result.
    var point: Result<Point>? = null
    SampleHost.midpoint(Point(0.0, 0.0), Point(2.0, 2.0)) { point = it }
    check(until { Stubs.takeHostPost()?.let { post = HostRequest(it) } != null }, "async host request 5 posted")
    check(post!!.call?.get("arguments") == mapOf("a" to mapOf("x" to 0.0, "y" to 0.0), "b" to mapOf("x" to 2.0, "y" to 2.0)), "typed host arguments")
    NativeChannels.dispatch(packet(post!!.id, host.descriptor.id, 4, mapOf("x" to 1.0, "y" to 1.0), status = 0))
    check(until { point != null } && point!!.getOrNull() == Point(1.0, 1.0), "typed host result")
}

fun main(arguments: Array<String>) {
    System.load(arguments[0])
    Looper.mainThread = Thread.currentThread()
    val impl = Impl()
    SampleApiChannel.register(impl)
    testSync()
    testValues()
    testAsync(impl)
    testMeta()
    testStreams(impl)
    testHost()
    ThreadCallsTest(::check).run()
    drain()
    if (failures.isEmpty()) {
        println("PASS Kotlin typed contracts on the JVM: $checks checks (sync, defaults, values, ranges, errors, async, cancel, background, streams, describe, host calls)")
        exitProcess(0)
    }
    println("FAILED ${failures.size} of $checks checks")
    exitProcess(1)
}
