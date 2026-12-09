import XCTest

final class FaliNamIgracUITests: XCTestCase {
    func testDeviceStartupAndResume() throws {
        let app = XCUIApplication(bundleIdentifier: "com.gajovac.falinamigrac")
        app.launch()
        XCTAssertTrue(app.wait(for: .runningForeground, timeout: 30))
        // This journey intentionally stops before any backend sign-in or account mutation.
        XCTAssertTrue(app.staticTexts.firstMatch.waitForExistence(timeout: 30), app.debugDescription)
        let apply = app.buttons.matching(NSPredicate(format: "label IN %@", ["Apply", "Primeni", "Применить"])).firstMatch
        if apply.exists { apply.tap() }
        let signIn = app.buttons.matching(NSPredicate(format: "label IN %@", ["Sign in", "Prijavi se", "Войти"])).firstMatch
        XCTAssertTrue(signIn.waitForExistence(timeout: 10), app.debugDescription)
        try app.performAccessibilityAudit(for: [.sufficientElementDescription])
        signIn.tap()
        let email = app.descendants(matching: .any).matching(NSPredicate(format: "label IN %@", ["Email", "Электронная почта"])).firstMatch
        XCTAssertTrue(email.waitForExistence(timeout: 10), app.debugDescription)
        try app.performAccessibilityAudit(for: [.sufficientElementDescription])
        email.tap()
        let editor = app.textViews["skia-editor"]
        XCTAssertTrue(editor.waitForExistence(timeout: 5))
        editor.typeText("device-test@example.invalid")
        XCTAssertEqual(editor.value as? String, "device-test@example.invalid")
        let tree = XCTAttachment(string: app.debugDescription)
        tree.lifetime = .keepAlways
        add(tree)
        let screenshot = XCTAttachment(screenshot: app.screenshot())
        screenshot.lifetime = .keepAlways
        add(screenshot)
        XCUIDevice.shared.press(.home)
        app.activate()
        XCTAssertTrue(app.staticTexts.firstMatch.waitForExistence(timeout: 10))
    }
}
