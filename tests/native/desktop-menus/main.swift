import AppKit

@_silgen_name("menu_command")
func command() -> Int64

// A headless CI session may never grant key status. Supply just that
// lookup while using an actual window, first responder and undo manager.
final class MenuTestApplication: NSApplication {
  weak var testKey: NSWindow?
  override var keyWindow: NSWindow? { testKey ?? super.keyWindow }
}

MainActor.assumeIsolated {
  // Plugin-free hosts may register before AppKit or its first window exists.
  DesktopMenuHost.register()
  let app = MenuTestApplication.shared as! MenuTestApplication
  app.mainMenu = NSMenu()
  let window = NSWindow(contentRect: NSMakeRect(0, 0, 680, 460), styleMask: [.titled, .resizable, .closable],
                        backing: .buffered, defer: false)
  let configure = NativeChannels.channel("dotnative.desktop-window").handlers["configure"]!
  for size: Int64 in [400, 220, 0] {
    configure(.map([
      "title": .string("Édit ✔ " + String(size)), "minimumWidth": .integer(size),
      "minimumHeight": .integer(size / 2)
    ]), PluginReply(UInt64(100 + size)))
    precondition(window.title == "Édit ✔ " + String(size))
    precondition(window.contentMinSize == NSSize(width: CGFloat(size), height: CGFloat(size / 2)))
  }
  print("PASS AppKit primary window title and minimum size")
  let handlers = NativeChannels.channel("dotnative.desktop-menu").handlers
  handlers["install"]!(.list([.map([
    "id": .integer(7), "group": .string("View"), "label": .string("Status"),
    "enabled": .bool(true), "checked": .bool(false)
  ])]), PluginReply(1))
  let menu = app.mainMenu!.items.first(where: { $0.title == "View" })!.submenu!
  let status = menu.items[0]
  precondition(status.state == .off && status.isEnabled)
  handlers["next"]!(.null, PluginReply(2))
  menu.performActionForItem(at: 0)
  precondition(command() == 7 && status.state == .off)

  // AppKit runs a nested event loop while tracking a popup.
  var toggled = false
  let timer = Timer(timeInterval: 0.2, repeats: false) { _ in
    MainActor.assumeIsolated {
      for flag in [true, false] {
        handlers["update"]!(.list([.map([
          "id": .integer(7), "enabled": .bool(!flag), "checked": .bool(flag)
        ])]), PluginReply(3))
        precondition(status === menu.items[0] && status.state == (flag ? .on : .off))
        precondition(status.isEnabled == !flag)
      }
      toggled = true
      menu.cancelTracking()
    }
  }
  RunLoop.main.add(timer, forMode: .eventTracking)
  _ = menu.popUp(positioning: nil, at: NSPoint(x: 120, y: 120), in: nil)
  precondition(toggled)
  let anchor = NSButton(frame: NSRect(x: 0, y: 0, width: 100, height: 32))
  window.contentView!.addSubview(anchor)
  precondition(window.makeFirstResponder(anchor))
  for select in [true, false] {
    let observer = NotificationCenter.default.addObserver(
      forName: NSMenu.didBeginTrackingNotification, object: nil, queue: nil
    ) { event in
      nonisolated(unsafe) let tracked = event.object as? NSMenu
      let close = Timer(timeInterval: 0.15, repeats: false) { _ in
        MainActor.assumeIsolated {
          guard let popup = tracked else { return }
          precondition(popup.items.count == 2 && !popup.items[0].isEnabled)
          precondition(popup.items[1].state == .on && popup.items[1].title == "Pin ✔")
          if select { popup.performActionForItem(at: 1) }
          popup.cancelTracking()
        }
      }
      RunLoop.main.add(close, forMode: .eventTracking)
    }
    handlers["popup"]!(.list([
      .map(["label": .string("Disabled"), "enabled": .bool(false)]),
      .map(["label": .string("Pin ✔"), "enabled": .bool(true), "checked": .bool(true)])
    ]), PluginReply(20))
    NotificationCenter.default.removeObserver(observer)
    precondition(command() == (select ? 2 : 0))
    precondition(window.firstResponder === anchor)
    precondition(status === menu.items[0])
  }
  anchor.removeFromSuperview()
  print("PASS AppKit context command, dismissal and focus return")
  handlers["clear"]!(.null, PluginReply(4))
  precondition(!app.mainMenu!.items.contains(where: { $0.title == "View" }))
  print("PASS AppKit command, checked and enabled deltas during menu tracking, clear")
  do {
    func shortcut(_ id: Int64, _ key: String, _ control: Bool) -> PluginValue {
      .map(["id": .integer(id), "group": .string("Navigate"), "label": .string("Item \(id)"),
            "key": .string(key), "control": .bool(control), "enabled": .bool(true)])
    }
    handlers["install"]!(.list([shortcut(10, "\u{1b}", false), shortcut(11, "\t", true)]), PluginReply(40))
    let navigation = app.mainMenu!.item(withTitle: "Navigate")!.submenu!
    func key(_ text: String, _ code: UInt16, _ flags: NSEvent.ModifierFlags = []) -> Bool {
      let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags,
          timestamp: 0, windowNumber: window.windowNumber, context: nil, characters: text,
          charactersIgnoringModifiers: text, isARepeat: false, keyCode: code)!
      return navigation.performKeyEquivalent(with: event)
    }
    precondition(!key("\t", 48))
    handlers["next"]!(.null, PluginReply(41))
    precondition(key("\u{1b}", 53) && command() == 10)
    handlers["next"]!(.null, PluginReply(42))
    precondition(key("\t", 48, .control) && command() == 11)
    handlers["clear"]!(.null, PluginReply(43))
    print("PASS AppKit Escape, Ctrl+Tab and reserved plain Tab")
  }
  do {
    let text = NSTextView(frame: window.contentView!.bounds)
    text.allowsUndo = true
    text.isRichText = false
    window.contentView!.addSubview(text)
    app.testKey = window
    window.orderFront(nil)
    precondition(window.makeFirstResponder(text))
    RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.1))
    let rows: [PluginValue] = ["undo", "redo"].enumerated().map { index, role in
      .map(["id": .integer(Int64(30 + index)), "group": .string("Edit"),
            "label": .string(role), "role": .string(role), "enabled": .bool(false)])
    }
    handlers["install"]!(.list(rows), PluginReply(50))
    let edit = app.mainMenu!.item(withTitle: "Edit")!.submenu!
    text.insertText("abc", replacementRange: NSRange(location: 0, length: 0))
    text.breakUndoCoalescing()
    RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.1))
    edit.update()
    precondition(edit.items[0].isEnabled && !edit.items[1].isEnabled)
    edit.performActionForItem(at: 0)
    precondition(text.string.isEmpty)
    edit.update()
    precondition(!edit.items[0].isEnabled && edit.items[1].isEnabled)
    edit.performActionForItem(at: 1)
    precondition(text.string == "abc")
    app.testKey = nil
    text.removeFromSuperview()
    handlers["clear"]!(.null, PluginReply(51))
    print("PASS AppKit native undo and redo with disabled document history")
  }
  let settings = NativeChannels.channel("dotnative.desktop-window").handlers
  window.isReleasedWhenClosed = false
  window.orderFront(nil)
  for id: UInt64 in [70, 71] {
    settings["nextClose"]!(.null, PluginReply(id))
    window.performClose(nil)
    window.performClose(nil)
    precondition(window.isVisible)
  }
  settings["allowClose"]!(.null, PluginReply(72))
  RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.1))
  precondition(!window.isVisible)
  print("PASS AppKit close veto, repeated request and approval")
}
