package com.dotnative.runtime;

import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.widget.FrameLayout;
import androidx.core.view.ViewCompat;
import androidx.recyclerview.widget.DiffUtil;
import androidx.recyclerview.widget.LinearLayoutManager;
import androidx.recyclerview.widget.RecyclerView;
import java.util.Arrays;

/** A virtual list. RecyclerView owns cell lifetimes; managed row subtrees remain keyed by node ID. */
final class NativeCollection extends RecyclerView {
    private static final int POOLED_CELLS = 32;

    private final NativeHost.NodeView owner;
    private final LinearLayoutManager manager;
    private final Cells adapter = new Cells();
    private final ListPosition position;
    private final float density = getResources().getDisplayMetrics().density;

    private View[] rows = new View[0];
    private RowLayout layout = RowLayout.EMPTY;
    private boolean applying, contain = true, reportedFollowing;
    /** The offset of a change that RecyclerView has not laid out yet, or -1. */
    private int pendingOffset = -1;
    private int laidOutHeight;

    NativeCollection(NativeHost host, NativeHost.NodeView owner) {
        super(host);
        this.owner = owner;
        position = new ListPosition(density);
        manager = new LinearLayoutManager(host);
        manager.setItemPrefetchEnabled(false);
        setLayoutManager(manager);
        setItemAnimator(null);
        setItemViewCacheSize(0);
        getRecycledViewPool().setMaxRecycledViews(0, POOLED_CELLS);
        adapter.setHasStableIds(true);
        setAdapter(adapter);
        setClipChildren(true);
        setClipToPadding(true);
        addOnScrollListener(new Movement());
    }

    void setContain(boolean value) {
        contain = value;
        if (value) {
            stopNestedScroll(ViewCompat.TYPE_TOUCH);
            stopNestedScroll(ViewCompat.TYPE_NON_TOUCH);
        }
        setNestedScrollingEnabled(!value);
    }

    void requestPosition(int jump, float shift, float tolerance, boolean end) {
        position.request(jump, shift, tolerance, end);
        owner.pendingScroll = position.jumping();
    }

    /** Whether the position rules, and not the offset alone, decide where the list goes. */
    boolean hasPositionRules() {
        return position.requested();
    }

    void update(View[] next, float[] logicalOffsets) {
        RowLayout nextLayout = layoutOf(next, logicalOffsets);
        boolean changed = !Arrays.equals(rows, next) || !Arrays.equals(layout.offsets(), nextLayout.offsets());
        if (!changed && !owner.pendingScroll) return;
        int target = target(nextLayout);
        DiffUtil.DiffResult difference = DiffUtil.calculateDiff(new Difference(rows, layout, next, nextLayout), false);
        applying = true;
        rows = next;
        layout = nextLayout;
        difference.dispatchUpdatesTo(adapter);
        scrollToOffset(Math.min(target, end()));
        owner.pendingScroll = false;
        position.presented();
        position.track(end() - offset());
        requestLayout();
    }

    private RowLayout layoutOf(View[] views, float[] logicalOffsets) {
        int[] ids = new int[views.length];
        for (int i = 0; i < ids.length; i++) ids[i] = nodeId(views[i]);
        int[] offsets = new int[logicalOffsets.length];
        for (int i = 0; i < offsets.length; i++) offsets[i] = Math.round(logicalOffsets[i] * density);
        return new RowLayout(ids, offsets);
    }

    private int target(RowLayout next) {
        if (position.requested()) return position.target(owner.requestedScroll, offset(), layout, next);
        return owner.pendingScroll ? owner.requestedScroll : offset();
    }

    private void scrollToOffset(int target) {
        pendingOffset = target;
        if (rows.length == 0) return;
        int row = layout.rowAt(target);
        manager.scrollToPositionWithOffset(row, layout.offsets()[row] - target);
    }

    private int end() {
        return Math.max(0, layout.contentHeight() - getHeight());
    }

    private int offset() {
        if (pendingOffset >= 0) return pendingOffset;
        int first = manager.findFirstVisibleItemPosition();
        View view = first == NO_POSITION ? null : manager.findViewByPosition(first);
        if (view == null) return 0;
        return Math.max(0, layout.offsets()[Math.min(first, rows.length)] - manager.getDecoratedTop(view));
    }

