package com.dotnative.runtime;

import android.graphics.Bitmap;
import android.os.SystemClock;
import android.test.InstrumentationTestCase;
import android.view.View;
import java.io.ByteArrayOutputStream;
import java.util.ArrayList;
import java.util.List;
import java.util.Random;
import java.util.function.BooleanSupplier;

/** Which image a view shows while others are being decoded. */
@SuppressWarnings("deprecation")
public final class ImageLoadingTest extends InstrumentationTestCase {
    private final List<Bitmap> displayed = new ArrayList<>();
    private DecodedImages images;
    private View view;

    @Override protected void setUp() throws Exception {
        super.setUp();
        ui(() -> {
            images = new DecodedImages((target, bitmap) -> { if (target == view) displayed.add(bitmap); });
            view = new View(getInstrumentation().getTargetContext());
        });
    }

    @Override protected void tearDown() throws Exception {
        ui(() -> images.close());
        super.tearDown();
    }

    public void testPhotoArrivesAfterTheCallAndFitsTheView() {
        byte[] photo = photo(1200, 900);
        ui(() -> {
            assertTrue(images.show(view, 1, photo, 400, 300));
            assertNull(last());
        });
        await(() -> last() != null);
        assertEquals(400, last().getWidth());
        assertEquals(300, last().getHeight());
    }

    public void testReusedViewNeverShowsTheEarlierPhoto() {
        byte[] first = photo(1200, 900), second = photo(900, 1200);
        ui(() -> {
            images.show(view, 1, first, 400, 300);
            images.show(view, 2, second, 300, 400);
        });
        await(() -> last() != null);
        await(() -> !images.decoding(1));
        for (Bitmap bitmap : displayed) assertTrue(bitmap == null || bitmap.getWidth() == 300);
    }

    public void testRemovedPhotoStaysAway() {
        byte[] photo = photo(1200, 900);
        ui(() -> {
            images.show(view, 1, photo, 400, 300);
            images.show(view, 0, null, 0, 0);
        });
        await(() -> !images.decoding(1));
        assertNull(last());
    }

    public void testSecondViewWaitsForTheSameDecoding() {
        byte[] photo = photo(1200, 900);
        View other = new View(getInstrumentation().getTargetContext());
        ui(() -> {
            assertFalse(images.show(other, 1, null, 400, 300));
            assertTrue(images.show(other, 1, photo, 400, 300));
            assertTrue(images.show(view, 1, null, 400, 300));
        });
        await(() -> last() != null);
    }

    public void testLargerViewKeepsTheSmallerCopyUntilAllPixelsAreThere() {
        byte[] photo = photo(1200, 900);
        ui(() -> images.show(view, 1, photo, 400, 300));
        await(() -> last() != null);
        ui(() -> {
            assertFalse(images.show(view, 1, null, 800, 600));
            assertTrue(images.show(view, 1, photo, 800, 600));
            assertEquals(400, last().getWidth());
        });
        await(() -> last().getWidth() == 1200);
        assertEquals("Only the first call may show nothing", 1, displayed.stream().filter(b -> b == null).count());
    }

    public void testPassedPhotosLeaveTheQueue() {
        int passed = 200;
        byte[][] photos = new byte[passed][];
        for (int i = 0; i < passed; i++) photos[i] = photo(300, 300);
        View deleted = new View(getInstrumentation().getTargetContext());
        ui(() -> {
            for (int i = 0; i < passed; i++) {
                images.show(view, i + 1, photos[i], 300, 300);
                assertTrue("Only the last photo is wanted", images.queued() <= 1);
            }
            images.show(deleted, passed + 1, photo(300, 300), 300, 300);
            images.forget(deleted);
            assertFalse(images.decoding(passed + 1));
        });
        await(() -> last() != null);
        assertEquals("Only the photo in view arrives", 1, displayed.stream().filter(b -> b != null).count());
        // A passed photo is not lost: its bytes are asked for again.
        ui(() -> {
            assertFalse(images.show(view, 100, null, 300, 300));
            assertTrue(images.show(view, 100, photos[99], 300, 300));
        });
        settle(100, 300, 300);
    }

