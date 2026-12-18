package com.dotnative.plugins

import android.app.Activity
import android.os.Looper
import com.dotnative.contractsample.*
import java.util.concurrent.atomic.AtomicBoolean

// Native side of the reference contract (tests/contracts/ReferenceContract.cs): implements the
// generated `SampleApi` and registers it. Behaviour is documented in the contract and exercised
// by tests/native/ContractApp.

private fun formatCoordinate(value: Double, precision: Int?): String =
    if (precision != null && precision >= 0) {
        String.format(java.util.Locale.ROOT, "%." + minOf(precision, 100) + "f", value)
    } else if (value.isFinite() && value == Math.rint(value) && Math.abs(value) < 1e15) {
        value.toLong().toString()
    } else {
        value.toString()
    }

private class ContractSampleImpl : SampleApi {
    @Volatile private var delayCancelled = false

    private fun thread() = if (Looper.myLooper() === Looper.getMainLooper()) "main" else "background"

    override fun add(a: Int, b: Int) = a + b

    override fun reset() {
        delayCancelled = false
    }

    override fun describe(point: Point, shade: Shade, precision: Int?, prefix: String) =
        "$prefix:${formatCoordinate(point.x, precision)}:${formatCoordinate(point.y, precision)}:${shade.raw}:${precision ?: "-"}"

    override fun echoScalars(value: Scalars) = value

    override fun echoNullables(value: Nullables) = value

    override fun echoCollections(value: Collections) = value

    override fun threadName() = thread()

    override fun failSync(code: String): Int =
        throw NativeChannelException(code, "sync failure: $code", "detail")

    override fun callbackSum(a: Int, b: Int) = SampleHost.add(a, b)

    override fun ping(result: NativeResult<Unit>) = result.success(Unit)

    override fun roundTripScalars(value: Scalars, result: NativeResult<Scalars>) = result.success(value)

    override fun roundTripCollections(value: Collections?, result: NativeResult<Collections?>) =
        result.success(value)

    override fun delay(milliseconds: Int, result: NativeResult<Int>) {
        if (milliseconds < 0) {
            result.failure(SampleNotFoundException("A delay cannot be negative."))
            return
        }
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
        result.failure(NativeChannelException(code, message))

    override fun callbackRoundTrip(text: String, result: NativeResult<String>) {
        val handle = SampleHost.decorate(text) { outcome -> outcome.fold({ result.success(it) }, { result.failure(it) }) }
        result.onCancel { handle.cancel() }
    }

    override fun callbackError(code: String, result: NativeResult<String>) {
        SampleHost.fail(code) { outcome ->
            result.success((outcome.exceptionOrNull() as? NativeChannelException)?.code ?: "none")
        }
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
        val stop = AtomicBoolean(false)
        Thread {
            var step = 1
            while (step <= total) {
                if (stop.get()) return@Thread
                sink.success(Progress(step, total, "step $step"))
                step++
                if (intervalMilliseconds > 0) {
                    try {
                        Thread.sleep(intervalMilliseconds.toLong())
                    } catch (_: InterruptedException) {
                        return@Thread
                    }
                }
            }
            if (!stop.get()) sink.endOfStream()
        }.start()
        return NativeCancellable { stop.set(true) }
    }

    override fun failingStream(failAfter: Int, sink: NativeStreamSink<Int>): NativeCancellable {
        for (i in 0 until failAfter) sink.success(i)
        sink.failure(SampleNotFoundException("stream failed after $failAfter"))
        return NativeCancellable {}
    }
}

class ContractSamplePlugin(@Suppress("UNUSED_PARAMETER") activity: Activity) {
    init {
        SampleApiChannel.register(ContractSampleImpl())
    }
}
