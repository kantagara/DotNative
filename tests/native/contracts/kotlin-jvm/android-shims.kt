// Minimal JVM stand-ins for the four android.* classes the plugin SDK imports, so the
// Kotlin SDK and golden glue can run on a plain JVM. The test thread is the "main looper".
package android.os

import java.util.concurrent.LinkedBlockingQueue

class Looper private constructor() {
    val queue = LinkedBlockingQueue<Runnable>()

    companion object {
        private val main = Looper()

        @Volatile var mainThread: Thread? = null

        @JvmStatic fun getMainLooper(): Looper = main

        @JvmStatic fun myLooper(): Looper? = if (Thread.currentThread() === mainThread) main else null
    }
}

class Handler(private val looper: Looper) {
    fun post(task: Runnable): Boolean {
        looper.queue.add(task)
        return true
    }
}
