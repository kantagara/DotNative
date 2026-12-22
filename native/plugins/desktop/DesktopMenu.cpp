// Framework-owned menu. Registration, native callbacks and teardown run on the UI thread.
#ifdef _WIN32
#define NOMINMAX
#include <windows.h>
#else
#include <gtk/gtk.h>
#endif
#include <DotNativePlugins.hpp>
#include <algorithm>
#include <bitset>
#include <cstring>
#include <deque>
#include <optional>
#include <string_view>

namespace {
using dotnative::Value;
using Reply = std::shared_ptr<dotnative::Reply>;
struct Command {
  int64_t id;
  std::string group, label, key, role;
  bool shift, alt, control, enabled;
  std::optional<bool> checked;
};

std::optional<bool> checkState(const Value::Map& row) {
  auto it = row.find("checked");
  if (it == row.end() || std::holds_alternative<std::monostate>(it->second.data)) return std::nullopt;
  return it->second.As<bool>();
}

constexpr bool editorOwns(std::string_view role) {
  return role == "undo" || role == "redo" || role == "layout";
}
static_assert(editorOwns("undo") && editorOwns("redo") && editorOwns("layout"));
static_assert(!editorOwns("normal") && !editorOwns("settings"));

// Keep unmodified text, Shift typing and editor navigation out of app accelerators.
bool deferToEditor(const Command& c) {
  return editorOwns(c.role) || (!c.control && !c.alt) || c.key == "\t";
}

std::vector<Command> commands;
std::deque<int64_t> queued;
Reply waiting;
Reply closeReply;
bool deciding = false;

bool interceptClose() {
  if (deciding) return true;
  if (!closeReply) return false;
  deciding = true;
  std::exchange(closeReply, {})->Success();
  return true;
}

bool historyRole(const Command& c) { return c.role == "undo" || c.role == "redo"; }
bool performHistory(bool redo);

void invoke(size_t index) {
  if (index >= commands.size()) return;
  // Never fall through to document history when the editor has no history.
  if (historyRole(commands[index]) && performHistory(commands[index].role == "redo")) return;
  if (!commands[index].enabled) return;
  auto id = commands[index].id;
  if (waiting) std::exchange(waiting, {})->Success(id);
  else if (queued.size() < 64) queued.push_back(id);
}

#ifdef _WIN32
HWND window;
HMENU bar;
HWND primary;
int minimumWidth, minimumHeight;

SIZE minimumFrame(HWND host) {
  const auto dpi = GetDpiForWindow(host);
  RECT frame{0, 0, MulDiv(minimumWidth, dpi, 96), MulDiv(minimumHeight, dpi, 96)};
  AdjustWindowRectExForDpi(&frame, GetWindowLongW(host, GWL_STYLE), GetMenu(host) != nullptr,
                           GetWindowLongW(host, GWL_EXSTYLE), dpi);
  return {minimumWidth ? frame.right - frame.left : 0,
          minimumHeight ? frame.bottom - frame.top : 0};
}

HACCEL accelerators;
HACCEL editorAccelerators;
using EditorFocused = int (__cdecl *)(HWND);
EditorFocused editorFocused;
using EditorHistory = int (__cdecl *)(HWND, int);
EditorHistory editorHistory;
bool performHistory(bool redo) {
  if (editorHistory) return editorHistory(window, redo ? 2 : 1) >= 0;
  return editorFocused && editorFocused(window);
}
std::bitset<256> editorKeysToCheck;
constexpr WORD base = 0x4000;

std::wstring wide(const std::string& text) {
  const auto n = MultiByteToWideChar(CP_UTF8, 0, text.c_str(), -1, nullptr, 0);
  std::wstring result(n, 0);
  MultiByteToWideChar(CP_UTF8, 0, text.c_str(), -1, result.data(), n);
  return result;
}
void detach() {
  if (accelerators) DestroyAcceleratorTable(std::exchange(accelerators, nullptr));
  if (editorAccelerators) DestroyAcceleratorTable(std::exchange(editorAccelerators, nullptr));
  editorFocused = nullptr;
  editorHistory = nullptr;
  editorKeysToCheck.reset();
  if (!bar) return;
  if (IsWindow(window) && GetMenu(window) == bar) {
    SetMenu(window, nullptr);
    DrawMenuBar(window);
  }
  if (IsMenu(bar)) DestroyMenu(bar);
  bar = nullptr;
}
void install(void* handle) {
  window = static_cast<HWND>(handle);
  if (!IsWindow(window) || commands.size() > 0x3fff)
    throw std::runtime_error("Invalid menu host or command count");
  bar = CreateMenu();
  std::map<std::string, HMENU> groups;
  std::vector<ACCEL> keys, editorKeys;
  WORD tag = base;
  for (const auto& c : commands) {
    auto& group = groups[c.group];
    if (!group) {
      group = CreatePopupMenu();
      if (!AppendMenuW(bar, MF_POPUP, reinterpret_cast<UINT_PTR>(group), wide(c.group).c_str()))
        throw std::runtime_error("Cannot create menu group");
    }
    auto title = c.label;
    if (!c.key.empty()) {
      const auto key = c.key == "\x1b" ? VK_ESCAPE :
                       c.key == "\t" ? VK_TAB : VkKeyScanW(wide(c.key)[0]);
      if (key != -1) {
        BYTE modifiers = FVIRTKEY;
        if (c.control) modifiers |= FCONTROL;
        if (c.shift || (HIBYTE(key) & 1)) modifiers |= FSHIFT;
        if (c.alt) modifiers |= FALT;
        keys.push_back({modifiers, LOBYTE(key), tag});
        if (deferToEditor(c)) editorKeysToCheck.set(LOBYTE(key));
        else editorKeys.push_back(keys.back());
        title += "\t";
        if (c.control) title += "Ctrl+";
        if (c.alt) title += "Alt+";
        if (c.shift) title += "Shift+";
        if (c.key == "\x1b") title += "Esc";
        else if (c.key == "\t") title += "Tab";
        else title += static_cast<char>(std::toupper(static_cast<unsigned char>(c.key[0])));
      }
    }
    if (!AppendMenuW(group, MF_STRING | (c.enabled ? MF_ENABLED : MF_GRAYED) |
                     (c.checked.value_or(false) ? MF_CHECKED : MF_UNCHECKED), tag++, wide(title).c_str()))
      throw std::runtime_error("Cannot append menu item");
  }
  if (!keys.empty()) accelerators = CreateAcceleratorTableW(keys.data(), static_cast<int>(keys.size()));
  // The host loads WinUI before registering menus and keeps the DLL loaded.
  // Older renderer packages have no query and retain their original shortcuts.
  if (editorKeys.size() != keys.size() || std::any_of(commands.begin(), commands.end(), historyRole)) {
    if (auto module = GetModuleHandleW(L"DotNative.WinUI.dll")) {
      const auto entry = GetProcAddress(module, "dotnative_winui_editor_focused");
      static_assert(sizeof(entry) == sizeof(editorFocused));
      std::memcpy(&editorFocused, &entry, sizeof(entry));
      const auto history = GetProcAddress(module, "dotnative_winui_editor_history");
      std::memcpy(&editorHistory, &history, sizeof(history));
    }
    if (editorFocused && !editorKeys.empty()) {
      editorAccelerators = CreateAcceleratorTableW(editorKeys.data(), static_cast<int>(editorKeys.size()));
      if (!editorAccelerators) throw std::runtime_error("Cannot create editor accelerators");
    }
  }
  if ((!keys.empty() && !accelerators) || !SetMenu(window, bar))
    throw std::runtime_error("Cannot attach window menu");
  DrawMenuBar(window);
}
#else
GtkWindow* window;
GtkWidget* bar;
GtkEventController* keys;
std::vector<GSimpleAction*> menuActions;
GtkWidget* editor;
gulong focusSignal;

bool performHistory(bool redo) {
  if (!editor) return false;
  if (GTK_IS_TEXT_VIEW(editor)) {
    auto* buffer = gtk_text_view_get_buffer(GTK_TEXT_VIEW(editor));
    if (gtk_text_view_get_editable(GTK_TEXT_VIEW(editor))) {
      if (redo && gtk_text_buffer_get_can_redo(buffer)) gtk_text_buffer_redo(buffer);
      if (!redo && gtk_text_buffer_get_can_undo(buffer)) gtk_text_buffer_undo(buffer);
    }
  } else if (gtk_editable_get_editable(GTK_EDITABLE(editor))) {
    gtk_widget_activate_action(editor, redo ? "text.redo" : "text.undo", nullptr);
  }
  return true;
}

void setEditor(GtkWidget* next) {
  if (editor == next) return;
  if (editor) g_object_remove_weak_pointer(G_OBJECT(editor), reinterpret_cast<gpointer*>(&editor));
  editor = next;
  if (editor) g_object_add_weak_pointer(G_OBJECT(editor), reinterpret_cast<gpointer*>(&editor));
}

void focusChanged(GtkWindow* host, GParamSpec*, gpointer) {
  auto* focus = gtk_window_get_focus(host);
  // Popover navigation temporarily moves focus into the menu itself.
  if (focus && (focus == bar || gtk_widget_is_ancestor(focus, bar))) return;
  setEditor(focus && (GTK_IS_EDITABLE(focus) || GTK_IS_TEXT_VIEW(focus)) ? focus : nullptr);
  for (size_t i = 0; i < menuActions.size(); ++i)
    if (historyRole(commands[i]))
      g_simple_action_set_enabled(menuActions[i], editor || commands[i].enabled);
}

void detach() {
  if (window && focusSignal) g_signal_handler_disconnect(window, focusSignal);
  focusSignal = 0;
  setEditor(nullptr);
  menuActions.clear();
  if (!window) return;
  if (keys) gtk_widget_remove_controller(GTK_WIDGET(window), keys);
  gtk_widget_insert_action_group(GTK_WIDGET(window), "dnmenu", nullptr);
  if (bar) gtk_box_remove(GTK_BOX(gtk_window_get_child(window)), bar);
  g_object_remove_weak_pointer(G_OBJECT(window), reinterpret_cast<gpointer*>(&window));
  window = nullptr;
  keys = nullptr;
  bar = nullptr;
}
guint shortcutKey(const Command& c) {
  if (c.key == "\x1b") return GDK_KEY_Escape;
  if (c.key == "\t") return GDK_KEY_Tab;
  return static_cast<guint>(c.key[0]);
}

gboolean pressed(GtkEventControllerKey*, guint key, guint, GdkModifierType state, gpointer) {
  if (state & (GDK_SUPER_MASK | GDK_META_MASK)) return FALSE;
  auto* focus = gtk_window_get_focus(window);
  if (focus && gtk_widget_get_ancestor(focus, GTK_TYPE_POPOVER)) return FALSE;
  if (key == GDK_KEY_ISO_Left_Tab) key = GDK_KEY_Tab;
  for (size_t i = 0; i < commands.size(); ++i) {
    const auto& c = commands[i];
    if (!c.enabled || c.key.empty() || c.shift != bool(state & GDK_SHIFT_MASK) ||
        c.control != bool(state & GDK_CONTROL_MASK) || c.alt != bool(state & GDK_ALT_MASK) ||
        gdk_keyval_to_lower(key) != shortcutKey(c)) continue;
    if (focus && (GTK_IS_EDITABLE(focus) || GTK_IS_TEXT_VIEW(focus)) &&
        deferToEditor(c)) return FALSE;
    invoke(i);
    return TRUE;
  }
  return FALSE;
}
void install(void* handle) {
  auto* host = GTK_WINDOW(handle);
  auto* box = gtk_window_get_child(host);
  if (!box) throw std::runtime_error("Window has no content");
  window = host;
  g_object_add_weak_pointer(G_OBJECT(window), reinterpret_cast<gpointer*>(&window));
  if (!g_object_get_data(G_OBJECT(box), "dn-menu-container")) {
    auto* content = box;
    box = gtk_box_new(GTK_ORIENTATION_VERTICAL, 0);
    g_object_set_data(G_OBJECT(box), "dn-menu-container", GINT_TO_POINTER(1));
    g_object_ref(content);
    gtk_window_set_child(window, nullptr);
    gtk_widget_set_vexpand(content, TRUE);
    gtk_box_append(GTK_BOX(box), content);
    g_object_unref(content);
    gtk_window_set_child(window, box);
  }
  auto* model = g_menu_new();
  auto* actions = g_simple_action_group_new();
  std::map<std::string, GMenu*> groups;
  for (size_t i = 0; i < commands.size(); ++i) {
    const auto& c = commands[i];
    auto*& group = groups[c.group];
    if (!group) {
      group = g_menu_new();
      g_menu_append_submenu(model, c.group.c_str(), G_MENU_MODEL(group));
      g_object_unref(group);
    }
    auto name = "item" + std::to_string(i);
    auto* action = c.checked.has_value()
        ? g_simple_action_new_stateful(name.c_str(), nullptr, g_variant_new_boolean(*c.checked))
        : g_simple_action_new(name.c_str(), nullptr);
    g_simple_action_set_enabled(action, c.enabled);
    g_signal_connect(action, "activate", G_CALLBACK(+[](GSimpleAction*, GVariant*, gpointer data) {
      invoke(GPOINTER_TO_SIZE(data));
    }), GSIZE_TO_POINTER(i));
    g_action_map_add_action(G_ACTION_MAP(actions), G_ACTION(action));
    menuActions.push_back(action); // owned by the installed action group
    g_object_unref(action);
    auto* item = g_menu_item_new(c.label.c_str(), ("dnmenu." + name).c_str());
    if (!c.key.empty()) {
      auto mask = GdkModifierType((c.control ? GDK_CONTROL_MASK : 0) | (c.alt ? GDK_ALT_MASK : 0) | (c.shift ? GDK_SHIFT_MASK : 0));
      auto* accel = gtk_accelerator_name(shortcutKey(c), mask);
      g_menu_item_set_attribute(item, "accel", "s", accel);
      g_free(accel);
    }
    g_menu_append_item(group, item);
    g_object_unref(item);
  }
  gtk_widget_insert_action_group(GTK_WIDGET(window), "dnmenu", G_ACTION_GROUP(actions));
  g_object_unref(actions);
  bar = gtk_popover_menu_bar_new_from_model(G_MENU_MODEL(model));
  g_object_unref(model);
  gtk_box_prepend(GTK_BOX(box), bar);
  focusSignal = g_signal_connect(window, "notify::focus-widget", G_CALLBACK(focusChanged), nullptr);
  focusChanged(window, nullptr, nullptr);
  keys = gtk_event_controller_key_new();
  gtk_event_controller_set_propagation_phase(keys, GTK_PHASE_CAPTURE);
  g_signal_connect(keys, "key-pressed", G_CALLBACK(pressed), nullptr);
  gtk_widget_add_controller(GTK_WIDGET(window), keys);
}
#endif

struct PopupEntry {
  std::string label;
  bool enabled;
  std::optional<bool> checked;
};

void showContext(void* handle, const Value& value, Reply reply) {
  const auto& items = value.As<Value::List>();
  if (items.empty() || items.size() > 256) throw std::invalid_argument("Invalid context menu size");
  std::vector<PopupEntry> rows;
  for (const auto& entry : items) {
    const auto& row = entry.As<Value::Map>();
    rows.push_back({row.at("label").As<std::string>(), row.at("enabled").As<bool>(), checkState(row)});
  }
#ifdef _WIN32
  auto host = static_cast<HWND>(handle);
  POINT point{};
  if (!IsWindow(host) || !GetCursorPos(&point)) throw std::runtime_error("No desktop pointer");
  struct Popup {
    HMENU menu = CreatePopupMenu();
    ~Popup() { if (menu) DestroyMenu(menu); }
  } popup;
  UINT id = 0;
  for (const auto& row : rows) {
    std::string title;
    for (char c : row.label) {
      if (c == '&') title += '&';
      title += c;
    }
    if (!AppendMenuW(popup.menu, MF_STRING | (row.enabled ? MF_ENABLED : MF_GRAYED) |
                     (row.checked.value_or(false) ? MF_CHECKED : MF_UNCHECKED),
                     ++id, wide(title).c_str()))
      throw std::runtime_error("Cannot append context item");
  }
  // Keep popup IDs out of the window menu's WM_COMMAND stream.
  const auto previous = GetFocus();
  const auto result = TrackPopupMenuEx(popup.menu, TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON,
                                       point.x, point.y, host, nullptr);
  if (previous && IsWindow(previous) && GetActiveWindow() == host &&
      (previous == host || IsChild(host, previous)) && GetFocus() != previous)
    SetFocus(previous);
  reply->Success(static_cast<int64_t>(result));
#else
  auto* host = GTK_WIDGET(handle);
  if (!gtk_widget_get_mapped(host)) throw std::runtime_error("Window is not visible");
  auto* surface = gtk_native_get_surface(GTK_NATIVE(host));
  auto* seat = gdk_display_get_default_seat(gtk_widget_get_display(host));
  auto* pointer = seat ? gdk_seat_get_pointer(seat) : nullptr;
  double x = 0, y = 0;
  if (!pointer || !gdk_surface_get_device_position(surface, pointer, &x, &y, nullptr)) {
    x = gtk_widget_get_width(host) / 2;
    y = gtk_widget_get_height(host) / 2;
  }
  auto* model = g_menu_new();
  auto* group = g_simple_action_group_new();
  for (size_t i = 0; i < rows.size(); ++i) {
    const auto& row = rows[i];
    auto name = "item" + std::to_string(i + 1);
    auto* action = row.checked.has_value()
        ? g_simple_action_new_stateful(name.c_str(), nullptr, g_variant_new_boolean(*row.checked))
        : g_simple_action_new(name.c_str(), nullptr);
    g_simple_action_set_enabled(action, row.enabled);
    g_action_map_add_action(G_ACTION_MAP(group), G_ACTION(action));
    g_object_unref(action);
    std::string label;
    for (char c : row.label) {
      if (c == '_') label += '_';
      label += c;
    }
    g_menu_append(model, label.c_str(), ("dncontext." + name).c_str());
  }
  auto* popup = gtk_popover_menu_new_from_model(G_MENU_MODEL(model));
  g_object_unref(model);
  gtk_widget_insert_action_group(popup, "dncontext", G_ACTION_GROUP(group));
  for (size_t i = 0; i < rows.size(); ++i) {
    auto name = "item" + std::to_string(i + 1);
    auto* action = g_action_map_lookup_action(G_ACTION_MAP(group), name.c_str());
    g_object_set_data(G_OBJECT(action), "selection", GSIZE_TO_POINTER(i + 1));
    g_signal_connect_object(action, "activate", G_CALLBACK(+[](GSimpleAction* sender, GVariant*, gpointer widget) {
      g_object_set_data(G_OBJECT(widget), "selection", g_object_get_data(G_OBJECT(sender), "selection"));
      gtk_popover_popdown(GTK_POPOVER(widget));
    }), popup, G_CONNECT_DEFAULT);
  }
  g_object_unref(group);
  // A render during tracking can remove the invoking editor.
  if (auto* previous = gtk_window_get_focus(GTK_WINDOW(host))) {
    auto* focus = new GWeakRef;
    g_weak_ref_init(focus, previous);
    g_object_set_data_full(G_OBJECT(popup), "previous-focus", focus, +[](gpointer data) {
      auto* ref = static_cast<GWeakRef*>(data);
      g_weak_ref_clear(ref);
      delete ref;
    });
  }
  gtk_widget_set_parent(popup, host);
  GdkRectangle point{static_cast<int>(x), static_cast<int>(y), 1, 1};
  gtk_popover_set_pointing_to(GTK_POPOVER(popup), &point);
  g_object_set_data_full(G_OBJECT(popup), "reply", new Reply(reply),
      +[](gpointer data) { delete static_cast<Reply*>(data); });
  // GTK may emit closed before action activation. Resolve after the event.
  g_signal_connect(popup, "closed", G_CALLBACK(+[](GtkPopover* menu, gpointer) {
    g_idle_add_full(G_PRIORITY_DEFAULT_IDLE, +[](gpointer data) -> gboolean {
      auto* widget = GTK_WIDGET(data);
      auto result = GPOINTER_TO_SIZE(g_object_get_data(G_OBJECT(widget), "selection"));
      auto owner = *static_cast<Reply*>(g_object_get_data(G_OBJECT(widget), "reply"));
      auto* parent = gtk_widget_get_parent(widget);
      auto* ref = static_cast<GWeakRef*>(g_object_get_data(G_OBJECT(widget), "previous-focus"));
      if (parent) gtk_widget_unparent(widget);
      if (ref && parent) {
        if (auto* previous = GTK_WIDGET(g_weak_ref_get(ref))) {
          if (gtk_widget_get_mapped(previous) && gtk_widget_get_root(previous) == GTK_ROOT(parent))
            gtk_widget_grab_focus(previous);
          g_object_unref(previous);
        }
      }
      owner->Success(static_cast<int64_t>(result));
      return G_SOURCE_REMOVE;
    }, g_object_ref(menu), g_object_unref);
  }), nullptr);
  gtk_popover_popup(GTK_POPOVER(popup));
#endif
}

void reset() {
  detach();
  commands.clear();
  queued.clear();
  if (waiting) std::exchange(waiting, {})->Success();
}
} // namespace

