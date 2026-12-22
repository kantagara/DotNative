package main

import "testing"

func TestPanicAtBoundary(t *testing.T) {
	// A zero cgo handle triggers a panic in get before native state is read.
	if goSelect(0, 1) != 6 || goSnapshot(0) != nil || goConnection(0) != 2 {
		t.Fatal("expected internal error, nil snapshot and offline")
	}
	goObserve(0, nil, 0)
	goBurst(0, 1)
	goStop(0)
}
