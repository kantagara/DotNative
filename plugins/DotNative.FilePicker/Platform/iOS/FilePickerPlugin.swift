import UIKit
import UniformTypeIdentifiers

/// Implements the generated `FilePickerApi` (see DotNative.FilePicker.Contracts.g.swift, generated from
/// FilePickerContract.cs). Presentation and replies run on the main actor; file I/O runs on
/// the serial `FileResources` queue.
@MainActor final class FilePickerPlugin: NSObject, FilePickerApi, UIDocumentPickerDelegate {
  private static var instance: FilePickerPlugin?
  static func register() {
    guard instance == nil else { return }
    let plugin = FilePickerPlugin()
    instance = plugin
    FilePickerApiChannel.register(plugin)
    // Session reset releases every file and stream. Pending picks are cancelled by the SDK
    // (their task is cancelled, see `pick`) before this runs.
    let contract = FilePickerApiChannel.contract
    NativeChannels.channel(contract.name, version: contract.version).onReset = { [plugin] in
      plugin.files.reset()
    }
  }

  /// One open picker. The continuation is resumed at most once, by whichever of selection,
  /// dismissal, `cancelPick` or task cancellation comes first.
  @MainActor private final class Pick {
    let operation: Int64
    var continuation: CheckedContinuation<[FilePickerSelection], Error>?
    init(operation: Int64) { self.operation = operation }
    @discardableResult func finish(_ result: Result<[FilePickerSelection], Error>) -> Bool {
      guard let continuation = continuation else { return false }
      self.continuation = nil
      continuation.resume(with: result)
      return true
    }
  }

  private var current: Pick?
  private weak var picker: UIDocumentPickerViewController?
  private let files = FileResources()

  func pick(operation: Int64) async throws -> FilePickerSelection? {
    try await choose(operation: operation, many: false).first
  }

  func pickMany(operation: Int64) async throws -> [FilePickerSelection] {
    try await choose(operation: operation, many: true)
  }

  private func choose(operation: Int64, many: Bool) async throws -> [FilePickerSelection] {
    guard current == nil else { throw ChannelFailure("busy", "A picker is already open.") }
    guard let presenter = NativeChannels.presenter, presenter.viewIfLoaded?.window != nil else {
      throw ChannelFailure("unavailable", "No active screen.")
    }
    let pick = Pick(operation: operation)
    return try await withTaskCancellationHandler {
      try await withCheckedThrowingContinuation { continuation in
        pick.continuation = continuation
        // The session was reset (or the call cancelled) before this task started.
        if Task.isCancelled {
          pick.finish(.success([]))
          return
        }
        current = pick
        let controller = UIDocumentPickerViewController(
          forOpeningContentTypes: [.item], asCopy: false)
        controller.allowsMultipleSelection = many
        controller.delegate = self
        picker = controller
        presenter.present(controller, animated: true)
      }
    } onCancel: {
      Task { @MainActor [weak self] in self?.abort(pick) }
    }
  }

  func cancelPick(operation: Int64) async throws {
    guard let pick = current, pick.operation == operation else { return }
    current = nil
    pick.finish(.success([]))
    picker?.dismiss(animated: true)
  }

  func openRead(handle: Int64) async throws -> Int64 {
    let stream = try await files.openRead(handle)
    if Task.isCancelled {
      files.closeStreamDetached(stream)
      throw CancellationError()
    }
    return stream
  }

  func read(handle: Int64, count: Int32) async throws -> Data {
    try await files.read(handle, count)
  }

  func closeStream(handle: Int64) async throws { try await files.closeStream(handle) }

  func releaseFile(handle: Int64) async throws { try await files.releaseFile(handle) }

  func documentPickerWasCancelled(_ controller: UIDocumentPickerViewController) {
    guard let pick = current else { return }
    current = nil
    pick.finish(.success([]))
  }

  func documentPicker(_ controller: UIDocumentPickerViewController, didPickDocumentsAt urls: [URL])
  {
    guard let pick = current else { return }
    current = nil
    guard !urls.isEmpty else {
      pick.finish(.success([]))
      return
    }
    deliver(urls[...], to: pick)
  }

  /// The pick's task was cancelled (session reset): nobody receives the reply any more.
  private func abort(_ pick: Pick) {
    pick.finish(.success([]))
    if current === pick {
      current = nil
      picker?.dismiss(animated: true)
    }
  }

  private func deliver(_ urls: ArraySlice<URL>, to pick: Pick, collected: [FilePickerSelection] = []) {
    guard let url = urls.first, pick.continuation != nil else {
      if !pick.finish(.success(collected)) {
        for file in collected { files.releaseDetached(file.handle) }
      }
      return
    }
    files.register(url) { result in
      Task { @MainActor in
        switch result {
        case .success(let selection):
          self.deliver(urls.dropFirst(), to: pick, collected: collected + [selection])
        case .failure(let error):
          for file in collected { self.files.releaseDetached(file.handle) }
          pick.finish(.failure(ChannelFailure("file_access_failed", error.localizedDescription)))
        }
      }
    }
  }
}