#ifdef _WIN32
extern "C" int dotnative_window_intercept_close(HWND host) {
  return host == primary && interceptClose();
}
extern "C" void dotnative_window_minimum(HWND host, MINMAXINFO* bounds) {
  if (host != primary || !bounds || !(minimumWidth || minimumHeight)) return;
  const auto size = minimumFrame(host);
  bounds->ptMinTrackSize.x = std::max(bounds->ptMinTrackSize.x, size.cx);
  bounds->ptMinTrackSize.y = std::max(bounds->ptMinTrackSize.y, size.cy);
}
extern "C" int dotnative_menu_key(MSG* message) {
  if (!accelerators || (message->message != WM_KEYDOWN && message->message != WM_SYSKEYDOWN))
    return 0;
  // TranslateAccelerator consumes the key even if its command handler does
  // nothing. Select the table before translation so XAML gets the original key.
  const bool editing = editorFocused && message->wParam < editorKeysToCheck.size() &&
                       editorKeysToCheck[message->wParam] && editorFocused(window);
  auto table = editing ? editorAccelerators : accelerators;
  return table && TranslateAcceleratorW(window, table, message);
}
extern "C" void dotnative_menu_refresh_history(HWND host) {
  if (!bar || host != window || !editorHistory) return;
  const int state = editorHistory(host, 0);
  for (size_t i = 0; i < commands.size(); ++i) {
    const auto& c = commands[i];
    if (!historyRole(c)) continue;
    const bool enabled = state < 0 ? c.enabled : (state & (c.role == "redo" ? 2 : 1)) != 0;
    EnableMenuItem(bar, static_cast<UINT>(base + i), MF_BYCOMMAND | (enabled ? MF_ENABLED : MF_GRAYED));
  }
}
extern "C" int dotnative_menu_command(size_t tag) {
  if (!bar || tag < base || tag - base >= commands.size()) return 0;
  invoke(tag - base);
  return 1;
}
#endif

