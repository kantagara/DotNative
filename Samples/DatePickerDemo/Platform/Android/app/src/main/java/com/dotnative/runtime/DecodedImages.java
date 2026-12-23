package com.dotnative.runtime;

import android.graphics.Bitmap;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;
import android.util.LruCache;
import android.view.View;
import java.util.HashMap;
import java.util.Map;
import java.util.WeakHashMap;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;
import java.util.function.BiConsumer;

/**
 * Gives views their images, by the core's payload id. Decoding a photo takes longer than a frame, so
 * it happens on other threads and the view is empty until then. UI thread only, except the decoding.
 */
final class DecodedImages {
    private static final long NONE = 0;
    private static final int CACHE_BYTES = 32 * 1024 * 1024;
    /** Icons and avatars this small decode at once, so they never appear a frame late. */
    private static final int IMMEDIATE_BYTES = 16 * 1024;
    private static final int THREADS = 2;

    /** An image being decoded for a view of this size. */
    private final class Job implements Runnable {
        final long id;
        final float width, height;
        private final byte[] data;

        Job(long id, byte[] data, float width, float height) {
            this.id = id;
            this.data = data;
            this.width = width;
            this.height = height;
        }

        boolean covers(float otherWidth, float otherHeight) {
            return width >= otherWidth - 1 && height >= otherHeight - 1;
        }

        @Override
        public void run() {
            ImageCodec.Image image = decode();
            ui.post(() -> finish(this, image));
        }

        /** Null for a broken image, which leaves its view empty as on iOS. */
        ImageCodec.Image decode() {
            try {
                return ImageCodec.decode(data, width, height);
            } catch (IllegalArgumentException error) {
                Log.w("DotNative", "An image could not be decoded", error);
                return null;
            }
        }
    }

    private final LruCache<Long, ImageCodec.Image> cache = new LruCache<>(CACHE_BYTES) {
        @Override
        protected int sizeOf(Long id, ImageCodec.Image image) {
            return image.bitmap().getAllocationByteCount();
        }
    };
    private final Map<Long, Job> decoding = new HashMap<>();
    /** The job each view waits for. A later request replaces it, so a reused row never gets an old image. */
    private final Map<View, Job> waiting = new HashMap<>();
    private final Map<View, Long> shown = new WeakHashMap<>();
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final ThreadPoolExecutor threads = threads();
    private final BiConsumer<View, Bitmap> display;

    /** "display" puts a bitmap into a view, or removes it when the bitmap is null. */
    DecodedImages(BiConsumer<View, Bitmap> display) {
        this.display = display;
    }

    /**
     * Shows an image in a view of the given size in pixels, now or as soon as it is decoded. Returns
     * false when the bytes are needed for that and "data" is null. Id 0 removes the image.
     */
    boolean show(View view, long id, byte[] data, float width, float height) {
        if (id == NONE) {
            present(view, NONE, null);
            return true;
        }
        ImageCodec.Image known = cache.get(id);
        if (known != null && known.covers(width, height)) {
            present(view, id, known.bitmap());
            return true;
        }
        Job running = decoding.get(id);
        if (running != null && running.covers(width, height)) {
            await(view, running, known);
            return true;
        }
        if (data == null) return false;
        // A view that outgrew its image gets every pixel, so an animated size decodes at most twice.
        boolean complete = known != null || running != null;
        Job job = complete
            ? new Job(id, data, Float.MAX_VALUE, Float.MAX_VALUE)
            : new Job(id, data, width, height);
        await(view, job, known);
        start(job);
        return true;
    }

    boolean decoding(long id) {
        return decoding.containsKey(id);
    }

    /** The number of images whose bytes wait for a free thread. */
    int queued() {
        return threads.getQueue().size();
    }

    /** The view was deleted. */
    void forget(View view) {
        stopWaiting(view);
        shown.remove(view);
    }

    /** Views keep the images they show; the others are decoded again when they return. */
    void clear() {
        cache.evictAll();
    }

    /** Drops the images that no view shows, for a UI that is idle. */
    void releaseUnused() {
        cache.snapshot().keySet().stream()
            .filter(id -> !shown.containsValue(id))
            .forEach(cache::remove);
    }

    /** Nothing is shown after this. */
    void close() {
        threads.shutdownNow();
        waiting.clear();
        clear();
    }

    private void present(View view, long id, Bitmap bitmap) {
        stopWaiting(view);
        put(view, id, bitmap);
    }

    private void put(View view, long id, Bitmap bitmap) {
        shown.put(view, id);
        display.accept(view, bitmap);
    }

    private void stopWaiting(View view) {
        Job job = waiting.remove(view);
        if (job != null) dropIfUnwanted(job);
    }

    /**
     * Takes a job that no view waits for out of the queue, with the bytes it holds. Otherwise a fast
     * scroll through many photos would keep all of them in memory. A running job ends normally.
     */
    private void dropIfUnwanted(Job job) {
        if (!waiting.containsValue(job) && threads.remove(job)) decoding.remove(job.id, job);
    }

    /** Until the image is there the view shows a smaller copy of it, or nothing. */
    private void await(View view, Job job, ImageCodec.Image smaller) {
        Job previous = waiting.put(view, job);
        if (previous != null) dropIfUnwanted(previous);
        Long current = shown.get(view);
        if (smaller != null) put(view, job.id, smaller.bitmap());
        else if (current == null || current != job.id) put(view, NONE, null);
    }

    private void start(Job job) {
        decoding.put(job.id, job);
        if (job.data.length <= IMMEDIATE_BYTES) finish(job, job.decode());
        else threads.execute(job);
    }

    private void finish(Job job, ImageCodec.Image image) {
        decoding.remove(job.id, job);
        if (image != null) keep(job, image);
        for (View view : waitingFor(job)) {
            if (image != null) present(view, job.id, image.bitmap());
            else waiting.remove(view);
        }
    }

    private View[] waitingFor(Job job) {
        return waiting.entrySet().stream()
            .filter(entry -> entry.getValue() == job)
            .map(Map.Entry::getKey)
            .toArray(View[]::new);
    }

    private void keep(Job job, ImageCodec.Image image) {
        ImageCodec.Image known = cache.get(job.id);
        // A job for a smaller view may end after the one that replaced it.
        if (known == null || !known.complete()) cache.put(job.id, image);
    }

    /** The threads end when there is nothing to decode. */
    private static ThreadPoolExecutor threads() {
        ThreadPoolExecutor threads = new ThreadPoolExecutor(
            THREADS, THREADS, 5, TimeUnit.SECONDS, new LinkedBlockingQueue<>(),
            work -> new Thread(work, "dotnative-images"), new ThreadPoolExecutor.DiscardPolicy());
        threads.allowCoreThreadTimeOut(true);
        return threads;
    }
}
