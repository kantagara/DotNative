package com.dotnative.plugins

import android.os.Looper
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.CancellationException
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong

// Typed contract runtime (docs/plugin-channels.md). Generated
// `<Plugin>.Contracts.g.kt` files call exactly the members declared here and in ChannelValues.kt.

/** Identity of a generated contract. */
class ChannelContract(val name: String, val version: Long, val hash: String) {
    val generator: Long = 1

    val descriptor: ChannelDescriptor
        get() = ChannelDescriptor(name, version)

    /** Event channel of a stream method: `name#method` at the contract version. */
    fun stream(method: String): ChannelDescriptor = ChannelDescriptor("$name#$method", version)
}

class ChannelErrorInfo(val code: String, val message: String, val details: Any?)

object ChannelErrors {
    /** Reply fields of any thrown error: `NativeChannelException` keeps its code, anything else is `native_error`. */
    fun describe(error: Throwable): ChannelErrorInfo =
        if (error is NativeChannelException) ChannelErrorInfo(error.code, error.message ?: "", error.details)
        else ChannelErrorInfo("native_error", error.message ?: error.toString(), null)
}

private fun onMainThread(): Boolean = Looper.myLooper() == Looper.getMainLooper()

private fun runOnMain(work: () -> Unit) {
    if (onMainThread()) work() else NativeChannels.main.post { work() }
}

/** Stops a stream producer or a host call. */
fun interface NativeCancellable {
    fun cancel()

    companion object {
        val NONE = NativeCancellable {}
    }
}

/**
 * Completion of an asynchronous method. Safe to complete from any thread (the reply is
 * marshalled to the main looper); only the first completion counts.
 */
class NativeResult<T> internal constructor(
    private val reply: PluginReply,
    private val codec: ChannelCodec<T>,
) {
    private val done = AtomicBoolean(false)
    private val lock = Any()
    private var cancelled = false
    private var handler: (() -> Unit)? = null

    /** True once the caller cancelled (kind 2) or the session reset. */
    val isCancelled: Boolean
        get() = synchronized(lock) { cancelled }

    init {
        reply.onCancel = {
            val pending =
                synchronized(lock) {
                    cancelled = true
                    handler.also { handler = null }
                }
            pending?.invoke()
        }
    }

    /** Registers the cancellation hook; runs immediately when already cancelled. Last one wins. */
    fun onCancel(block: () -> Unit) {
        val runNow =
            synchronized(lock) {
                if (cancelled) true else { handler = block; false }
            }
        if (runNow) block()
    }

    fun success(value: T) {
        if (!done.compareAndSet(false, true)) return
        runOnMain {
            try {
                reply.success(codec.encode(value))
            } catch (error: Exception) {
                ChannelCall.fail(reply, error)
            }
        }
    }

    fun failure(error: Throwable) {
        if (!done.compareAndSet(false, true)) return
        runOnMain { ChannelCall.fail(reply, error) }
    }
}

object ChannelCall {
    private val background =
        Executors.newCachedThreadPool { task ->
            Thread(task, "dotnative-contract").also { it.isDaemon = true }
        }

    /** Runs `body` inline and replies with its encoded value or the mapped error. */
    fun sync(reply: PluginReply, body: () -> Any?) {
        try {
            reply.success(body())
        } catch (error: Exception) {
            fail(reply, error)
        }
    }

    /** Runs `start` on the main looper; it decodes the arguments and calls the implementation. */
    fun <T> async(reply: PluginReply, codec: ChannelCodec<T>, start: (NativeResult<T>) -> Unit) {
        val result = NativeResult(reply, codec)
        try {
            start(result)
        } catch (error: Exception) {
            result.failure(error)
        }
    }

    /**
     * `[Background]`: `prepare` decodes on the main looper and returns the work, which runs
     * on an SDK executor thread; the reply is marshalled back to the main looper.
     */
    fun <T> background(reply: PluginReply, codec: ChannelCodec<T>, prepare: () -> (NativeResult<T>) -> Unit) {
        val result = NativeResult(reply, codec)
        val work =
            try {
                prepare()
            } catch (error: Exception) {
                result.failure(error)
                return
            }
        background.execute {
            try {
                work(result)
            } catch (error: Exception) {
                result.failure(error)
            }
        }
    }

