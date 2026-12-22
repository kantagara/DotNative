import AppKit
import UniformTypeIdentifiers

@main struct DesktopFilePickerTest {
  @MainActor static func main() {
    _ = NSApplication.shared
    let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 420, height: 240),
                          styleMask: [.titled], backing: .buffered, defer: false)
    window.isReleasedWhenClosed = false
    window.orderFront(nil)
    defer { window.close() }
    FilePickerPlugin.register()
    let choose = NativeChannels.channel("dotnative.file-picker.paths").handlers["chooseFile"]!
    for name in ["Ž.txt", ""] {
      let reply = PluginReply(1)
      choose(.map(["name": .string(name), "extensions": .list([.string("txt")])]), reply)
      let limit = Date().addingTimeInterval(5)
      while window.attachedSheet == nil && Date() < limit {
        RunLoop.main.run(until: Date().addingTimeInterval(0.02))
      }
      guard let panel = window.attachedSheet as? NSSavePanel else { fatalError("Missing panel") }
      precondition((panel is NSOpenPanel) == name.isEmpty)
      precondition(panel.allowedContentTypes == [.plainText])
      if !name.isEmpty { precondition(panel.nameFieldStringValue == name) }
      reply.cancel()
      while window.attachedSheet != nil && Date() < limit {
        RunLoop.main.run(until: Date().addingTimeInterval(0.02))
      }
      precondition(window.attachedSheet == nil)
    }
    print("PASS AppKit filtered open, Save As, Unicode name and cancellation")
  }
}
