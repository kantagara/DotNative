# Desktop window and checked menu smoke test

Run `bash tests/native/desktop-menus/run.sh` from the repository root on a Mac with a graphical session and Xcode. On Linux install GTK4 development headers, pkg-config and a C++17 compiler. Use the same command in a desktop session or `xvfb-run -a bash tests/native/desktop-menus/run.sh` on CI.

The harness uses the real desktop menu backend and plugin codec. Local functions stand in for Rust registration and reply delivery. The primary window must accept a Unicode title and a changing minimum size, including clearing the minimum. A single command activation must return ID 7. AppKit tracks an open popup as the item changes in place. GTK checks the mapped indicator widget's checked and sensitivity flags during both transitions. The test clears the installed menu. It does not verify pointer hit testing or end-to-end managed transport.

On Windows, run the following from the repository root in an x64 Visual Studio developer prompt.

```bat
cl /nologo /utf-8 /std:c++17 /EHsc /Inative\plugins\cpp tests\native\desktop-menus\window.cpp native\plugins\desktop\DesktopMenu.cpp tests\native\desktop-menus\transport.c user32.lib /Fe:window-test.exe
window-test.exe
```

The Windows harness shows an HWND and inspects an open menu during tracking. It also dismisses a visible context popup. It dispatches the native command, reads checked and enabled flags from its HMENU, checks the title, compares minimum tracking dimensions with the DPI-adjusted client size and removes the menu. Keyboard focus still requires separate verification.

All three harnesses issue a close request, repeat it while waiting, rearm after a veto and approve a subsequent request. GTK checks delivery to the shutdown handler. AppKit checks visibility. Windows checks that WM_CLOSE reaches the window procedure and destroys the HWND only after approval. Managed tests separately hold a save pending and simulate a failed decision.

The shortcut checks exercise Escape and Control-Tab while preserving ordinary Tab. GTK additionally traverses two entries in both directions and verifies Save while typing. The AppKit and GTK tests round-trip editor text through Undo and Redo with disabled document commands. The AppKit test supplies the key window for CI and uses a real first responder. Both hosts check the focused control after popup selection and dismissal. The Windows harness tests the Win32 accelerator table separately from the WinUI editor. Run the packaged Studio journey to cover the full managed bridge.
