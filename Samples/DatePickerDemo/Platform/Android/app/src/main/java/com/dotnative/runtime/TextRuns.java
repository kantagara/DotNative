package com.dotnative.runtime;

import android.graphics.Typeface;
import android.text.SpannableString;
import android.text.Spanned;
import android.text.TextPaint;
import android.text.style.MetricAffectingSpan;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;

/** The differently styled parts of one text, as the core encodes them. */
final class TextRuns {
    static final TextRuns NONE = new TextRuns(new byte[0]);

    private final byte[] data;
    private final int hash;

    private TextRuns(byte[] data) {
        this.data = data;
        hash = Arrays.hashCode(data);
    }

    static TextRuns of(byte[] data) {
        boolean empty = data == null || data.length < Integer.BYTES || reader(data).getInt() == 0;
        return empty ? NONE : new TextRuns(data);
    }

    CharSequence apply(String text, String axes, float density) {
        if (this == NONE) return text;
        SpannableString styled = new SpannableString(text);
        ByteBuffer in = reader(data);
        int count = in.getInt(), start = 0;
        for (int i = 0; i < count; i++) {
            int end = start + in.getInt();
            styled.setSpan(readRun(in, axes, density), start, end, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
            start = end;
        }
        return styled;
    }

    private static Run readRun(ByteBuffer in, String axes, float density) {
        float size = in.getFloat() * density;
        int color = in.getInt(), weight = in.getInt();
        boolean italic = in.get() != 0;
        int decoration = in.get();
        byte[] family = new byte[in.getInt()];
        in.get(family);
        Typeface face = NativeHost.typeface(new String(family, StandardCharsets.UTF_8), weight, italic);
        return new Run(size, color, face, decoration, axes);
    }

    private static ByteBuffer reader(byte[] data) {
        return ByteBuffer.wrap(data).order(ByteOrder.LITTLE_ENDIAN);
    }

    @Override
    public boolean equals(Object other) {
        return other instanceof TextRuns runs && hash == runs.hash && Arrays.equals(data, runs.data);
    }

    @Override
    public int hashCode() {
        return hash;
    }

    private static final class Run extends MetricAffectingSpan {
        private final float size;
        private final int color, decoration;
        private final Typeface face;
        private final String axes;

        Run(float size, int color, Typeface face, int decoration, String axes) {
            this.size = size;
            this.color = color;
            this.face = face;
            this.decoration = decoration;
            this.axes = axes;
        }

        @Override
        public void updateMeasureState(TextPaint paint) {
            apply(paint);
        }

        @Override
        public void updateDrawState(TextPaint paint) {
            apply(paint);
        }

        private void apply(TextPaint paint) {
            paint.setTextSize(size);
            paint.setTypeface(face);
            if (!axes.isEmpty()) paint.setFontVariationSettings(axes);
            paint.setColor(color);
            paint.setUnderlineText((decoration & TextSpec.UNDERLINE) != 0);
            paint.setStrikeThruText((decoration & TextSpec.STRIKETHROUGH) != 0);
        }
    }
}