    internal fun fail(reply: PluginReply, error: Throwable) {
        val info = ChannelErrors.describe(error)
        reply.failure(info.code, info.message, info.details)
    }
}

object ChannelMeta {
    /** Registers `name#contract` v1 with `describe` -> `{version, hash, generator}`. */
    fun register(contract: ChannelContract) {
        NativeChannels.channel(contract.name + "#contract", 1).handle("describe") { _, reply ->
            reply.success(
                mapOf("version" to contract.version, "hash" to contract.hash, "generator" to contract.generator),
            )
        }
    }
}

/** Typed event sink. Usable from any thread; events are marshalled to the main looper. */
class NativeStreamSink<T> internal constructor(
    private val sink: NativeEventSink,
    private val codec: ChannelCodec<T>,
) {
    fun success(value: T) = sink.success(codec.encode(value))

    /** Terminates the stream with an error (typed errors keep their code). */
    fun failure(error: Throwable) {
        val info = ChannelErrors.describe(error)
        sink.failure(info.code, info.message, info.details)
    }

    fun endOfStream() = sink.endOfStream()
}

object ChannelStream {
    private class Subscription {
        var cancellation: NativeCancellable? = null
        var finished = false

        fun reset() {
            cancellation = null
            finished = false
        }

        fun attach(value: NativeCancellable) {
            if (finished) value.cancel() else cancellation = value
        }

        fun finish() {
            finished = true
            val value = cancellation
            cancellation = null
            value?.cancel()
        }
    }

    private val retained = mutableListOf<NativeEventChannel>()

    /**
     * Registers the event channel `name#method` of a stream method. `listen` receives the raw
     * `listen` argument map; throwing terminates the stream with the mapped error. The returned
     * cancellation runs at most once: on unsubscribe, session reset or producer termination.
     */
    fun <T> register(
        contract: ChannelContract,
        method: String,
        codec: ChannelCodec<T>,
        listen: (Any?, NativeStreamSink<T>) -> NativeCancellable,
    ) {
        val subscription = Subscription()
        retained.add(
            NativeEventChannel(
                contract.stream(method),
                onListen = { arguments, sink ->
                    subscription.reset()
                    val typed = NativeStreamSink(sink, codec)
                    try {
                        subscription.attach(listen(arguments, typed))
                    } catch (error: Exception) {
                        typed.failure(error)
                    }
                },
                onCancel = { subscription.finish() },
            ),
        )
    }
}

enum class HostThread {
    /** The platform UI thread only (`wrong_thread` otherwise). */
    MAIN,

    /** Any thread. */
    ANY,
}

object HostCall {
    private val counter = AtomicLong(0)
    private val pending = ConcurrentHashMap<Long, AsyncHostCall<*>>()
    private val registered = mutableSetOf<Int>() // main thread only

    private fun packet(id: Long, channel: Int, kind: Int, payload: ByteArray = ByteArray(0)): ByteArray =
        ByteBuffer.allocate(16 + payload.size)
            .order(ByteOrder.LITTLE_ENDIAN)
            .putLong(id)
            .putInt(channel)
            .putInt(kind)
            .put(payload)
            .array()

    private fun request(id: Long, contract: ChannelContract, method: String, arguments: Map<String, Any?>): ByteArray {
        val payload =
            try {
                PluginCodec.encode(mapOf("method" to method, "arguments" to arguments, "hash" to contract.hash))
            } catch (_: Exception) {
                throw NativeChannelException("invalid_request", "Host call arguments exceed codec limits")
            }
        return packet(id, contract.descriptor.id, 1, payload)
    }

    private fun resolve(status: Int, value: Any?): Any? =
        when (status) {
            0 -> value
            2 -> throw CancellationException("The host call was cancelled")
            else -> {
                val fields = value as? Map<*, *>
                throw NativeChannelException(
                    fields?.get("code") as? String ?: "host_error",
                    fields?.get("message") as? String ?: "Host call failed",
                    fields?.get("details"),
                )
            }
        }

