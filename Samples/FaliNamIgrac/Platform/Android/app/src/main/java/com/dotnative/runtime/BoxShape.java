package com.dotnative.runtime;

import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;

/**
 * The rounded box of one view. Plain and evenly rounded boxes are drawn directly; the GPU has to
 * tessellate a path, which takes buffers and render targets for every visible box.
 */
final class BoxShape {
    private static final float UNEVEN = -1;

    final RectF bounds;
    private final float[] radii;
    /** The radius of all four corners, or UNEVEN when only a path can describe the box. */
    private final float radius;
    private Path outer;

    /** Corner radii are clockwise from the top left, in pixels. */
    BoxShape(float[] cornerRadii, RectF bounds) {
        this.bounds = bounds;
        radii = fitted(cornerRadii, bounds.width(), bounds.height());
        boolean even = radii[0] == radii[1] && radii[1] == radii[2] && radii[2] == radii[3];
        radius = even ? radii[0] : UNEVEN;
    }

    boolean fits(int left, int top, int right, int bottom) {
        return bounds.left == left && bounds.top == top && bounds.right == right && bounds.bottom == bottom;
    }

    boolean isEmpty() {
        return bounds.width() <= 0 || bounds.height() <= 0;
    }

    void fill(Canvas canvas, Paint paint) {
        if (isEmpty()) return;
        if (radius == 0) canvas.drawRect(bounds, paint);
        else if (radius > 0) canvas.drawRoundRect(bounds, radius, radius, paint);
        else canvas.drawPath(path(), paint);
    }

    void clip(Canvas canvas) {
        if (radius == 0) canvas.clipRect(bounds);
        else canvas.clipPath(path());
    }

    Path path() {
        if (outer == null) outer = inset(0, 0, 0, 0);
        return outer;
    }

    /** The box without the given sides. Its corners stay concentric with the outer ones. */
    Path inset(float left, float top, float right, float bottom) {
        Path path = new Path();
        RectF inner = new RectF(bounds.left + left, bounds.top + top, bounds.right - right, bounds.bottom - bottom);
        if (inner.width() <= 0 || inner.height() <= 0) return path;
        float[] corners = {
            Math.max(0, radii[0] - left), Math.max(0, radii[0] - top),
            Math.max(0, radii[1] - right), Math.max(0, radii[1] - top),
            Math.max(0, radii[2] - right), Math.max(0, radii[2] - bottom),
            Math.max(0, radii[3] - left), Math.max(0, radii[3] - bottom),
        };
        int[][] sides = {{0, 2}, {6, 4}, {1, 7}, {3, 5}};
        shrink(corners, sides, inner.width(), inner.height());
        path.addRoundRect(inner, corners, Path.Direction.CW);
        return path;
    }

    private static float[] fitted(float[] cornerRadii, float width, float height) {
        float[] fitted = cornerRadii.clone();
        int[][] sides = {{0, 1}, {3, 2}, {0, 3}, {1, 2}};
        shrink(fitted, sides, width, height);
        return fitted;
    }

    /** Scales all radii down together until the two on each side fit. Horizontal sides come first. */
    private static void shrink(float[] radii, int[][] sides, float width, float height) {
        double factor = 1;
        for (int side = 0; side < sides.length; side++) {
            double sum = (double) radii[sides[side][0]] + radii[sides[side][1]];
            if (sum > 0) factor = Math.min(factor, (side < 2 ? width : height) / sum);
        }
        for (int i = 0; i < radii.length; i++) radii[i] *= Math.max(0, factor);
    }
}
