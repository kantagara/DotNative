import AppKit

@MainActor final class DesktopMenuHost: NSObject, NSWindowDelegate {
  private var closeReply: PluginReply?
  private var deciding = false

  func windowShouldClose(_ sender: NSWindow) -> Bool {
    if deciding { return false }
    guard let reply = closeReply else { return true }
    deciding = true
    closeReply = nil
    reply.success()
    return false
  }

  private static let shared = DesktopMenuHost()
  private var commands: [Int64] = []
  private var waiting: PluginReply?
  private var installed: [NSMenuItem] = []
  private var byId: [Int: NSMenuItem] = [:]
  private var enabled: [Int: Bool] = [:]
  private var roles: [Int: String] = [:]

  static func register() {
    // Registration can precede NSApplication initialization. Preserve the
    // primary window once available, even when a panel becomes key later.
    func primaryWindow() -> NSWindow? {
      NSApp?.mainWindow ?? NSApp?.windows.first(where: {
        $0.styleMask.contains(.titled) && !($0 is NSPanel)
      })
    }
    weak var primary = primaryWindow()
    let settings = NativeChannels.channel("dotnative.desktop-window")
    settings.onReset = {
      shared.deciding = false
      shared.closeReply = nil
      if primary?.delegate === shared { primary?.delegate = nil }
    }
    settings.handle("nextClose") { _, reply in
      guard let window = primary ?? primaryWindow(),
            window.delegate == nil || window.delegate === shared, shared.closeReply == nil else {
        reply.failure("unavailable", "Expected a primary window with no other close handler.")
        return
      }
      primary = window
      window.delegate = shared
      shared.deciding = false
      shared.closeReply = reply
      reply.onCancel = { shared.closeReply = nil }
    }
    settings.handle("allowClose") { _, reply in
      guard let window = primary, shared.deciding else {
        reply.failure("invalid", "No pending close request.")
        return
      }
      reply.success()
      // Leave channel dispatch before closing can trigger application teardown.
      DispatchQueue.main.async { [weak window] in
        if shared.deciding, window?.delegate === shared { window?.close() }
      }
    }
    settings.handle("configure") { value, reply in
      let fields = value.fields
      guard let window = primary ?? primaryWindow(),
        let title = fields["title"]?.string, !title.utf8.contains(0), title.utf16.count <= 4096,
        let width = fields["minimumWidth"]?.integer, (0...32767).contains(width),
        let height = fields["minimumHeight"]?.integer, (0...32767).contains(height)
      else {
        reply.failure("unavailable", "Expected a desktop window and valid settings.")
        return
      }
      primary = window
      window.title = title
      window.contentMinSize = NSSize(width: CGFloat(width), height: CGFloat(height))
      reply.success()
    }
    let channel = NativeChannels.channel("dotnative.desktop-menu")
    channel.onReset = { shared.reset() }
    channel.handle("popup") { value, reply in
      guard case .list(let items) = value, (1...256).contains(items.count),
        let window = primary ?? primaryWindow() else {
        reply.failure("unavailable", "Expected a desktop window and menu items.")
        return
      }
      let previous = window.firstResponder as? NSView
      let popup = ContextPopup(items)
      reply.onCancel = { popup.menu.cancelTracking() }
      popup.menu.popUp(positioning: nil, at: NSEvent.mouseLocation, in: nil)
      if let previous, previous.window === window, window.isKeyWindow,
        window.firstResponder !== previous {
        window.makeFirstResponder(previous)
      }
      reply.success(.integer(popup.selection))
    }
    channel.handle("install") { value, reply in
      guard case .list(let items) = value, let menu = NSApp.mainMenu else {
        reply.failure("unavailable", "No application menu.")
        return
      }
      shared.install(items, in: menu)
      reply.success()
    }
    channel.handle("update") { value, reply in
      if case .list(let changes) = value {
        for change in changes {
          let fields = change.fields
          if let id = fields["id"]?.integer, case .bool(let flag) = fields["enabled"] {
            shared.enabled[Int(id)] = flag
            shared.byId[Int(id)]?.isEnabled = flag
            if case .bool(let marked) = fields["checked"] {
              shared.byId[Int(id)]?.state = marked ? .on : .off
            }
          }
        }
      }
      reply.success()
    }
    channel.handle("next") { _, reply in
      if shared.waiting != nil {
        reply.failure("busy", "Only one menu listener is supported.")
      } else if !shared.commands.isEmpty {
        reply.success(.integer(shared.commands.removeFirst()))
      } else {
        shared.waiting = reply
        reply.onCancel = { shared.waiting = nil }
      }
    }
    channel.handle("clear") { _, reply in
      shared.reset()
      reply.success()
    }
  }

