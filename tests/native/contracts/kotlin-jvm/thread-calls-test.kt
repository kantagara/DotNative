// The calls between the main thread and an application with a thread of its own (ThreadCalls.kt).
package com.dotnative.plugins

import android.os.Looper
import java.util.concurrent.CompletableFuture
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

class ThreadCallsTest(private val check: (Boolean, String) -> Unit) {
    private val main = CallThread(Looper.getMainLooper())
    private val app = CallThread(Looper.start())

    fun run() {
        testResultAndThread()
        testNestedCalls()
        testFailure()
        testCallsFromBothSides()
        testFurtherThreads()
    }

    private fun testResultAndThread() {
        check(app.call(main) { app.isCurrent() }, "a call runs on the application's thread")
        check(main.call(app) { main.isCurrent() }, "a call from the thread itself runs in place")
    }

    private fun testNestedCalls() {
        val path = app.call(main) { "app " + main.call(app) { "main " + app.call(main) { "app" } } }
        check(path == "app main app", "a waiting thread serves the other side: $path")
    }

    private fun testFailure() {
        val failure = runCatching { app.call(main) { error("no such row") } }.exceptionOrNull()
        check(failure is IllegalStateException && failure.message == "no such row", "a failure keeps its type")
    }

    private fun testCallsFromBothSides() {
        val fromApp = CompletableFuture<Int>()
        thread { app.call(main) { fromApp.complete((1..ROUNDS).sumOf { main.call(app) { 1 } }) } }
        val fromMain = (1..ROUNDS).sumOf { app.call(main) { 1 } }
        check(fromMain == ROUNDS && serveMainUntil(fromApp) == ROUNDS, "both sides call at the same moment")
    }

    private fun testFurtherThreads() {
        val results = List(8) { CompletableFuture<Int>() }
        for (result in results) thread { result.complete((1..ROUNDS).sumOf { main.call(app) { 1 } }) }
        check(results.all { serveMainUntil(it) == ROUNDS }, "other threads wait for the main thread")
    }

    /** The test thread is the main thread, so it has to run the main looper. */
    private fun <T> serveMainUntil(result: CompletableFuture<T>): T? {
        val end = System.nanoTime() + TimeUnit.SECONDS.toNanos(10)
        while (!result.isDone && System.nanoTime() < end)
            Looper.getMainLooper().queue.poll(1, TimeUnit.MILLISECONDS)?.run()
        return result.getNow(null)
    }

    private companion object {
        const val ROUNDS = 500
    }
}