    /** Synchronous host call. `HostThread.MAIN` requires the platform UI thread. */
    fun invoke(contract: ChannelContract, method: String, arguments: Map<String, Any?>, thread: HostThread): Any? {
        if (thread == HostThread.MAIN && !onMainThread()) {
            throw NativeChannelException(
                "wrong_thread",
                "${contract.name}.$method must be called on the platform UI thread",
            )
        }
        val reply =
            NativeChannels.hostInvoke(request(counter.incrementAndGet(), contract, method, arguments))
                ?: throw NativeChannelException("missing_host", "No C# host is registered for ${contract.name}")
        if (reply.size < 12) {
            if (reply.size == 1 && (reply[0].toInt() and 255) == 3) {
                throw NativeChannelException("sync_timeout", "The sync host call ${contract.name}.$method timed out")
            }
            throw NativeChannelException("host_post_failed", "The C# host rejected the call")
        }
        val header = ByteBuffer.wrap(reply).order(ByteOrder.LITTLE_ENDIAN)
        header.long
        val status = header.int
        val value =
            try {
                PluginCodec.decode(reply.copyOfRange(12, reply.size))
            } catch (_: Exception) {
                throw NativeChannelException("invalid_reply", "Malformed host reply")
            }
        return resolve(status, value)
    }

    /**
     * Asynchronous host call (`nativeHostPost`, resolved by a kind 4 packet). `callback` runs on
     * the main looper. Cancelling posts kind 2 and completes the callback with
     * `CancellationException`.
     */
    fun <T> invokeAsync(
        contract: ChannelContract,
        method: String,
        arguments: Map<String, Any?>,
        codec: ChannelCodec<T>,
        callback: (Result<T>) -> Unit,
    ): NativeCancellable {
        val id = counter.incrementAndGet()
        val call = AsyncHostCall(id, contract.descriptor.id, method, codec, callback)
        val bytes =
            try {
                request(id, contract, method, arguments)
            } catch (error: NativeChannelException) {
                call.finish(Result.failure(error))
                return NativeCancellable.NONE
            }
        runOnMain {
            ensureChannel(contract)
            call.post(bytes)
        }
        return NativeCancellable { call.cancel() }
    }

    private fun ensureChannel(contract: ChannelContract) {
        val id = contract.descriptor.id
        if (!registered.add(id)) return
        val channel = NativeChannels.channel(contract.descriptor)
        channel.hostReplyHandler = { callId, status, value -> pending.remove(callId)?.complete(status, value) }
        val failAll = {
            pending.values
                .filter { it.channel == id }
                .forEach {
                    it.finish(Result.failure(NativeChannelException("session_reset", "The native session was reset during a host call")))
                }
        }
        channel.onReset = failAll
        channel.onDetach = {
            registered.remove(id)
            failAll()
        }
    }

    private class AsyncHostCall<T>(
        val id: Long,
        val channel: Int,
        private val method: String,
        private val codec: ChannelCodec<T>,
        private val callback: (Result<T>) -> Unit,
    ) {
        private val done = AtomicBoolean(false)
        private val lock = Any()
        private var posted = false

        fun post(bytes: ByteArray) {
            synchronized(lock) {
                if (done.get()) return
                pending[id] = this
                posted = true
                val status = NativeChannels.hostPost(bytes)
                if (status != 0) {
                    posted = false
                    finish(
                        Result.failure(
                            NativeChannelException(
                                if (status == 2) "host_queue_full" else "host_post_failed",
                                "The C# host rejected the call (status $status)",
                            ),
                        ),
                    )
                }
            }
        }

        fun complete(status: Int, value: Any?) {
            finish(runCatching { codec.decode(ChannelReader(HostCall.resolve(status, value), method)) })
        }

        fun cancel() {
            val wasPosted =
                synchronized(lock) {
                    if (done.get()) return
                    posted
                }
            finish(Result.failure(CancellationException("The host call was cancelled")))
            if (wasPosted) NativeChannels.hostPost(packet(id, channel, 2))
        }

        fun finish(result: Result<T>) {
            if (!done.compareAndSet(false, true)) return
            pending.remove(id)
            runOnMain { callback(result) }
        }
    }
}
