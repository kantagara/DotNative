package com.dotnative.plugins

import android.app.Activity
import android.content.Intent
import android.os.Handler
import android.os.Looper
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.charset.CodingErrorAction
import java.security.MessageDigest

class ChannelDescriptor internal constructor(internal val id: Int) {
    constructor(name: String, version: Long = 1) : this(identity(name, version))

    companion object {
        private fun identity(name: String, version: Long): Int {
            require(name.isNotBlank() && version in 1..0xffffffffL) {
                "Channel name and version must be valid"
            }
            val digest =
                MessageDigest.getInstance("SHA-256")
                    .digest("$name/v$version".toByteArray(Charsets.UTF_8))
            val id = ByteBuffer.wrap(digest).order(ByteOrder.LITTLE_ENDIAN).int
            require(id != 0) { "Channel name resolves to a reserved transport ID" }
            return id
        }
    }
}

object PluginCodec {
    const val LIMIT = 1048576

    fun encode(value: Any?): ByteArray {
        val out = ByteArrayOutputStream()
        fun number(n: Long, count: Int) {
            repeat(count) { out.write((n ushr (it * 8)).toInt() and 255) }
        }
        fun write(v: Any?, depth: Int) {
            require(depth <= 16 && out.size() <= LIMIT)
            when (v) {
                null -> out.write(0)
                is Boolean -> out.write(if (v) 2 else 1)
                is Double -> {
                    out.write(8)
                    number(v.toRawBits(), 8)
                }
                is Float -> {
                    out.write(8)
                    number(v.toDouble().toRawBits(), 8)
                }
                is Number -> {
                    require(v is Long || v is Int)
                    out.write(3)
                    number(v.toLong(), 8)
                }
                is String -> {
                    val bytes = v.toByteArray(Charsets.UTF_8)
                    require(bytes.size <= LIMIT - out.size() - 5)
                    out.write(4)
                    number(bytes.size.toLong(), 4)
                    out.write(bytes)
                }
                is ByteArray -> {
                    require(v.size <= LIMIT - out.size() - 5)
                    out.write(5)
                    number(v.size.toLong(), 4)
                    out.write(v)
                }
                is Map<*, *> -> {
                    require(v.size <= 4096)
                    out.write(6)
                    number(v.size.toLong(), 4)
                    v.forEach { (k, x) ->
                        require(k is String)
                        write(k, depth + 1)
                        write(x, depth + 1)
                    }
                }
                is List<*> -> {
                    require(v.size <= 4096)
                    out.write(7)
                    number(v.size.toLong(), 4)
                    v.forEach { write(it, depth + 1) }
                }
                else -> error("Unsupported plugin value")
            }
        }
        write(value, 0)
        require(out.size() <= LIMIT)
        return out.toByteArray()
    }

    fun decode(bytes: ByteArray): Any? {
        require(bytes.size <= LIMIT)
        val data = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
        fun count(max: Int): Int {
            val n = data.int
            require(n in 0..max)
            return n
        }
        fun blob(): ByteArray {
            val n = count(LIMIT)
            require(n <= data.remaining())
            return ByteArray(n).also { data.get(it) }
        }
        fun read(depth: Int): Any? {
            require(depth <= 16)
            return when (data.get().toInt()) {
                0 -> null
                1 -> false
                2 -> true
                3 -> data.long
                8 -> data.double
                4 ->
                    Charsets.UTF_8.newDecoder()
                        .onMalformedInput(CodingErrorAction.REPORT)
                        .decode(ByteBuffer.wrap(blob()))
                        .toString()
                5 -> blob()
                6 ->
                    linkedMapOf<String, Any?>().also { map ->
                        repeat(count(4096)) {
                            val k = read(depth + 1)
                            require(k is String && !map.containsKey(k))
                            map[k] = read(depth + 1)
                        }
                    }
                7 -> List(count(4096)) { read(depth + 1) }
                else -> error("Unknown plugin value")
            }
        }
        val result = read(0)
        require(!data.hasRemaining())
        return result
    }
}

class PluginReply internal constructor(private val id: Long) {
    private var completed = false
    var onCancel: (() -> Unit)? = null

    fun success(value: Any? = null): Boolean = finish(0, value)

    fun failure(code: String, message: String, details: Any? = null) {
        finish(1, mapOf("code" to code, "message" to message, "details" to details))
    }

    internal fun cancel() {
        if (!completed) {
            completed = true
            runCatching { onCancel?.invoke() }
            onCancel = null
        }
    }

    private fun finish(status: Int, value: Any?): Boolean {
        check(Looper.myLooper() == Looper.getMainLooper())
        if (completed) return false
        completed = true
        onCancel = null
        NativeChannels.pending.remove(id)
        val payload =
            try {
                PluginCodec.encode(value)
            } catch (_: Exception) {
                return NativeChannels.reply(
                    id,
                    1,
                    PluginCodec.encode(
                        mapOf(
                            "code" to "invalid_reply",
                            "message" to "Plugin returned an invalid value",
                        ),
                    ),
                )
            }
        return NativeChannels.reply(id, status, payload)
    }
}

class NativeChannel {
    var methodCallHandler: ((String, Any?, PluginReply) -> Unit)? = null
    /** Receives kind 4 packets (C# answers to host calls started with `nativeHostPost`). */
    var hostReplyHandler: ((Long, Int, Any?) -> Unit)? = null
    var onDetach: (() -> Unit)? = null
    internal val handlers = mutableMapOf<String, (Any?, PluginReply) -> Unit>()
    var onReset: (() -> Unit)? = null

    fun handle(method: String, handler: (Any?, PluginReply) -> Unit) {
        check(!handlers.containsKey(method))
        handlers[method] = handler
    }
}

