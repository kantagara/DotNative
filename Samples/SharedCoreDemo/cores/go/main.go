package main

/*
#include <stdlib.h>
#include "../../core/cove.h"
static inline void notify(CoveCallback cb, uintptr_t token) { cb(token); }
*/
import "C"

import (
	"runtime/cgo"
	"strings"
	"sync"
	"time"
	"unicode/utf8"
	"unsafe"
)

func main() {}

// Recover on the goroutine executing the export. Let deferred unlocks and
// snapshot cleanup run first. The void ABI cannot convey a status.
func guard[T any](out *T, fallback T) {
	if recover() != nil {
		*out = fallback
	}
}
func guardVoid() { _ = recover() }

type message struct {
	body string
	mine bool
}
type chat struct {
	name     string
	unread   uint32
	messages []message
}
type store struct {
	sync.Mutex
	stop, done    chan struct{}
	callback      C.CoveCallback
	token         C.uintptr_t
	connection    C.uint32_t
	selected, seq int
	filter        string
	chats         []chat
}

func get(k C.uintptr_t) *store { return cgo.Handle(k).Value().(*store) }
func (s *store) notify() {
	if s.callback != nil {
		C.notify(s.callback, s.token)
	}
}
func (s *store) receive() {
	i := s.seq % len(s.chats)
	c := &s.chats[i]
	c.messages = append(c.messages, message{replies[s.seq%len(replies)], false})
	if i != s.selected && c.unread < ^uint32(0) {
		c.unread++
	}
	s.seq++
	s.notify()
}

func (s *store) run() {
	defer close(s.done)
	defer func() {
		if recover() != nil {
			s.Lock()
			s.connection = C.COVE_OFFLINE
			s.Unlock()
		}
	}()
	timer := time.NewTimer(600 * time.Millisecond)
	defer timer.Stop()
	ticks := 0
	for {
		select {
		case <-s.stop:
			return
		case <-timer.C:
			delay := 6 * time.Second
			func() {
				s.Lock()
				defer s.Unlock()
				switch {
				case s.connection != C.COVE_ONLINE:
					s.connection = C.COVE_ONLINE
					s.notify()
				case ticks == 7:
					ticks = 0
					delay = 4 * time.Second
					s.connection = C.COVE_OFFLINE
					s.notify()
				default:
					ticks++
					s.receive()
				}
			}()
			timer.Reset(delay)
		}
	}
}

//export goStart
func goStart() (result C.uintptr_t) {
	defer guard(&result, 0)
	s := &store{selected: -1, chats: seed(), stop: make(chan struct{}), done: make(chan struct{})}
	key := C.uintptr_t(cgo.NewHandle(s))
	go s.run()
	return key
}

//export goStop
func goStop(k C.uintptr_t) {
	defer guardVoid()
	s := get(k)
	close(s.stop)
	<-s.done
	cgo.Handle(k).Delete()
}

//export goObserve
func goObserve(k C.uintptr_t, cb C.CoveCallback, token C.uintptr_t) {
	defer guardVoid()
	s := get(k)
	s.Lock()
	defer s.Unlock()
	s.callback = cb
	s.token = token
}

//export goConnection
func goConnection(k C.uintptr_t) (result C.uint32_t) {
	defer guard(&result, C.COVE_OFFLINE)
	s := get(k)
	s.Lock()
	defer s.Unlock()
	return s.connection
}

//export goSelect
func goSelect(k C.uintptr_t, id C.int32_t) (result C.int32_t) {
	defer guard(&result, C.COVE_INTERNAL)
	s := get(k)
	s.Lock()
	defer s.Unlock()
	if id < -1 || int(id) >= len(s.chats) {
		return C.COVE_NO_CHAT
	}
	s.selected = int(id)
	if id >= 0 {
		s.chats[id].unread = 0
	}
	s.notify()
	return 0
}

