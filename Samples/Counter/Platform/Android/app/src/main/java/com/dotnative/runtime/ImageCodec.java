package com.dotnative.runtime;

import android.graphics.Bitmap;
import android.graphics.ImageDecoder;
import java.io.IOException;
import java.nio.ByteBuffer;

/** Turns encoded images into bitmaps in graphics memory, with only the pixels a view can show. */
final class ImageCodec {
    private static final int MAX_SIDE = 16384;
    private static final long MAX_PIXELS = 64_000_000L;

    /** "complete" means the source has no more pixels to give. */
    record Image(Bitmap bitmap, boolean complete) {
        boolean covers(float width, float height) {
            return complete || (bitmap.getWidth() >= width - 1 && bitmap.getHeight() >= height - 1);
        }
    }

    private ImageCodec() {}

    /** Applies the EXIF orientation, also to the requested size. */
    static Image decode(byte[] data, float width, float height) {
        boolean[] complete = {true};
        try {
            ImageDecoder.Source encoded = ImageDecoder.createSource(ByteBuffer.wrap(data));
            Bitmap bitmap = ImageDecoder.decodeBitmap(encoded, (decoder, info, source) -> {
                int sourceWidth = info.getSize().getWidth(), sourceHeight = info.getSize().getHeight();
                rejectOversized(sourceWidth, sourceHeight);
                decoder.setOnPartialImageListener(error -> true);
                // Covers the view in both directions, whichever part of the image it shows.
                float scale = Math.max(width / sourceWidth, height / sourceHeight);
                if (scale >= 1) return;
                complete[0] = false;
                decoder.setTargetSize(scaled(sourceWidth, scale), scaled(sourceHeight, scale));
            });
            return new Image(bitmap, complete[0]);
        } catch (IOException error) {
            throw new IllegalArgumentException("Invalid encoded image", error);
        }
    }

    /** Refuses a decompression bomb before any pixel is allocated. */
    private static void rejectOversized(int width, int height) {
        if (width > MAX_SIDE || height > MAX_SIDE || (long) width * height > MAX_PIXELS)
            throw new IllegalArgumentException("Image dimensions exceed limit");
    }

    private static int scaled(int side, float scale) {
        return Math.max(1, (int) Math.ceil(side * scale));
    }
}