  private func reset() {
    waiting?.success()
    waiting = nil
    commands.removeAll()
    byId.removeAll()
    enabled.removeAll()
    roles.removeAll()
    for item in installed { item.menu?.removeItem(item) }
    installed.removeAll()
  }

  @objc func validateMenuItem(_ item: NSMenuItem) -> Bool {
    if let text = NSApp.keyWindow?.firstResponder as? NSText {
      if roles[item.tag] == "undo" { return text.undoManager?.canUndo == true }
      if roles[item.tag] == "redo" { return text.undoManager?.canRedo == true }
      if roles[item.tag] == "layout" { return false }
      let key = item.keyEquivalent
      if key == "\t" || (!key.isEmpty && item.keyEquivalentModifierMask.subtracting(.shift).isEmpty) {
        return false
      }
    }
    return enabled[item.tag] == true
  }

  @objc private func selected(_ sender: NSMenuItem) {
    let role = roles[sender.tag]
    if let editor = NSApp.keyWindow?.firstResponder as? NSText {
      if role == "undo" || role == "redo" {
        _ = editor.tryToPerform(NSSelectorFromString(role == "undo" ? "undo:" : "redo:"), with: sender)
        return
      }
      if role == "layout" { return }
    }
    let id = Int64(sender.tag)
    if let reply = waiting {
      waiting = nil
      reply.success(.integer(id))
    } else if commands.count < 64 { commands.append(id) }
  }

  private func install(_ items: [PluginValue], in bar: NSMenu) {
    reset()
    var groups: [String: NSMenu] = [:]
    for data in items {
      let entry = data.fields
      guard let group = entry["group"]?.string, let title = entry["label"]?.string,
        let id = entry["id"]?.integer else { continue }
      let menu: NSMenu
      if entry["role"]?.string == "settings", let application = bar.items.first?.submenu {
        menu = application
      } else if let existing = groups[group] { menu = existing }
      else {
        let top = bar.addItem(withTitle: group, action: nil, keyEquivalent: "")
        installed.append(top)
        menu = NSMenu(title: group)
        top.submenu = menu
        groups[group] = menu
      }
      let item = NSMenuItem(title: title, action: #selector(selected(_:)), keyEquivalent: entry["key"]?.string ?? "")
      item.target = self
      item.tag = Int(id)
      roles[item.tag] = entry["role"]?.string
      item.keyEquivalentModifierMask = []
      if case .bool(true) = entry["primary"] { item.keyEquivalentModifierMask.insert(.command) }
      if case .bool(true) = entry["control"] { item.keyEquivalentModifierMask.insert(.control) }
      if case .bool(true) = entry["option"] { item.keyEquivalentModifierMask.insert(.option) }
      if case .bool(true) = entry["shift"] { item.keyEquivalentModifierMask.insert(.shift) }
      byId[item.tag] = item
      if case .bool(let marked) = entry["checked"] {
        item.state = marked ? .on : .off
      }
      if case .bool(let flag) = entry["enabled"] {
        enabled[item.tag] = flag
        item.isEnabled = flag
      }
      if entry["role"]?.string == "settings" { menu.insertItem(item, at: 0); installed.append(item) }
      else { menu.addItem(item) }
    }
    if let edit = groups["Edit"] {
      edit.addItem(.separator())
      for (label, key, selector) in [("Cut","x","cut:"),("Copy","c","copy:"),("Paste","v","paste:"),("Select All","a","selectAll:")] {
        edit.addItem(withTitle: label, action: NSSelectorFromString(selector), keyEquivalent: key)
      }
    }
  }
}

@MainActor private final class ContextPopup: NSObject {
  let menu = NSMenu()
  var selection: Int64 = 0

  init(_ items: [PluginValue]) {
    super.init()
    menu.autoenablesItems = false
    for (index, data) in items.enumerated() {
      let fields = data.fields
      guard let label = fields["label"]?.string, case .bool(let enabled) = fields["enabled"]
        else { continue }
      let item = menu.addItem(withTitle: label, action: #selector(selectItem(_:)), keyEquivalent: "")
      item.target = self
      item.tag = index + 1
      item.isEnabled = enabled
      if case .bool(true) = fields["checked"] { item.state = .on }
    }
  }

  @objc private func selectItem(_ item: NSMenuItem) {
    if item.isEnabled { selection = Int64(item.tag) }
  }
}