    public void testPhotoStaysInTheQueueWhileAnotherViewWaits() {
        View other = new View(getInstrumentation().getTargetContext());
        byte[] busy = photo(1200, 900), photo = photo(1200, 900);
        ui(() -> {
            // Keep both threads busy, so that the shared photo waits in the queue.
            images.show(new View(getInstrumentation().getTargetContext()), 1, busy, 1200, 900);
            images.show(new View(getInstrumentation().getTargetContext()), 2, busy, 1200, 900);
            images.show(other, 3, photo, 400, 300);
            images.show(view, 3, null, 400, 300);
            images.show(other, 0, null, 0, 0);
            assertTrue(images.decoding(3));
        });
        await(() -> last() != null);
        assertEquals(400, last().getWidth());
    }

    public void testSmallImageIsThereAtOnce() {
        byte[] icon = photo(24, 24);
        ui(() -> {
            images.show(view, 1, icon, 24, 24);
            assertNotNull(last());
        });
    }

    public void testBrokenImageLeavesTheViewEmpty() {
        ui(() -> {
            assertTrue(images.show(view, 1, new byte[100], 24, 24));
            assertTrue(images.show(view, 2, new byte[100_000], 24, 24));
        });
        byte[] photo = photo(1200, 900);
        View other = new View(getInstrumentation().getTargetContext());
        ui(() -> images.show(other, 3, photo, 400, 300));
        settle(3, 400, 300);
        assertNull(last());
    }

    public void testOnlyImagesOnAViewSurviveAnIdleRelease() {
        byte[] icon = photo(24, 24), other = photo(20, 20);
        View passing = new View(getInstrumentation().getTargetContext());
        ui(() -> {
            images.show(view, 1, icon, 24, 24);
            images.show(passing, 2, other, 20, 20);
            images.show(passing, 0, null, 0, 0);
            images.releaseUnused();
            assertTrue("A shown image stays decoded", images.show(passing, 1, null, 24, 24));
            assertFalse("An unused one needs its bytes again", images.show(passing, 2, null, 20, 20));
        });
    }

    private Bitmap last() {
        return displayed.isEmpty() ? null : displayed.get(displayed.size() - 1);
    }

    /** Waits until the image is decoded, and for anything its arrival did. */
    private void settle(long id, float width, float height) {
        View probe = new View(getInstrumentation().getTargetContext());
        await(() -> !images.decoding(id) && images.show(probe, id, null, width, height));
    }

    /** Runs on the UI thread and passes a failed assertion on to the test. */
    private void ui(Runnable work) {
        AssertionError[] failure = {null};
        getInstrumentation().runOnMainSync(() -> {
            try { work.run(); } catch (AssertionError error) { failure[0] = error; }
        });
        if (failure[0] != null) throw failure[0];
    }

    private void await(BooleanSupplier ready) {
        long deadline = SystemClock.uptimeMillis() + 6000;
        boolean[] done = {false};
        while (!done[0] && SystemClock.uptimeMillis() < deadline) {
            ui(() -> done[0] = ready.getAsBoolean());
            SystemClock.sleep(10);
        }
        assertTrue("The image did not arrive", done[0]);
    }

    /** Noise, so that the file is as large as a photo of this size. */
    private static byte[] photo(int width, int height) {
        int[] pixels = new Random(7).ints(width * height).map(color -> color | 0xff000000).toArray();
        ByteArrayOutputStream file = new ByteArrayOutputStream();
        Bitmap.createBitmap(pixels, width, height, Bitmap.Config.ARGB_8888)
            .compress(Bitmap.CompressFormat.JPEG, 80, file);
        return file.toByteArray();
    }
}
