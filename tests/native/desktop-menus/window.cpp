// Exercise the real Windows menu and sizing backend with a private top-level HWND.
#define NOMINMAX
#include <windows.h>
#include <DotNativePlugins.hpp>
#include <cassert>
#include <cstdio>
#include <functional>

extern "C" int dotnative_menu_key(MSG *);
extern "C" int dotnative_register_menu(void *);
extern "C" int dotnative_window_intercept_close(HWND);
extern "C" int dotnative_menu_command(size_t);
extern "C" void dotnative_window_minimum(HWND, MINMAXINFO *);
extern "C" int64_t menu_command(void);

// USER32 runs a nested message loop while a popup is on screen.
static std::function<void()> inspectPopup;
static void CALLBACK inspect(HWND host, UINT, UINT_PTR timer, DWORD) {
  KillTimer(host, timer);
  bool visible = false;
  EnumThreadWindows(GetCurrentThreadId(), [](HWND hwnd, LPARAM data) -> BOOL {
    wchar_t name[32]{};
    GetClassNameW(hwnd, name, 32);
    if (IsWindowVisible(hwnd) && !wcscmp(name, L"#32768"))
      *reinterpret_cast<bool *>(data) = true;
    return TRUE;
  }, reinterpret_cast<LPARAM>(&visible));
  assert(visible);
  inspectPopup();
  inspectPopup = {};
  EndMenu();
}

static LRESULT CALLBACK hostProc(HWND host, UINT message, WPARAM w, LPARAM l) {
  if (message == WM_CLOSE && dotnative_window_intercept_close(host)) return 0;
  if (message == WM_GETMINMAXINFO) {
    auto result = DefWindowProcW(host, message, w, l);
    dotnative_window_minimum(host, reinterpret_cast<MINMAXINFO *>(l));
    return result;
  }
  if (message == WM_COMMAND && !l && dotnative_menu_command(LOWORD(w))) return 0;
  return DefWindowProcW(host, message, w, l);
}

