package com.dotnative.runtime;

import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.test.ActivityInstrumentationTestCase2;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.View;
import android.view.accessibility.AccessibilityNodeInfo;
import android.widget.TextView;

/** Texts are laid out once, reused while they fit, and look like the system's own text view. */
@SuppressWarnings("deprecation")
public final class TextLayoutsTest extends ActivityInstrumentationTestCase2<NativeHost> {
    private static final int LEFT = 0, WRAP = 0, END = 5;
    private static final int WIDTH = 400, HEIGHT = 500;
    private static final float FONT = 16;
    private static final String LONG = "The quick brown fox jumps over the lazy dog near the old river bank";
    private static final String HEBREW = "שלום עולם, זה טקסט ארוך שנשבר לכמה שורות";

    private NativeHost host;
    private TextLayouts layouts;

    public TextLayoutsTest() {
        super(NativeHost.class);
    }

    @Override protected void setUp() throws Exception {
        super.setUp();
        host = getActivity();
        getInstrumentation().runOnMainSync(() -> layouts = new TextLayouts(host));
    }

    public void testMeasuredTextIsShownWithTheSameLayout() {
        TextSpec spec = spec("hello", LEFT, 0, WRAP, false);
        int width = layouts.measure(spec, WIDTH)[0];
        assertTrue(width < WIDTH);

        PreparedText shown = layouts.prepared(spec, width);
        assertNotNull(shown);
        assertSame(shown, layouts.prepared(spec, WIDTH));
    }

    public void testWrappedTextIsLaidOutAgainForAnotherWidth() {
        TextSpec spec = spec(LONG, LEFT, 0, WRAP, false);
        int wide = layouts.measure(spec, WIDTH)[1];
        assertNull(layouts.prepared(spec, WIDTH / 2));
        assertTrue(layouts.measure(spec, WIDTH / 2)[1] > wide);
    }

    public void testAnotherLanguageForgetsOldLayouts() {
        TextSpec spec = spec("hello", LEFT, 0, WRAP, false);
        layouts.measure(spec, WIDTH);
        getInstrumentation().runOnMainSync(layouts::systemChanged);
        assertNull(layouts.prepared(spec, WIDTH));
    }

    public void testOnlyRecentTextsAreKept() {
        TextSpec first = spec("first", LEFT, 0, WRAP, false), last = spec("text 999", LEFT, 0, WRAP, false);
        layouts.measure(first, WIDTH);
        for (int i = 0; i < 1000; i++) layouts.measure(spec("text " + i, LEFT, 0, WRAP, false), WIDTH);
        assertNull(layouts.prepared(first, WIDTH));
        assertNotNull(layouts.prepared(last, WIDTH));
    }

    public void testEveryAlignmentLooksLikeATextView() {
        for (int alignment : new int[] {LEFT, TextSpec.CENTER, TextSpec.RIGHT, TextSpec.JUSTIFY}) {
            assertLooksLikeATextView(spec("Short", alignment, 0, WRAP, false));
            assertLooksLikeATextView(spec(LONG, alignment, 0, WRAP, false));
        }
    }

    public void testRightToLeftLooksLikeATextView() {
        for (int alignment : new int[] {LEFT, TextSpec.CENTER, TextSpec.RIGHT}) {
            assertLooksLikeATextView(spec(HEBREW, alignment, 0, WRAP, true));
            assertLooksLikeATextView(spec("Latin in a right-to-left app", alignment, 0, WRAP, true));
        }
    }

    public void testShortenedTextLooksLikeATextView() {
        assertLooksLikeATextView(spec(LONG, LEFT, 1, END, false));
        assertLooksLikeATextView(spec(LONG, LEFT, 2, END, false));
        assertLooksLikeATextView(spec(HEBREW, LEFT, 1, END, true));
    }

    public void testSpacesAndSlantedLettersLookLikeATextView() {
        assertLooksLikeATextView(spec("Ends with spaces  ", LEFT, 0, WRAP, false));
        for (String text : new String[] {"fjord of", LONG}) {
            TextSpec.Style slanted = new TextSpec.Style("serif", 700, true, TextSpec.CENTER, 0, WRAP, 0, 0, 0);
            assertLooksLikeATextView(new TextSpec(text, FONT, slanted, "", TextRuns.NONE, false));
        }
    }

