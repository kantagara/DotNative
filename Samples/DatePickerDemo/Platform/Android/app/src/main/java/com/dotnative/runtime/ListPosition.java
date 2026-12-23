package com.dotnative.runtime;

/**
 * Where a virtual list stays when its rows change: the rules of native/core/src/list_anchor.rs, in
 * pixels. docs/protocol.md describes the request (opcode 42).
 */
final class ListPosition {
    /** A target below every row. The list limits it to its end. */
    static final int END = Integer.MAX_VALUE;

    private final float density;
    private boolean requested, jumpToEnd;
    private int jump;
    private float shift, presentedShift, tolerance = -1;

    private boolean jumping, moved, leaving, following;

    ListPosition(float density) {
        this.density = density;
    }

    /** A new jump goes to the requested offset. The same jump again only updates the rules. */
    void request(int nextJump, float nextShift, float nextTolerance, boolean toEnd) {
        if (!requested || nextJump != jump) {
            jumping = true;
            moved = leaving = false;
            presentedShift = nextShift;
        }
        requested = true;
        jump = nextJump;
        shift = nextShift;
        tolerance = nextTolerance;
        jumpToEnd = toEnd;
    }

    /** False for a plain scroll request, which names only an offset. */
    boolean requested() {
        return requested;
    }

    boolean jumping() {
        return jumping;
    }

    boolean following() {
        return following;
    }

    boolean staysAtEnd() {
        return requested && following && tolerance >= 0;
    }

    void scrolled(int distance, boolean byUser) {
        moved = true;
        leaving = byUser && distance < 0;
    }

    void released() {
        leaving = false;
    }

    /**
     * Call after every movement. A drag away from the end is within the tolerance at first;
     * following there would pull the list back from under the finger.
     */
    void track(int distanceToEnd) {
        boolean near = distanceToEnd <= Math.max(1, tolerance) * density;
        following = distanceToEnd <= 1 || (near && !leaving);
    }

    int target(int requestedOffset, int offset, RowLayout before, RowLayout after) {
        if (jumping) return jumpToEnd ? END : requestedOffset;
        if (staysAtEnd()) return END;
        // Rows near a jump target are still being measured. The managed list knows which one was asked for.
        if (!moved) return requestedOffset;
        int held = before.hold(offset, after);
        return held >= 0 ? held : Math.max(0, offset + Math.round((shift - presentedShift) * density));
    }

    void presented() {
        jumping = false;
        presentedShift = shift;
    }

    /** The fields a list adds to an ordinary scroll report. */
    String report() {
        return requested ? ":" + Integer.toUnsignedString(jump) + ":" + presentedShift + ":" + (following ? 1 : 0) : "";
    }
}
