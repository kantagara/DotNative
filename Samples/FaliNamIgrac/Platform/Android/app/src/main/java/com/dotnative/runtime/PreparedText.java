package com.dotnative.runtime;

import android.graphics.Canvas;
import android.os.Build;
import android.text.Layout;

/**
 * A text laid out for one width, ready to be drawn. Everything about its size is read when it is
 * made, on the thread that makes it; from then on only the main thread uses the layout.
 */
final class PreparedText {
    /** Layout sizes are rounded to pixels on their way through the core and back. */
    private static final float ROUNDING = 1;

    private final Layout layout;
    private final TextSpec spec;
    private final int width, height;
    /** The longest line. A text that wraps takes all the width it was given. */
    private final float extent;
    /** Whether the available width decided where lines end. */
    private final boolean wrapped, shortened;

    PreparedText(Layout layout, TextSpec spec) {
        this.layout = layout;
        this.spec = spec;
        width = layout.getWidth();
        int lines = layout.getLineCount();
        height = layout.getLineTop(spec.lineLimit() == 0 ? lines : Math.min(lines, spec.lineLimit()));

        boolean wrapped = false, shortened = false;
        for (int line = 0; line < lines; line++) {
            shortened |= layout.getEllipsisCount(line) > 0;
            wrapped |= line + 1 < lines && layout.getText().charAt(layout.getLineEnd(line) - 1) != '\n';
        }
        this.wrapped = wrapped;
        this.shortened = shortened;
        extent = wrapped || shortened ? width : longestLine(layout);
    }

    private static float longestLine(Layout layout) {
        float extent = 0;
        for (int line = 0; line < layout.getLineCount(); line++) extent = Math.max(extent, layout.getLineWidth(line));
        boolean wholeGlyphs = Build.VERSION.SDK_INT >= Build.VERSION_CODES.VANILLA_ICE_CREAM && layout.getUseBoundsForWidth();
        return wholeGlyphs ? Math.max(extent, layout.computeDrawingBoundingBox().width()) : extent;
    }

    /** The width the text takes when it may use up to the given one. */
    int widthWithin(int limit) {
        return wrapped || shortened ? limit : Math.min(limit, (int) Math.ceil(extent));
    }

    int height() {
        return height;
    }

    /** Whether laying the text out within this width would give the same lines. */
    boolean measures(int limit) {
        return spec.keepsLines() || limit == width || (!wrapped && !shortened && extent <= limit);
    }

    /** Whether the text can be shown in this width without laying it out again. */
    boolean fits(int available) {
        if (measures(available) || Math.abs(available - width) <= ROUNDING) return true;
        return !wrapped && !shortened && extent <= available + ROUNDING;
    }

    void draw(Canvas canvas, int available, int availableHeight, int color) {
        int saved = canvas.save();
        boolean overflows = extent > available + ROUNDING || layout.getHeight() > availableHeight;
        if (overflows) canvas.clipRect(0, 0, available, availableHeight);
        canvas.translate(shift(available), Math.max(0, (availableHeight - height) / 2));
        if (layout.getHeight() > height) canvas.clipRect(0, 0, width, height);
        layout.getPaint().setColor(color);
        layout.draw(canvas);
        canvas.restoreToCount(saved);
    }

    /** Moves lines that were aligned within the layout's width to their place in the available one. */
    private float shift(int available) {
        return switch (spec.style().alignment()) {
            case TextSpec.CENTER -> extent <= available ? (available - width) / 2f : startShift(available);
            case TextSpec.RIGHT -> available - width;
            default -> 0;
        };
    }

    private float startShift(int available) {
        boolean rightToLeft = layout.getParagraphDirection(0) == Layout.DIR_RIGHT_TO_LEFT;
        return rightToLeft ? available - layout.getLineRight(0) : -layout.getLineLeft(0);
    }
}
