// Minimal JVM stand-ins for the four android.* classes the plugin SDK imports, so the
// Kotlin SDK and golden glue can run on a plain JVM. The test thread is the "main looper".
package android.os

import java.util.concurrent.LinkedBlockingQueue

class Looper {
    val queue = LinkedBlockingQueue<Runnable>()

    companion object {
        private val main = Looper()

        @Volatile var mainThread: Thread? = null

        @JvmStatic fun getMainLooper(): Looper = main

        private val current = ThreadLocal<Looper>()

        @JvmStatic
        fun myLooper(): Looper? = if (Thread.currentThread() === mainThread) main else current.get()

        /** A thread with a looper of its own, like `HandlerThread`. */
        fun start(): Looper {
            val looper = Looper()
            val thread = Thread {
                current.set(looper)
                while (true) looper.queue.take().run()
            }
            thread.isDaemon = true
            thread.start()
            return looper
        }
    }
}

class Handler(private val looper: Looper) {
    fun post(task: Runnable): Boolean {
        looper.queue.add(task)
        return true
    }
}