private final class FileResources: @unchecked Sendable {
  private struct File {
    let url: URL
    let scoped: Bool
  }
  private struct Reader {
    let handle: FileHandle
    let file: File
  }
  private let queue = DispatchQueue(label: "dotnative.file-picker.io")
  private var next: Int64 = 0
  private var files: [Int64: File] = [:]
  private var streams: [Int64: Reader] = [:]

  func reset() {
    queue.async { [self] in
      for stream in streams.values {
        try? stream.handle.close()
        if stream.file.scoped { stream.file.url.stopAccessingSecurityScopedResource() }
      }
      for file in files.values where file.scoped { file.url.stopAccessingSecurityScopedResource() }
      streams.removeAll()
      files.removeAll()
    }
  }

  private func id() throws -> Int64 {
    guard next < Int64.max, files.count + streams.count < 256 else {
      throw CocoaError(.fileReadTooLarge)
    }
    next += 1
    return next
  }

  /// Runs `work` on the I/O queue; any failure becomes `file_access_failed`.
  private func run<T>(_ work: @escaping () throws -> T) async throws -> T {
    try await withCheckedThrowingContinuation { continuation in
      queue.async {
        do {
          continuation.resume(returning: try work())
        } catch {
          continuation.resume(
            throwing: ChannelFailure("file_access_failed", error.localizedDescription))
        }
      }
    }
  }

  func register(
    _ url: URL, completion: @escaping @Sendable (Result<FilePickerSelection, Error>) -> Void
  ) {
    queue.async { [self] in
      let scoped = url.startAccessingSecurityScopedResource()
      do {
        let info = try url.resourceValues(forKeys: [.nameKey, .fileSizeKey, .isDirectoryKey])
        guard info.isDirectory != true else { throw CocoaError(.fileReadUnsupportedScheme) }
        let handle = try id()
        files[handle] = File(url: url, scoped: scoped)
        completion(
          .success(
            FilePickerSelection(
              handle: handle, name: info.name ?? url.lastPathComponent,
              length: info.fileSize.map { Int64($0) })))
      } catch {
        if scoped { url.stopAccessingSecurityScopedResource() }
        completion(.failure(error))
      }
    }
  }

  func openRead(_ handle: Int64) async throws -> Int64 {
    try await run { [self] in
      guard let file = files[handle] else { throw CocoaError(.fileNoSuchFile) }
      let stream = try id()
      let scoped = file.url.startAccessingSecurityScopedResource()
      do {
        var failure: NSError?
        var opened: Result<FileHandle, Error>?
        NSFileCoordinator().coordinate(readingItemAt: file.url, options: [], error: &failure) {
          url in
          opened = Result { try FileHandle(forReadingFrom: url) }
        }
        if let failure = failure { throw failure }
        guard let opened = opened else { throw CocoaError(.fileReadUnknown) }
        streams[stream] = Reader(handle: try opened.get(), file: File(url: file.url, scoped: scoped))
        return stream
      } catch {
        if scoped { file.url.stopAccessingSecurityScopedResource() }
        throw error
      }
    }
  }

  func read(_ handle: Int64, _ count: Int32) async throws -> Data {
    try await run { [self] in
      guard let stream = streams[handle], count > 0, count <= 65536 else {
        throw CocoaError(.fileReadCorruptFile)
      }
      return try stream.handle.read(upToCount: Int(count)) ?? Data()
    }
  }

  func closeStream(_ handle: Int64) async throws {
    try await run { [self] in try closeStreamLocked(handle) }
  }

  func releaseFile(_ handle: Int64) async throws {
    try await run { [self] in releaseFileLocked(handle) }
  }

  /// Fire-and-forget variants for resources whose requester is gone.
  func closeStreamDetached(_ handle: Int64) { queue.async { [self] in try? closeStreamLocked(handle) } }
  func releaseDetached(_ handle: Int64) { queue.async { [self] in releaseFileLocked(handle) } }

  private func closeStreamLocked(_ handle: Int64) throws {
    guard let stream = streams.removeValue(forKey: handle) else { return }
    defer { if stream.file.scoped { stream.file.url.stopAccessingSecurityScopedResource() } }
    try stream.handle.close()
  }

  private func releaseFileLocked(_ handle: Int64) {
    if let file = files.removeValue(forKey: handle), file.scoped {
      file.url.stopAccessingSecurityScopedResource()
    }
  }
}
