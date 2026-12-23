package com.dotnative.runtime;

import android.view.View;
import android.view.ViewGroup;
import android.widget.TextView;

/** Finds what the user reads: texts are drawn by their node, while buttons and fields are text views. */
final class ViewText {
    private ViewText() {}

    static String of(View view) {
        if (view instanceof TextView control) return control.getText().toString();
        if (view instanceof NativeHost.NodeView node && node.text != null) return node.text.text();
        return null;
    }

    static View find(View view, String text) {
        if (text.equals(of(view))) return view;
        if (view instanceof ViewGroup group) {
            for (int i = 0; i < group.getChildCount(); i++) {
                View found = find(group.getChildAt(i), text);
                if (found != null) return found;
            }
        }
        return null;
    }
}
