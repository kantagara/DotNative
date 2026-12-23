package com.dotnative.runtime;

import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.DashPathEffect;
import android.graphics.Paint;
import android.graphics.Path;

/** The borders of one view. Sides are left, top, right and bottom. */
final class BoxBorder {
    private static final int SOLID = 0, DASHED = 1, DOTTED = 2;

    private final float[] widths;
    private final int[] colors, styles;
    private final Path ring, center;
    private final Path[] sides;

    BoxBorder(BoxShape shape, float[] borderWidths, int[] colors, int[] styles) {
        this.colors = colors;
        this.styles = styles;
        widths = fitted(borderWidths, shape.bounds.width(), shape.bounds.height());
        float left = widths[0], top = widths[1], right = widths[2], bottom = widths[3];
        ring = new Path(shape.path());
        ring.addPath(shape.inset(left, top, right, bottom));
        ring.setFillType(Path.FillType.EVEN_ODD);
        center = shape.inset(left / 2, top / 2, right / 2, bottom / 2);
        sides = sides(shape);
    }

    void draw(Canvas canvas) {
        Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
        if (uniformlySolid()) {
            paint.setColor(colors[0]);
            canvas.drawPath(ring, paint);
            return;
        }
        for (int side = 0; side < sides.length; side++) {
            if (widths[side] > 0 && Color.alpha(colors[side]) != 0) drawSide(canvas, paint, side);
        }
    }

    private boolean uniformlySolid() {
        for (int side = 0; side < sides.length; side++) {
            if (styles[side] != SOLID || colors[side] != colors[0]) return false;
        }
        return true;
    }

    private void drawSide(Canvas canvas, Paint paint, int side) {
        int saved = canvas.save();
        canvas.clipPath(ring);
        canvas.clipPath(sides[side]);
        paint.setColor(colors[side]);
        if (styles[side] == SOLID) {
            paint.setStyle(Paint.Style.FILL);
            paint.setPathEffect(null);
            canvas.drawPaint(paint);
        } else {
            float width = widths[side], dash = styles[side] == DASHED ? 3 * width : 0.001f * width;
            paint.setStyle(Paint.Style.STROKE);
            paint.setStrokeWidth(width);
            paint.setStrokeCap(styles[side] == DOTTED ? Paint.Cap.ROUND : Paint.Cap.BUTT);
            paint.setPathEffect(new DashPathEffect(new float[] {dash, 2 * width}, 0));
            canvas.drawPath(center, paint);
        }
        canvas.restoreToCount(saved);
    }

    private static float[] fitted(float[] borderWidths, float width, float height) {
        float[] fitted = borderWidths.clone();
        for (int axis = 0; axis < 2; axis++) {
            double sum = (double) fitted[axis] + fitted[axis + 2];
            float limit = axis == 0 ? width : height;
            if (sum <= limit || sum <= 0) continue;
            double factor = Math.max(0, limit) / sum;
            fitted[axis] *= factor;
            fitted[axis + 2] *= factor;
        }
        return fitted;
    }

    /**
     * The area each side owns. It extends through the rounded corners into the interior; stopping at
     * the inner border rectangle would cut the curved parts out of the ring.
     */
    private Path[] sides(BoxShape shape) {
        float x = shape.bounds.left, y = shape.bounds.top, w = shape.bounds.width(), h = shape.bounds.height();
        double reach = Math.min(reach(w, widths[0], widths[2]), reach(h, widths[1], widths[3]));
        if (!Double.isFinite(reach)) reach = 1;
        float left = x + (float) (widths[0] * reach), top = y + (float) (widths[1] * reach);
        float right = x + w - (float) (widths[2] * reach), bottom = y + h - (float) (widths[3] * reach);
        return new Path[] {
            polygon(x, y, left, top, left, bottom, x, y + h),
            polygon(x, y, x + w, y, right, top, left, top),
            polygon(x + w, y, x + w, y + h, right, bottom, right, top),
            polygon(x, y + h, left, bottom, right, bottom, x + w, y + h),
        };
    }

    private static double reach(float length, float first, float second) {
        return first + second > 0 ? length / ((double) first + second) : Double.POSITIVE_INFINITY;
    }

    private static Path polygon(float... points) {
        Path path = new Path();
        path.moveTo(points[0], points[1]);
        for (int i = 2; i < points.length; i += 2) path.lineTo(points[i], points[i + 1]);
        path.close();
        return path;
    }
}
