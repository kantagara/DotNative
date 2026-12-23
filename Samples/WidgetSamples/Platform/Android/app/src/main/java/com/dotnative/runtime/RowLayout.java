package com.dotnative.runtime;

import android.util.SparseIntArray;

/**
 * The realized rows of a virtual list, top to bottom, in pixels. The first and last entries are the
 * spacers for the rows outside the window. Row i lies between offsets[i] and offsets[i + 1].
 */
record RowLayout(int[] ids, int[] offsets) {
    static final RowLayout EMPTY = new RowLayout(new int[0], new int[] {0});

    int count() {
        return ids.length;
    }

    int height(int row) {
        return offsets[row + 1] - offsets[row];
    }

    int contentHeight() {
        return offsets[ids.length];
    }

    /** The last row that starts at or above an offset. */
    int rowAt(int offset) {
        int row = 0;
        while (row + 1 < ids.length && offsets[row + 1] <= offset) row++;
        return row;
    }

    /** The offset in "next" that keeps the first visible surviving row in place, or -1. */
    int hold(int offset, RowLayout next) {
        boolean aboveWindow = ids.length < 3 || offset < offsets[1];
        if (aboveWindow) return -1;
        SparseIntArray places = next.places();
        for (int row = 1; row < ids.length - 1; row++) {
            if (offsets[row + 1] <= offset) continue;
            int place = places.get(ids[row], -1);
            if (place >= 0) return next.offsets[place] + Math.min(offset - offsets[row], next.height(place));
        }
        return -1;
    }

    private SparseIntArray places() {
        SparseIntArray places = new SparseIntArray(ids.length);
        for (int row = 0; row < ids.length; row++) places.put(ids[row], row);
        return places;
    }
}