int main() {
  using dotnative::Value;
  WNDCLASSW wc{};
  wc.lpfnWndProc = hostProc;
  wc.hInstance = GetModuleHandleW(nullptr);
  wc.lpszClassName = L"DotNativeWindowTest";
  assert(RegisterClassW(&wc));
  auto host = CreateWindowW(wc.lpszClassName, L"Window", WS_OVERLAPPEDWINDOW, 0, 0, 320, 240,
                            nullptr, nullptr, wc.hInstance, nullptr);
  assert(host && dotnative_register_menu(host) == 0);
  auto registrar = dotnative::PluginRegistrar(host);
  auto &settings = registrar.Channel("dotnative.desktop-window");
  auto &menu = registrar.Channel("dotnative.desktop-menu");
  uint64_t id = 0;
  auto send = [&](const char *method, Value value = {}) {
    menu.handlers.at(method)(value, std::make_shared<dotnative::Reply>(++id));
  };
  send("install", Value::List{Value::Map{
      {"id", 7}, {"group", "View"}, {"label", "Status"}, {"key", ""}, {"role", ""},
      {"shift", false}, {"control", false}, {"option", false}, {"enabled", true}, {"checked", false}}});
  auto group = GetSubMenu(GetMenu(host), 0);
  assert(group);
  const auto tag = GetMenuItemID(group, 0);
  assert(GetMenuState(group, tag, MF_BYCOMMAND) == MF_ENABLED);
  send("next");
  SendMessageW(host, WM_COMMAND, tag, 0);
  assert(menu_command() == 7);
  ShowWindow(host, SW_SHOW);
  UpdateWindow(host);
  inspectPopup = [&] {
    for (bool marked : {true, false}) {
      send("update", Value::List{Value::Map{{"id", 7}, {"enabled", !marked}, {"checked", marked}}});
      assert(group == GetSubMenu(GetMenu(host), 0));
      const auto state = GetMenuState(group, tag, MF_BYCOMMAND);
      assert(state != UINT(-1) && bool(state & MF_CHECKED) == marked && bool(state & MF_GRAYED) == marked);
    }
  };
  assert(SetTimer(host, 1, 200, inspect));
  TrackPopupMenuEx(group, TPM_RETURNCMD, 80, 80, host, nullptr);
  assert(!inspectPopup && menu_command() == 7);
  inspectPopup = [] {};
  assert(SetTimer(host, 2, 200, inspect));
  send("popup", Value::List{Value::Map{
      {"label", "Copy & paste"}, {"enabled", true}, {"checked", true}}});
  assert(!inspectPopup && menu_command() == 0);
  puts("PASS Windows visible menu updates and context menu dismissal");
  puts("PASS Windows HMENU invocation and checked and enabled deltas");
  for (int size : {600, 400, 0}) {
    settings.handlers.at("configure")(Value::Map{{"title", u8"Édit ✔"}, {"minimumWidth", size},
                                                 {"minimumHeight", size / 2}},
                                       std::make_shared<dotnative::Reply>(++id));
    wchar_t text[32]{};
    GetWindowTextW(host, text, 32);
    assert(std::wstring(text) == L"Édit ✔");
    MINMAXINFO bounds{};
    SendMessageW(host, WM_GETMINMAXINFO, 0, reinterpret_cast<LPARAM>(&bounds));
    if (size) {
      const auto dpi = GetDpiForWindow(host);
      RECT frame{0, 0, MulDiv(size, dpi, 96), MulDiv(size / 2, dpi, 96)};
      assert(AdjustWindowRectExForDpi(&frame, GetWindowLongW(host, GWL_STYLE), TRUE,
                                     GetWindowLongW(host, GWL_EXSTYLE), dpi));
      assert(bounds.ptMinTrackSize.x == frame.right - frame.left);
      assert(bounds.ptMinTrackSize.y == frame.bottom - frame.top);
    } else {
      assert(bounds.ptMinTrackSize.x < 400);
    }
  }
  send("clear");
  assert(!GetMenu(host));
  {
    auto shortcut = [](int number, const char* key, bool control) {
      return Value::Map{{"id", number}, {"group", "View"}, {"label", "Shortcut"}, {"key", key},
                        {"role", ""}, {"control", control}, {"option", false}, {"shift", false},
                        {"enabled", true}};
    };
    send("install", Value::List{shortcut(10, "\x1b", false), shortcut(11, "\t", true)});
    BYTE saved[256]{}, state[256]{};
    assert(GetKeyboardState(saved) && SetKeyboardState(state));
    MSG key{};
    key.hwnd = host;
    key.message = WM_KEYDOWN;
    key.wParam = VK_TAB;
    assert(!dotnative_menu_key(&key));
    send("next");
    key.wParam = VK_ESCAPE;
    assert(dotnative_menu_key(&key) && menu_command() == 10);
    send("next");
    state[VK_CONTROL] = 0x80;
    assert(SetKeyboardState(state));
    key.wParam = VK_TAB;
    assert(dotnative_menu_key(&key) && menu_command() == 11);
    assert(SetKeyboardState(saved));
    send("clear");
    puts("PASS Windows Escape, Ctrl+Tab and reserved plain Tab");
  }
  for (int i = 0; i < 2; ++i) {
    settings.handlers.at("nextClose")({}, std::make_shared<dotnative::Reply>(++id));
    SendMessageW(host, WM_CLOSE, 0, 0);
    SendMessageW(host, WM_CLOSE, 0, 0);
    assert(IsWindow(host));
  }
  settings.handlers.at("allowClose")({}, std::make_shared<dotnative::Reply>(++id));
  MSG message{};
  assert(PeekMessageW(&message, host, WM_CLOSE, WM_CLOSE, PM_REMOVE));
  DispatchMessageW(&message);
  assert(!IsWindow(host));
  puts("PASS Windows close veto, repeated request and approval");
  puts("PASS Windows primary window title, minimum tracking size and menu removal");
}
