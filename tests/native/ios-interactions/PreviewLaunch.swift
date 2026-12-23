import XCTest

extension XCUIApplication {
    /// Relaunches the preview with the secret its C# host expects from every renderer.
    func launchWithPreviewToken() {
        let name = "DOTNATIVE_PREVIEW_TOKEN"
        launchEnvironment[name] = ProcessInfo.processInfo.environment[name]
        launch()
    }
}
