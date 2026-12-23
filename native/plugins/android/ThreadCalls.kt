package com.dotnative.plugins

import android.os.Handler
import android.os.Looper
import java.util.concurrent.ExecutionException
import java.util.concurrent.FutureTask
import java.util.concurrent.LinkedBlockingQueue

/**
 * One side of the calls between the main thread and an application that has a thread of its own.
 *
 * A call waits for its result. While it waits, its thread runs what the other side asks for. So a
 * plugin method can call back into C#, and both sides can call at the same moment, without a deadlock.
 */
internal class CallThread(private val looper: Looper) {
    private val handler = Handler(looper)
    private val requests = LinkedBlockingQueue<Runnable>()

    fun isCurrent(): Boolean = Looper.myLooper() === looper

    /**
     * Runs `work` on this thread and returns its result. `other` is the opposite side: only its own
     * thread serves calls while it waits, any further thread just waits.
     */
    fun <T> call(other: CallThread, work: () -> T): T {
        if (isCurrent()) return work()
        val servesCalls = other.isCurrent()
        val request =
            object : FutureTask<T>(work) {
                override fun done() {
                    if (servesCalls) other.requests.add(WAKE_UP)
                }
            }
        requests.add(request)
        check(handler.post(::runRequests))
        while (servesCalls && !request.isDone) other.requests.take().run()
        try {
            return request.get()
        } catch (error: ExecutionException) {
            throw error.cause ?: error
        }
    }

    /** A request may have run before, while this thread waited for a call of its own. */
    private fun runRequests() {
        while (true) (requests.poll() ?: return).run()
    }

    private companion object {
        val WAKE_UP = Runnable {}
    }
}
