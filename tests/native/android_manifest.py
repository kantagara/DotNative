"""Settings of a staged Android runner that a test changes."""
import pathlib

APP_THREAD = '<meta-data android:name="com.dotnative.appThread" android:value="true" />'


def set_app_thread(runner: pathlib.Path, enabled: bool):
    """Runs the application on its own thread (docs/android-app-thread.md) or on the main thread."""
    manifest = runner / "app/src/main/AndroidManifest.xml"
    text = manifest.read_text().replace(APP_THREAD, "")
    if enabled:
        text = text.replace("<activity", APP_THREAD + "<activity", 1)
    manifest.write_text(text)
