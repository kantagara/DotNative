package com.dotnative.runtime;

import android.os.Handler;
import android.os.HandlerThread;
import android.os.Looper;
import android.os.Process;
import android.view.Choreographer;

/**
 * The thread that runs the app: its C# code, the layout and the text measuring. That is the main
 * thread, unless the app asks for a thread of its own with {@code com.dotnative.appThread}.
 *
 * <p>The native runtime stays bound to its thread for the life of the process, so the choice is made
 * once.
 */
final class AppThread {
    private static Handler handler;

    private AppThread() {}

    /** Main thread, before anything else. Later calls change nothing. */
    static void prepare(boolean separate) {
        if (handler != null) return;
        if (!separate) {
            handler = new Handler(Looper.getMainLooper());
            return;
        }
        HandlerThread thread = new HandlerThread("dotnative-app", Process.THREAD_PRIORITY_DISPLAY);
        thread.start();
        handler = new Handler(thread.getLooper());
    }

    static Looper looper() {
        return handler.getLooper();
    }

    static boolean isMain() {
        return looper() == Looper.getMainLooper();
    }

    /** Runs the work at once when the caller is on the app's thread, otherwise after earlier work. */
    static void run(Runnable work) {
        if (Looper.myLooper() == looper()) work.run();
        else handler.post(work);
    }

    static void runLater(Runnable work, long milliseconds) {
        handler.postDelayed(work, milliseconds);
    }

    static void startFrames(Choreographer.FrameCallback callback) {
        run(() -> {
            Choreographer frames = Choreographer.getInstance();
            frames.removeFrameCallback(callback);
            frames.postFrameCallback(callback);
        });
    }

    static void stopFrames(Choreographer.FrameCallback callback) {
        run(() -> Choreographer.getInstance().removeFrameCallback(callback));
    }
}