extern "C" int dotnative_register_menu(void* handle) {
  try {
    auto registrar = dotnative::PluginRegistrar(handle);
#ifdef _WIN32
    primary = static_cast<HWND>(handle);
    minimumWidth = minimumHeight = 0;
#endif
    auto& settings = registrar.Channel("dotnative.desktop-window");
    settings.OnReset = [] { closeReply.reset(); deciding = false; };
#ifndef _WIN32
    // Registration precedes the renderer's shutdown signal handler.
    g_signal_connect(handle, "close-request", G_CALLBACK(+[](GtkWindow*, gpointer) -> gboolean {
      return interceptClose();
    }), nullptr);
#endif
    settings.Handle("nextClose", [](const Value&, Reply reply) {
      if (closeReply) { reply->Error("busy", "Close already has a listener"); return; }
      deciding = false;
      closeReply = reply;
      reply->OnCancel = [] { closeReply.reset(); };
    });
    settings.Handle("allowClose", [handle](const Value&, Reply reply) {
      if (!deciding) { reply->Error("invalid", "No pending close request"); return; }
      // Leave channel dispatch before running the application's shutdown handler.
#ifdef _WIN32
      if (!PostMessageW(static_cast<HWND>(handle), WM_CLOSE, 0, 0)) {
        reply->Error("unavailable", "Cannot post close request");
        return;
      }
      deciding = false;
#else
      g_idle_add_full(G_PRIORITY_DEFAULT, [](gpointer host) -> gboolean {
        if (deciding) {
          deciding = false;
          gtk_window_close(GTK_WINDOW(host));
        }
        return G_SOURCE_REMOVE;
      }, g_object_ref(handle), g_object_unref);
#endif
      reply->Success();
    });
    settings.Handle("configure", [handle](const Value& args, Reply reply) {
      const auto& fields = args.As<Value::Map>();
      const auto& title = fields.at("title").As<std::string>();
      const auto width = fields.at("minimumWidth").As<int64_t>();
      const auto height = fields.at("minimumHeight").As<int64_t>();
      if (title.find('\0') != std::string::npos || title.size() > 16384 ||
          width < 0 || width > 32767 || height < 0 || height > 32767)
        throw std::invalid_argument("Invalid window settings");
#ifdef _WIN32
      auto host = static_cast<HWND>(handle);
      if (!IsWindow(host) || !SetWindowTextW(host, wide(title).c_str()))
        throw std::runtime_error("Cannot update window title");
      minimumWidth = static_cast<int>(width);
      minimumHeight = static_cast<int>(height);
      RECT rect{};
      if (!IsIconic(host) && !IsZoomed(host) && GetWindowRect(host, &rect)) {
        const auto size = minimumFrame(host);
        const auto w = rect.right - rect.left, h = rect.bottom - rect.top;
        if (size.cx > w || size.cy > h)
          SetWindowPos(host, nullptr, 0, 0, std::max(w, size.cx), std::max(h, size.cy),
                       SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOZORDER);
      }
#else
      auto* host = GTK_WINDOW(handle);
      gtk_window_set_title(host, title.c_str());
      gtk_widget_set_size_request(GTK_WIDGET(host), width ? static_cast<int>(width) : -1,
                                  height ? static_cast<int>(height) : -1);
#endif
      reply->Success();
    });
    auto& channel = registrar.Channel("dotnative.desktop-menu");
    channel.OnReset = reset;
    channel.Handle("clear", [](const Value&, Reply reply) { reset(); reply->Success(); });
    channel.Handle("popup", [handle](const Value& value, Reply reply) {
      showContext(handle, value, reply);
    });
    channel.Handle("install", [handle](const Value& value, Reply reply) {
      reset();
      try {
        for (const auto& entry : value.As<Value::List>()) {
          const auto& row = entry.As<Value::Map>();
          commands.push_back({row.at("id").As<int64_t>(), row.at("group").As<std::string>(),
            row.at("label").As<std::string>(), row.at("key").As<std::string>(),
            row.at("role").As<std::string>(), row.at("shift").As<bool>(),
            row.at("option").As<bool>(), row.at("control").As<bool>(), row.at("enabled").As<bool>(),
            checkState(row)});
        }
        install(handle);
        reply->Success();
      } catch (...) { reset(); throw; }
    });
    channel.Handle("update", [](const Value& value, Reply reply) {
      for (const auto& entry : value.As<Value::List>()) {
        const auto& row = entry.As<Value::Map>();
        const auto id = row.at("id").As<int64_t>();
        for (size_t i = 0; i < commands.size(); ++i) {
          auto& c = commands[i];
          if (c.id != id) continue;
          c.enabled = row.at("enabled").As<bool>();
          if (c.checked.has_value()) c.checked = row.at("checked").As<bool>();
#ifdef _WIN32
          EnableMenuItem(bar, static_cast<UINT>(base + i), MF_BYCOMMAND | (c.enabled ? MF_ENABLED : MF_GRAYED));
          if (c.checked.has_value())
            CheckMenuItem(bar, static_cast<UINT>(base + i), MF_BYCOMMAND | (*c.checked ? MF_CHECKED : MF_UNCHECKED));
#else
          if (window) {
            auto* action = menuActions.at(i);
            g_simple_action_set_enabled(action, c.enabled || (editor && historyRole(c)));
            if (c.checked.has_value()) g_simple_action_set_state(action, g_variant_new_boolean(*c.checked));
          }
#endif
          break;
        }
      }
#ifdef _WIN32
      DrawMenuBar(window);
#endif
      reply->Success();
    });
    channel.Handle("next", [](const Value&, Reply reply) {
      if (waiting) reply->Error("busy", "Menu already has a listener");
      else if (!queued.empty()) {
        auto id = queued.front();
        queued.pop_front();
        reply->Success(id);
      } else {
        waiting = reply;
        reply->OnCancel = [] { waiting.reset(); };
      }
    });
    return 0;
  } catch (...) { return -1; }
}