object NativeChannels {
    val main = Handler(Looper.getMainLooper())
    private val mainCalls = CallThread(Looper.getMainLooper())
    @Volatile private var appCalls = mainCalls
    internal val pending = mutableMapOf<Long, PluginReply>()
    private val channels = mutableMapOf<Int, NativeChannel>()
    private val results = mutableMapOf<Int, (Int, Intent?) -> Unit>()
    val activityResultListeners = mutableListOf<(Int, Int, Intent?) -> Boolean>()
    val permissionResultListeners = mutableListOf<(Int, Array<String>, IntArray) -> Boolean>()
    val newIntentListeners = mutableListOf<(Intent) -> Boolean>()
    private var requestCode = 4096

    @JvmStatic private external fun registerNative(id: Int): Int

    @JvmStatic private external fun nativeReply(bytes: ByteArray): Int

    /** 0 queued, -1 invalid, 2 queue full. Any thread. */
    @JvmStatic private external fun nativeHostPost(bytes: ByteArray): Int

    /**
     * Synchronous host call. `null`: no host. A single byte: a non-zero status (3 = timeout).
     * Otherwise the reply bytes `[call id u64][status u32][value]`.
     */
    @JvmStatic private external fun nativeHostInvoke(bytes: ByteArray): ByteArray?

    internal fun hostPost(bytes: ByteArray): Int = nativeHostPost(bytes)

    /** Calls from the main thread run on the application's thread, all others on the calling thread. */
    internal fun hostInvoke(bytes: ByteArray): ByteArray? =
        if (mainCalls.isCurrent()) appCalls.call(mainCalls) { nativeHostInvoke(bytes) }
        else nativeHostInvoke(bytes)

    /** Called by the runner before the plugins register, if C# has a thread of its own. */
    @JvmStatic
    fun runApplicationOn(looper: Looper) {
        appCalls = CallThread(looper)
    }

    fun channel(name: String, version: Long = 1): NativeChannel =
        channel(ChannelDescriptor(name, version))

    fun channel(id: ChannelDescriptor): NativeChannel {
        check(Looper.myLooper() == Looper.getMainLooper())
        return channels.getOrPut(id.id) {
            check(registerNative(id.id) == 0)
            NativeChannel()
        }
    }

    internal fun reply(id: Long, status: Int, payload: ByteArray): Boolean {
        val packet =
            ByteBuffer.allocate(12 + payload.size)
                .order(ByteOrder.LITTLE_ENDIAN)
                .putLong(id)
                .putInt(status)
                .put(payload)
                .array()
        return nativeReply(packet) == 0
    }

    /** Handles one request of the application on the main thread, before it returns. */
    @JvmStatic
    fun dispatch(bytes: ByteArray) = mainCalls.call(appCalls) { handle(bytes) }

    private fun handle(bytes: ByteArray) {
        val header = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
        val id = header.long
        val channel = header.int
        val kind = header.int
        if (kind == 4) {
            if (bytes.size >= 20) {
                val status = header.int
                val value = runCatching { PluginCodec.decode(bytes.copyOfRange(20, bytes.size)) }
                if (value.isSuccess) channels[channel]?.hostReplyHandler?.invoke(id, status, value.getOrNull())
            }
            return
        }
        if (kind == 2) {
            pending.remove(id)?.cancel()
            return
        }
        if (kind == 3) {
            val calls = pending.values.toList()
            pending.clear()
            calls.forEach { it.cancel() }
            channels[channel]?.onReset?.invoke()
            return
        }
        // Unknown kinds are ignored; only kind 1 starts a call.
        if (kind != 1) return
        val reply = PluginReply(id)
        pending[id] = reply
        try {
            val call =
                PluginCodec.decode(bytes.copyOfRange(16, bytes.size)) as? Map<*, *>
                    ?: error("Expected a method call")
            val method = call["method"] as? String ?: error("Expected a method name")
            val handler = channels[channel]?.handlers?.get(method)
            if (handler != null) handler(call["arguments"], reply)
            else {
                val fallback = channels[channel]?.methodCallHandler
                if (fallback != null) fallback(method, call["arguments"], reply)
                else reply.failure("not_implemented", "Unknown plugin method")
            }
        } catch (error: Exception) {
            reply.failure("invalid_arguments", error.message ?: "Plugin request failed")
        }
    }

    fun launch(activity: Activity, intent: Intent, callback: (Int, Intent?) -> Unit): Int {
        check(requestCode < 65535) { "Activity request codes exhausted" }
        val code = requestCode++
        results[code] = callback
        try {
            activity.startActivityForResult(intent, code)
        } catch (error: Exception) {
            results.remove(code)
            throw error
        }
        return code
    }

    fun cancelResult(code: Int) {
        results.remove(code)
    }

    @JvmStatic
    fun activityResult(code: Int, status: Int, data: Intent?) {
        results.remove(code)?.invoke(status, data)
        activityResultListeners.toList().forEach { it(code, status, data) }
    }

    @JvmStatic
    fun permissionResult(code: Int, permissions: Array<String>, grants: IntArray) {
        permissionResultListeners.toList().forEach { it(code, permissions, grants) }
    }

    @JvmStatic
    fun newIntent(intent: Intent) {
        newIntentListeners.toList().forEach { it(intent) }
    }

    @JvmStatic
    fun detach() {
        results.clear()
        channels.values.forEach {
            it.onReset?.invoke()
            it.onDetach?.invoke()
        }
        val calls = pending.values.toList()
        pending.clear()
        calls.forEach { it.cancel() }
        channels.clear()
        activityResultListeners.clear()
        permissionResultListeners.clear()
        newIntentListeners.clear()
    }
}
