package com.dotnative.runtime;

/** Everything that decides how a text is laid out, apart from the width it gets. */
record TextSpec(String text, float fontSize, Style style, String axes, TextRuns runs, boolean rightToLeft) {
    static final int CENTER = 1, RIGHT = 2, JUSTIFY = 3;
    static final int UNDERLINE = 1, STRIKETHROUGH = 2;
    private static final int KEEP_LINES = 2, CUT_START = 3, CUT_MIDDLE = 4, CUT_END = 5;

    /** Lengths are in layout units. A line height or a line limit of 0 leaves it to the text. */
    record Style(
            String family, int weight, boolean italic, int alignment, int maxLines, int overflow,
            float letterSpacing, float lineHeight, int decoration) {
        static final Style PLAIN = new Style("", 400, false, 0, 0, 0, 0, 0, 0);
    }

    TextSpec {
        if (axes == null) axes = "";
    }

    int lineLimit() {
        return Math.max(0, style.maxLines);
    }

    boolean isSingleLine() {
        return lineLimit() == 1;
    }

    /** Where a text that does not fit loses characters to an ellipsis, or null when it is cut off. */
    android.text.TextUtils.TruncateAt ellipsis() {
        return switch (style.overflow) {
            case CUT_START -> android.text.TextUtils.TruncateAt.START;
            case CUT_MIDDLE -> android.text.TextUtils.TruncateAt.MIDDLE;
            case CUT_END -> android.text.TextUtils.TruncateAt.END;
            default -> null;
        };
    }

    /** Whether lines continue past the available width instead of wrapping. */
    boolean keepsLines() {
        return style.overflow == KEEP_LINES || (isSingleLine() && ellipsis() == null);
    }

    boolean isJustified() {
        return style.alignment == JUSTIFY;
    }
}
