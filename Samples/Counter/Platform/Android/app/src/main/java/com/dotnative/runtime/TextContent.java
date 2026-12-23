package com.dotnative.runtime;

import android.graphics.Canvas;
import android.view.View;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityManager;

/** The text of one node, drawn by the node itself. */
final class TextContent {
    private final TextLayouts layouts;
    private String text = "", axes = "";
    private float fontSize;
    private int color;
    private TextSpec.Style style = TextSpec.Style.PLAIN;
    private TextRuns runs = TextRuns.NONE;
    private boolean rightToLeft;

    /** Both are made again after a change. */
    private TextSpec spec;
    private PreparedText prepared;

    TextContent(TextLayouts layouts) {
        this.layouts = layouts;
    }

    String text() {
        return text;
    }

    /** Returns whether the text itself changed. */
    boolean configure(String value, float fontSize, int color) {
        boolean changed = !text.equals(value);
        text = value;
        this.fontSize = fontSize;
        this.color = color;
        changed();
        return changed;
    }

    void style(TextSpec.Style value) {
        style = value;
        changed();
    }

    void axes(String value) {
        axes = value;
        changed();
    }

    void runs(byte[] data) {
        runs = TextRuns.of(data);
        changed();
    }

    void direction(boolean rightToLeft) {
        this.rightToLeft = rightToLeft;
        changed();
    }

    private void changed() {
        spec = null;
        prepared = null;
    }

    /** Holds on to the layout the text was measured with, while it is still a recent one. */
    void place(int width) {
        if (!text.isEmpty() && !isPreparedFor(width)) prepared = layouts.prepared(spec(), width);
    }

    void draw(Canvas canvas, int width, int height) {
        if (text.isEmpty()) return;
        place(width);
        if (prepared == null) prepared = layouts.prepare(spec(), width);
        prepared.draw(canvas, width, height, color);
    }

    private boolean isPreparedFor(int width) {
        return prepared != null && prepared.fits(width);
    }

    private TextSpec spec() {
        if (spec == null) spec = new TextSpec(text, fontSize, style, axes, runs, rightToLeft);
        return spec;
    }

    /** Tells assistive technology that the text of a view on screen changed, as a text view does. */
    static void announceChange(View view) {
        AccessibilityManager manager = view.getContext().getSystemService(AccessibilityManager.class);
        if (manager == null || !manager.isEnabled() || !view.isAttachedToWindow()) return;
        AccessibilityEvent event = AccessibilityEvent.obtain(AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED);
        event.setContentChangeTypes(AccessibilityEvent.CONTENT_CHANGE_TYPE_TEXT);
        view.sendAccessibilityEventUnchecked(event);
    }
}
