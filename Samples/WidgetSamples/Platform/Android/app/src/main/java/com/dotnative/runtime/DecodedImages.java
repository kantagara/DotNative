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
import java.util.concurrent.ExecutorService;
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
    private record Job(long id, float width, float height) {
        boolean covers(float otherWidth, float otherHeight) {
            return width >= otherWidth - 1 && height >= otherHeight - 1;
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
    private final ExecutorService threads = threads();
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
        Job job = complete ? new Job(id, Float.MAX_VALUE, Float.MAX_VALUE) : new Job(id, width, height);
        await(view, job, known);
        start(job, data);
        return true;
    }

    boolean decoding(long id) {
        return decoding.containsKey(id);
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
        waiting.remove(view);
        shown.put(view, id);
        display.accept(view, bitmap);
    }

    /** Until the image is there the view shows a smaller copy of it, or nothing. */
    private void await(View view, Job job, ImageCodec.Image smaller) {
        Long current = shown.get(view);
        if (smaller != null) present(view, job.id, smaller.bitmap());
        else if (current == null || current != job.id) present(view, NONE, null);
        waiting.put(view, job);
    }

    private void start(Job job, byte[] data) {
        decoding.put(job.id, job);
        if (data.length <= IMMEDIATE_BYTES) {
            finish(job, decodeOrNull(job, data));
            return;
        }
        threads.execute(() -> {
            ImageCodec.Image image = decodeOrNull(job, data);
            ui.post(() -> finish(job, image));
        });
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

    /** A broken image leaves its view empty, as on iOS. */
    private static ImageCodec.Image decodeOrNull(Job job, byte[] data) {
        try {
            return ImageCodec.decode(data, job.width, job.height);
        } catch (IllegalArgumentException error) {
            Log.w("DotNative", "An image could not be decoded", error);
            return null;
        }
    }

    /** The threads end when there is nothing to decode. */
    private static ExecutorService threads() {
        ThreadPoolExecutor threads = new ThreadPoolExecutor(
            THREADS, THREADS, 5, TimeUnit.SECONDS, new LinkedBlockingQueue<>(),
            work -> new Thread(work, "dotnative-images"), new ThreadPoolExecutor.DiscardPolicy());
        threads.allowCoreThreadTimeOut(true);
        return threads;
    }
}