    @Override
    protected void onLayout(boolean changed, int left, int top, int right, int bottom) {
        if (resizedAtEnd()) scrollToOffset(end());
        laidOutHeight = getHeight();
        super.onLayout(changed, left, top, right, bottom);
        applying = false;
        pendingOffset = -1;
        trackAndReport();
    }

    /** A list at its end stays there when its own height changes, for example above the keyboard. */
    private boolean resizedAtEnd() {
        boolean resized = laidOutHeight != 0 && laidOutHeight != getHeight();
        return resized && !applying && position.staysAtEnd();
    }

    private void trackAndReport() {
        position.track(end() - offset());
        report();
    }

    void report() {
        if (applying || !owner.observeScroll || owner.pendingScroll || getHeight() == 0) return;
        float offset = offset() / density, viewport = getHeight() / density;
        boolean following = position.following();
        if (offset == owner.lastOffset
                && viewport == owner.lastViewport
                && owner.lastScrollRevision == owner.scrollRevision
                && reportedFollowing == following) return;
        owner.lastOffset = offset;
        owner.lastViewport = viewport;
        owner.lastScrollRevision = owner.scrollRevision;
        reportedFollowing = following;
        String revision = Integer.toUnsignedString(owner.scrollRevision);
        NativeHost.emit(owner.nodeId, 10, offset, revision + ":" + viewport + position.report());
    }

    @Override
    public boolean dispatchTouchEvent(MotionEvent event) {
        int action = event.getActionMasked();
        if (action == MotionEvent.ACTION_DOWN && contain) holdTouches(true);
        try {
            return super.dispatchTouchEvent(event);
        } finally {
            if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) holdTouches(false);
        }
    }

    private void holdTouches(boolean held) {
        if (getParent() != null) getParent().requestDisallowInterceptTouchEvent(held);
    }

    private static int nodeId(View row) {
        return ((NativeHost.NodeView) row).nodeId;
    }

    private final class Movement extends OnScrollListener {
        @Override
        public void onScrolled(RecyclerView view, int dx, int dy) {
            // RecyclerView also calls this with 0, 0 after a layout.
            if (dy != 0) position.scrolled(dy, getScrollState() != SCROLL_STATE_IDLE);
            trackAndReport();
        }

        @Override
        public void onScrollStateChanged(RecyclerView view, int state) {
            if (state != SCROLL_STATE_IDLE) return;
            position.released();
            trackAndReport();
        }
    }

    private static final class Difference extends DiffUtil.Callback {
        private final View[] before, after;
        private final RowLayout beforeLayout, afterLayout;

        Difference(View[] before, RowLayout beforeLayout, View[] after, RowLayout afterLayout) {
            this.before = before;
            this.beforeLayout = beforeLayout;
            this.after = after;
            this.afterLayout = afterLayout;
        }

        @Override
        public int getOldListSize() {
            return before.length;
        }

        @Override
        public int getNewListSize() {
            return after.length;
        }

        @Override
        public boolean areItemsTheSame(int old, int now) {
            return beforeLayout.ids()[old] == afterLayout.ids()[now];
        }

        @Override
        public boolean areContentsTheSame(int old, int now) {
            return before[old] == after[now] && beforeLayout.height(old) == afterLayout.height(now);
        }
    }

    private final class Cells extends RecyclerView.Adapter<Cell> {
        @Override
        public int getItemCount() {
            return rows.length;
        }

        @Override
        public long getItemId(int row) {
            return Integer.toUnsignedLong(layout.ids()[row]);
        }

        @Override
        public Cell onCreateViewHolder(ViewGroup parent, int type) {
            return new Cell(new FrameLayout(getContext()));
        }

        @Override
        public void onBindViewHolder(Cell cell, int index) {
            View row = rows[index];
            if (row.getParent() != null) ((ViewGroup) row.getParent()).removeView(row);
            cell.box.removeAllViews();
            cell.box.setLayoutParams(
                    new RecyclerView.LayoutParams(LayoutParams.MATCH_PARENT, Math.max(0, layout.height(index))));
            cell.box.addView(
                    row, new FrameLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT));
        }

        @Override
        public void onViewRecycled(Cell cell) {
            cell.box.removeAllViews();
            super.onViewRecycled(cell);
        }
    }

    private static final class Cell extends RecyclerView.ViewHolder {
        final FrameLayout box;

        Cell(FrameLayout box) {
            super(box);
            this.box = box;
        }
    }
}
