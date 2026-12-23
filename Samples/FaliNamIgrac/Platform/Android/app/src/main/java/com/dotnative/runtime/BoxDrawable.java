package com.dotnative.runtime;

import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.ColorFilter;
import android.graphics.LinearGradient;
import android.graphics.Matrix;
import android.graphics.Paint;
import android.graphics.PixelFormat;
import android.graphics.PorterDuff;
import android.graphics.PorterDuffXfermode;
import android.graphics.RadialGradient;
import android.graphics.Rect;
import android.graphics.RectF;
import android.graphics.Shader;
import android.graphics.SweepGradient;
import android.graphics.drawable.Drawable;

/** Shadow, color, gradient and image behind the content of one view. Reads its view when it draws. */
final class BoxDrawable extends Drawable {
    private static final int BUTTON = 3;
    private static final int RADIAL = 2, SWEEP = 3;
    private static final int COVER = 1, FILL = 2, ORIGINAL = 3, SCALE_DOWN = 4;
    private static final float MAX_SHADOW_SIDE = 2048;

    private final NativeHost.NodeView node;
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private Bitmap shadow;
    private RectF shadowBounds;

    BoxDrawable(NativeHost.NodeView node) {
        this.node = node;
    }

    /** Most boxes are plain containers that show nothing of their own. A button needs one to ripple. */
    static boolean isNeeded(NativeHost.NodeView node) {
        return node.kind == BUTTON || isVisible(node);
    }

    private static boolean isVisible(NativeHost.NodeView node) {
        boolean decorated = node.gradientKind != 0 || node.backgroundBitmap != null;
        return decorated || visible(node.boxColor) || visible(node.shadowColor);
    }

    void changed() {
        dropShadow();
        invalidateSelf();
    }

    @Override
    protected void onBoundsChange(Rect bounds) {
        dropShadow();
    }

    private void dropShadow() {
        shadow = null;
        shadowBounds = null;
    }

    @Override
    public void draw(Canvas canvas) {
        boolean filled = visible(node.boxColor) || paint.getColorFilter() != null;
        boolean castsShadow = !node.clip && visible(node.shadowColor);
        boolean decorated = node.gradientKind != 0 || node.backgroundBitmap != null;
        if (!filled && !castsShadow && !decorated) return;
        BoxShape shape = shape();
        if (shape.isEmpty()) return;
        if (castsShadow) drawShadow(canvas, shape);
        paint.setStyle(Paint.Style.FILL);
        if (filled) {
            paint.setColor(node.boxColor);
            shape.fill(canvas, paint);
        }
        if (node.gradientKind != 0) drawGradient(canvas, shape);
        if (node.backgroundBitmap != null) drawBackground(canvas, shape);
    }

    private static boolean visible(int color) {
        return Color.alpha(color) != 0;
    }

    private void drawShadow(Canvas canvas, BoxShape shape) {
        if (shadow == null) rasterizeShadow(shape);
        canvas.drawBitmap(shadow, null, shadowBounds, null);
    }

    /** Only the shadow uses a bounded software surface; native controls stay accelerated. */
    private void rasterizeShadow(BoxShape shape) {
        float padding = node.shadowBlur * 3 + Math.max(Math.abs(node.shadowX), Math.abs(node.shadowY)) + 2;
        shadowBounds = new RectF(shape.bounds);
        shadowBounds.inset(-padding, -padding);
        float scale = Math.min(1, MAX_SHADOW_SIDE / Math.max(shadowBounds.width(), shadowBounds.height()));
        int width = Math.max(1, Math.round(shadowBounds.width() * scale));
        int height = Math.max(1, Math.round(shadowBounds.height() * scale));
        shadow = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888);

        Canvas software = new Canvas(shadow);
        software.scale(scale, scale);
        software.translate(-shadowBounds.left, -shadowBounds.top);
        Paint caster = new Paint(Paint.ANTI_ALIAS_FLAG);
        caster.setColor(Color.BLACK);
        caster.setShadowLayer(Math.max(0.001f, node.shadowBlur), node.shadowX, node.shadowY, node.shadowColor);
        shape.fill(software, caster);
        // The box itself may be transparent, so remove what cast the shadow.
        caster.clearShadowLayer();
        caster.setXfermode(new PorterDuffXfermode(PorterDuff.Mode.CLEAR));
        shape.fill(software, caster);
    }

    private void drawGradient(Canvas canvas, BoxShape shape) {
        paint.setColor(Color.WHITE);
        paint.setShader(gradient(shape.bounds));
        shape.fill(canvas, paint);
        paint.setShader(null);
    }

    private Shader gradient(RectF box) {
        float x = box.left + node.gradientSx * box.width(), y = box.top + node.gradientSy * box.height();
        int[] colors = node.gradientColors;
        float[] stops = node.gradientOffsets;
        if (node.gradientKind == RADIAL) {
            float radius = Math.max(0.001f, node.gradientEx * Math.min(box.width(), box.height()));
            return new RadialGradient(x, y, radius, colors, stops, Shader.TileMode.CLAMP);
        }
        if (node.gradientKind == SWEEP) {
            Shader sweep = new SweepGradient(x, y, colors, stops);
            Matrix fromTop = new Matrix();
            fromTop.setRotate(-90, x, y);
            sweep.setLocalMatrix(fromTop);
            return sweep;
        }
        float endX = box.left + node.gradientEx * box.width(), endY = box.top + node.gradientEy * box.height();
        return new LinearGradient(x, y, endX, endY, colors, stops, Shader.TileMode.CLAMP);
    }

    private void drawBackground(Canvas canvas, BoxShape shape) {
        int saved = canvas.save();
        shape.clip(canvas);
        paint.setColor(Color.WHITE);
        paint.setFilterBitmap(true);
        canvas.drawBitmap(node.backgroundBitmap, null, backgroundBounds(shape.bounds), paint);
        canvas.restoreToCount(saved);
    }

    private RectF backgroundBounds(RectF box) {
        if (node.backgroundFit == FILL) return box;
        float width = node.backgroundBitmap.getWidth(), height = node.backgroundBitmap.getHeight();
        float contain = Math.min(box.width() / width, box.height() / height);
        float cover = Math.max(box.width() / width, box.height() / height);
        float scale = switch (node.backgroundFit) {
            case COVER -> cover;
            case ORIGINAL -> 1;
            case SCALE_DOWN -> Math.min(1, contain);
            default -> contain;
        };
        RectF bounds = new RectF(0, 0, width * scale, height * scale);
        bounds.offset(box.centerX() - bounds.centerX(), box.centerY() - bounds.centerY());
        return bounds;
    }

    private BoxShape shape() {
        Rect box = getBounds();
        return node.shape(box.left, box.top, box.right, box.bottom);
    }

    @Override
    public void setAlpha(int alpha) {
        paint.setAlpha(alpha);
    }

    @Override
    public void setColorFilter(ColorFilter filter) {
        paint.setColorFilter(filter);
    }

    @Override
    public int getOpacity() {
        return PixelFormat.TRANSLUCENT;
    }
}