    public void testScreenReaderReadsTheNode() {
        getInstrumentation().runOnMainSync(() -> {
            NativeHost.NodeView node = (NativeHost.NodeView) host.create(0, 2);
            host.configure(node, "Good morning", Color.TRANSPARENT, 0, 0, 0, 0, Color.BLACK, 0, FONT);
            AccessibilityNodeInfo info = node.createAccessibilityNodeInfo();
            assertEquals("Good morning", String.valueOf(info.getText()));
            assertEquals(View.IMPORTANT_FOR_ACCESSIBILITY_YES, node.getImportantForAccessibility());
        });
    }

    private void assertLooksLikeATextView(TextSpec spec) {
        Bitmap[] images = new Bitmap[2];
        int[][] sizes = new int[2][];
        getInstrumentation().runOnMainSync(() -> {
            TextView view = textView(spec);
            view.measure(
                    View.MeasureSpec.makeMeasureSpec(WIDTH, View.MeasureSpec.AT_MOST),
                    View.MeasureSpec.makeMeasureSpec(0, View.MeasureSpec.UNSPECIFIED));
            sizes[0] = new int[] {view.getMeasuredWidth(), view.getMeasuredHeight()};
            view.measure(
                    View.MeasureSpec.makeMeasureSpec(WIDTH, View.MeasureSpec.EXACTLY),
                    View.MeasureSpec.makeMeasureSpec(HEIGHT, View.MeasureSpec.EXACTLY));
            view.layout(0, 0, WIDTH, HEIGHT);
            images[0] = image(view::draw);

            sizes[1] = layouts.measure(spec, WIDTH);
            PreparedText prepared = layouts.prepared(spec, WIDTH);
            images[1] = image(canvas -> prepared.draw(canvas, WIDTH, HEIGHT, Color.BLACK));
        });
        assertEquals("Width of " + spec, sizes[0][0], sizes[1][0]);
        assertEquals("Height of " + spec, sizes[0][1], sizes[1][1]);
        assertEquals("Different pixels in " + spec, 0, differentPixels(images[0], images[1]));
    }

    private TextView textView(TextSpec spec) {
        TextSpec.Style style = spec.style();
        TextView view = new TextView(host);
        view.setIncludeFontPadding(false);
        view.setTextSize(spec.fontSize());
        view.setTypeface(NativeHost.typeface(style.family(), style.weight(), style.italic()));
        view.setTextColor(Color.BLACK);
        view.setLayoutDirection(spec.rightToLeft() ? View.LAYOUT_DIRECTION_RTL : View.LAYOUT_DIRECTION_LTR);
        view.setGravity(Gravity.CENTER_VERTICAL | switch (style.alignment()) {
            case TextSpec.CENTER -> Gravity.CENTER_HORIZONTAL;
            case TextSpec.RIGHT -> Gravity.RIGHT;
            default -> Gravity.LEFT;
        });
        if (spec.isJustified()) view.setJustificationMode(android.text.Layout.JUSTIFICATION_MODE_INTER_WORD);
        if (spec.isSingleLine()) view.setSingleLine(true);
        else if (spec.lineLimit() > 0) view.setMaxLines(spec.lineLimit());
        if (spec.ellipsis() != null) view.setEllipsize(TextUtils.TruncateAt.END);
        view.setText(spec.text());
        return view;
    }

    private static TextSpec spec(String text, int alignment, int maxLines, int overflow, boolean rightToLeft) {
        TextSpec.Style style = new TextSpec.Style("", 400, false, alignment, maxLines, overflow, 0, 0, 0);
        return new TextSpec(text, FONT, style, "", TextRuns.NONE, rightToLeft);
    }

    private static Bitmap image(java.util.function.Consumer<Canvas> drawing) {
        Bitmap image = Bitmap.createBitmap(WIDTH, HEIGHT, Bitmap.Config.ARGB_8888);
        drawing.accept(new Canvas(image));
        return image;
    }

    /** Pixels whose opacity differs visibly. Lines can start at a fraction of a pixel. */
    private static int differentPixels(Bitmap expected, Bitmap actual) {
        int different = 0;
        for (int y = 0; y < HEIGHT; y++)
            for (int x = 0; x < WIDTH; x++)
                if (Math.abs(Color.alpha(expected.getPixel(x, y)) - Color.alpha(actual.getPixel(x, y))) > 64) different++;
        return different;
    }
}
