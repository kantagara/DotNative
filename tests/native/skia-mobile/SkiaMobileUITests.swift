import XCTest

final class SkiaMobileUITests: XCTestCase {
    func testGpuInputAndAccessibility() {
        let app = XCUIApplication(bundleIdentifier: "org.dotnative.skiamobile")
        app.launch()
        XCTAssertTrue(app.buttons["Increment"].waitForExistence(timeout: 15), app.debugDescription)
        app.buttons["Increment"].tap()
        XCTAssertTrue(app.staticTexts["Count: 1"].waitForExistence(timeout: 5))
        app.descendants(matching: .any).matching(identifier: "Email").firstMatch.tap()
        let editor = app.textViews["skia-editor"]
        XCTAssertTrue(editor.waitForExistence(timeout: 5), app.debugDescription)
        editor.typeText("hello@example.com\n")
        XCTAssertTrue(app.staticTexts["Submitted: hello@example.com"].waitForExistence(timeout: 5), app.debugDescription)
        app.descendants(matching: .any).matching(identifier: "Notes").firstMatch.tap()
        editor.typeText("ab\ncd")
        XCTAssertTrue(app.staticTexts["Notes length: 5"].waitForExistence(timeout: 5), app.debugDescription)
        XCUIDevice.shared.press(.home)
        app.activate()
        XCTAssertTrue(app.staticTexts["Count: 1"].waitForExistence(timeout: 5))
        let attachment = XCTAttachment(screenshot: app.screenshot())
        attachment.lifetime = .keepAlways
        add(attachment)
    }
}
