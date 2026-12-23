package com.dotnative.runtime;

import android.content.Context;
import android.graphics.text.LineBreaker;
import android.os.Build;
import android.text.Layout;
import android.text.StaticLayout;
import android.text.TextDirectionHeuristics;
import android.text.TextPaint;
import android.util.DisplayMetrics;
import android.util.TypedValue;
import android.widget.TextView;
import androidx.annotation.RequiresApi;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/**
 * Lays texts out and keeps the latest results. A text is measured on the app's thread right before
 * the main thread shows it, which can then draw the same layout instead of making another one.
 */
final class TextLayouts {
    /** The width of a layout whose lines never wrap. TextView uses the same one. */
    static final int UNBOUNDED = 1 << 20;
    private static final int TEXTS = 256, WIDTHS = 3;
    /** Physical sides. The public constants follow the direction of each paragraph instead. */
    private static final Layout.Alignment
            LEFT = Layout.Alignment.valueOf("ALIGN_LEFT"), RIGHT = Layout.Alignment.valueOf("ALIGN_RIGHT");

    private final Context context;
    private final DisplayMetrics metrics;
    /** A plain text view of this device, for the settings that a text gets from the system. */
    private volatile TextView system;
    private final Map<TextSpec, List<PreparedText>> recent =
            new LinkedHashMap<>(TEXTS, 0.75f, true) {
                @Override
                protected boolean removeEldestEntry(Map.Entry<TextSpec, List<PreparedText>> eldest) {
                    return size() > TEXTS;
                }
            };

    TextLayouts(Context context) {
        this.context = context;
        metrics = context.getResources().getDisplayMetrics();
        system = new TextView(context);
    }

    /** The language decides fonts and line breaks. */
    void systemChanged() {
        system = new TextView(context);
        clear();
    }

    /** The width and height in pixels of a text that may use up to the given width. */
    int[] measure(TextSpec spec, int limit) {
        PreparedText text = recent(spec, limit, true);
        if (text == null) text = prepare(spec, limit);
        return new int[] {text.widthWithin(limit), text.height()};
    }

    /** A recent layout that can be shown in this width, or null. */
    PreparedText prepared(TextSpec spec, int width) {
        return recent(spec, width, false);
    }

    PreparedText prepare(TextSpec spec, int width) {
        PreparedText text = layOut(spec, width);
        remember(spec, text);
        return text;
    }

    synchronized void clear() {
        recent.clear();
    }

    private synchronized PreparedText recent(TextSpec spec, int width, boolean toMeasure) {
        List<PreparedText> texts = recent.get(spec);
        if (texts == null) return null;
        for (PreparedText text : texts) {
            if (toMeasure ? text.measures(width) : text.fits(width)) return text;
        }
        return null;
    }

    private synchronized void remember(TextSpec spec, PreparedText text) {
        List<PreparedText> texts = recent.computeIfAbsent(spec, key -> new ArrayList<>(1));
        if (texts.size() == WIDTHS) texts.remove(0);
        texts.add(text);
    }

    private PreparedText layOut(TextSpec spec, int width) {
        TextPaint paint = paint(spec);
        CharSequence text = spec.runs().apply(shown(spec), spec.axes(), metrics.density);
        Layout layout = builder(spec, text, paint, spec.keepsLines() ? UNBOUNDED : width).build();
        return new PreparedText(layout, spec);
    }

    /** A single line shows line breaks as spaces. */
    private static String shown(TextSpec spec) {
        return spec.isSingleLine() ? spec.text().replace('\n', ' ') : spec.text();
    }

    private TextPaint paint(TextSpec spec) {
        TextSpec.Style style = spec.style();
        TextPaint paint = new TextPaint(system.getPaint());
        paint.setTextSize(TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_SP, spec.fontSize(), metrics));
        paint.setTypeface(NativeHost.typeface(style.family(), style.weight(), style.italic()));
        paint.setLetterSpacing(style.letterSpacing() * metrics.density / paint.getTextSize());
        paint.setUnderlineText((style.decoration() & TextSpec.UNDERLINE) != 0);
        paint.setStrikeThruText((style.decoration() & TextSpec.STRIKETHROUGH) != 0);
        if (!spec.axes().isEmpty()) paint.setFontVariationSettings(spec.axes());
        return paint;
    }

    private StaticLayout.Builder builder(TextSpec spec, CharSequence text, TextPaint paint, int width) {
        float lineHeight = spec.style().lineHeight() * metrics.density;
        StaticLayout.Builder builder = StaticLayout.Builder.obtain(text, 0, text.length(), paint, width)
                .setAlignment(alignment(spec.style().alignment()))
                .setTextDirection(spec.rightToLeft()
                        ? TextDirectionHeuristics.FIRSTSTRONG_RTL
                        : TextDirectionHeuristics.FIRSTSTRONG_LTR)
                .setLineSpacing(lineHeight == 0 ? 0 : lineHeight - paint.getFontSpacing(), 1)
                .setIncludePad(false)
                .setUseLineSpacingFromFallbacks(system.isFallbackLineSpacing())
                .setBreakStrategy(system.getBreakStrategy())
                .setHyphenationFrequency(system.getHyphenationFrequency());
        if (spec.isJustified()) builder.setJustificationMode(LineBreaker.JUSTIFICATION_MODE_INTER_WORD);
        if (spec.lineLimit() > 0) builder.setMaxLines(spec.lineLimit());
        if (spec.ellipsis() != null) builder.setEllipsize(spec.ellipsis()).setEllipsizedWidth(width);
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.VANILLA_ICE_CREAM) keepWholeGlyphs(builder);
        return builder;
    }

    /** Newer systems make room for glyphs that reach past their advance, such as slanted letters. */
    @RequiresApi(Build.VERSION_CODES.VANILLA_ICE_CREAM)
    private void keepWholeGlyphs(StaticLayout.Builder builder) {
        builder.setUseBoundsForWidth(system.getUseBoundsForWidth())
                .setShiftDrawingOffsetForStartOverhang(system.getShiftDrawingOffsetForStartOverhang());
    }

    private static Layout.Alignment alignment(int alignment) {
        return switch (alignment) {
            case TextSpec.CENTER -> Layout.Alignment.ALIGN_CENTER;
            case TextSpec.RIGHT -> RIGHT;
            default -> LEFT;
        };
    }
}