//export goCommand
func goCommand(k C.uintptr_t, t C.CoveText, send C.int) (result C.int32_t) {
	defer guard(&result, C.COVE_INTERNAL)
	if (t.ptr == nil && t.len != 0) || int(t.len) < 0 {
		return C.COVE_INVALID_UTF8
	}
	text := string(unsafe.Slice((*byte)(unsafe.Pointer(t.ptr)), int(t.len)))
	if !utf8.ValidString(text) {
		return C.COVE_INVALID_UTF8
	}
	text = strings.TrimSpace(text)
	s := get(k)
	s.Lock()
	defer s.Unlock()
	if send == 0 {
		s.filter = strings.ToLower(text)
	} else {
		if s.selected < 0 {
			return C.COVE_NO_CHAT
		}
		if s.connection != C.COVE_ONLINE {
			return C.COVE_DISCONNECTED
		}
		if text == "" {
			return C.COVE_EMPTY
		}
		if utf8.RuneCountInString(text) > 280 {
			return C.COVE_LONG
		}
		c := &s.chats[s.selected]
		c.messages = append(c.messages, message{text, true})
	}
	s.notify()
	return 0
}

//export goBurst
func goBurst(k C.uintptr_t, n C.uint32_t) {
	defer guardVoid()
	s := get(k)
	for ; n > 0; n-- {
		func() {
			s.Lock()
			defer s.Unlock()
			s.receive()
		}()
	}
}

//export goProbe
func goProbe(cb C.CoveCallback, n C.uint32_t) {
	defer guardVoid()
	for ; n > 0; n-- {
		C.notify(cb, 0)
	}
}

//export goSnapshot
func goSnapshot(k C.uintptr_t) (result *C.CoveView) {
	defer guard(&result, nil)
	s := get(k)
	s.Lock()
	defer s.Unlock()
	// One C allocation owns the view, aligned arrays and all UTF-8 bytes.
	// The ABI never exposes a Go pointer, even after the store stops.
	var title string
	var lines []message
	total := 0
	if s.selected >= 0 {
		c := s.chats[s.selected]
		title = c.name
		total = len(c.messages)
		lines = c.messages[max(0, total-40):]
	}
	size := len(title) + 1
	for _, c := range s.chats {
		size += len(c.name) + len(c.messages[len(c.messages)-1].body)
	}
	for _, m := range lines {
		size += len(m.body)
	}
	rowOffset := C.sizeof_CoveView
	lineOffset := rowOffset + len(s.chats)*C.sizeof_CoveRow
	textOffset := lineOffset + len(lines)*C.sizeof_CoveLine
	base := C.malloc(C.size_t(textOffset + size))
	defer func() {
		if result == nil {
			C.free(base)
		}
	}()
	v := (*C.CoveView)(base)
	rows := unsafe.Slice((*C.CoveRow)(unsafe.Add(base, rowOffset)), len(s.chats))
	bytes := unsafe.Slice((*byte)(unsafe.Add(base, textOffset)), size)
	span := func(str string) C.CoveText {
		t := C.CoveText{ptr: (*C.uint8_t)(&bytes[0]), len: C.size_t(len(str))}
		bytes = bytes[copy(bytes, str):]
		return t
	}
	*v = C.CoveView{connection: s.connection, selected: C.int32_t(s.selected), title: span(title), rows: &rows[0], total: C.size_t(total), length: C.size_t(len(lines))}
	for i, c := range s.chats {
		if strings.Contains(strings.ToLower(c.name), s.filter) {
			rows[v.count] = C.CoveRow{id: C.int32_t(i), unread: C.uint32_t(c.unread), name: span(c.name), preview: span(c.messages[len(c.messages)-1].body)}
			v.count++
		}
	}
	if len(lines) > 0 {
		v.lines = (*C.CoveLine)(unsafe.Add(base, lineOffset))
		for i, m := range lines {
			line := C.CoveLine{body: span(m.body)}
			if m.mine {
				line.mine = 1
			}
			unsafe.Slice(v.lines, len(lines))[i] = line
		}
	}
	return v
}
