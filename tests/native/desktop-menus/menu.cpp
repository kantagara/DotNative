#include <DotNativePlugins.hpp>
#include <cassert>
#include <cstdio>
#include <gtk/gtk.h>

extern "C" int dotnative_register_menu(void *);
extern "C" int64_t menu_command(void);

static GtkWidget *find(GtkWidget *w, GType type) {
  if (g_type_is_a(G_OBJECT_TYPE(w), type)) return w;
  for (auto *c = gtk_widget_get_first_child(w); c; c = gtk_widget_get_next_sibling(c))
    if (auto *match = find(c, type)) return match;
  return nullptr;
}

static GtkWidget *checkIcon(GtkWidget *w) {
  if (g_str_equal(gtk_widget_get_css_name(w), "check")) return w;
  for (auto *c = gtk_widget_get_first_child(w); c; c = gtk_widget_get_next_sibling(c))
    if (auto *match = checkIcon(c)) return match;
  return nullptr;
}

static void settle() {
  auto deadline = g_get_monotonic_time() + 150000;
  do {
    g_main_context_iteration(nullptr, FALSE);
    g_usleep(1000);
  } while (g_get_monotonic_time() < deadline);
}

int main() {
  using dotnative::Value;
  gtk_init();
  auto *host = gtk_window_new();
  gtk_window_set_child(GTK_WINDOW(host), gtk_label_new("Checked menu test"));
  assert(dotnative_register_menu(host) == 0);
  auto &channel = dotnative::PluginRegistrar(host).Channel("dotnative.desktop-menu");
  uint64_t id = 0;
  auto &settings = dotnative::PluginRegistrar(host).Channel("dotnative.desktop-window");
  for (int size : {400, 220, 0}) {
    const auto title = "Édit ✔ " + std::to_string(size);
    settings.handlers.at("configure")(Value::Map{{"title", title}, {"minimumWidth", size},
                                                 {"minimumHeight", size / 2}},
                                       std::make_shared<dotnative::Reply>(++id));
    int w, h;
    gtk_widget_get_size_request(host, &w, &h);
    assert(title == gtk_window_get_title(GTK_WINDOW(host)));
    assert(w == (size ? size : -1) && h == (size ? size / 2 : -1));
  }
  puts("PASS GTK primary window title and minimum size");
  auto send = [&](const char *method, Value value = {}) {
    channel.handlers.at(method)(value, std::make_shared<dotnative::Reply>(++id));
  };
  send("install", Value::List{Value::Map{
      {"id", 7}, {"group", "View"}, {"label", "Status"}, {"key", ""}, {"role", ""},
      {"shift", false}, {"control", false}, {"option", false}, {"enabled", true}, {"checked", false}}});
  gtk_window_present(GTK_WINDOW(host));
  settle();
  auto *bar = find(host, GTK_TYPE_POPOVER_MENU_BAR);
  assert(bar);
  auto *popup = find(bar, GTK_TYPE_POPOVER);
  assert(popup);
  gtk_popover_popup(GTK_POPOVER(popup));
  settle();
  auto *icon = checkIcon(popup);
  assert(icon && gtk_widget_get_mapped(icon));
  assert(!(gtk_widget_get_state_flags(icon) & GTK_STATE_FLAG_CHECKED));
  send("next");
  assert(gtk_widget_activate_action(host, "dnmenu.item0", nullptr));
  assert(menu_command() == 7);
  for (bool marked : {true, false}) {
    send("update", Value::List{Value::Map{{"id", 7}, {"enabled", !marked}, {"checked", marked}}});
    settle();
    assert(icon == checkIcon(popup) && gtk_widget_get_mapped(icon));
    assert(gtk_widget_is_sensitive(icon) == !marked);
    assert(bool(gtk_widget_get_state_flags(icon) & GTK_STATE_FLAG_CHECKED) == marked);
  }
  gtk_popover_popdown(GTK_POPOVER(popup));
  auto* anchor = gtk_entry_new();
  auto* parent = GTK_BOX(gtk_window_get_child(GTK_WINDOW(host)));
  gtk_box_append(parent, anchor);
  settle();
  assert(gtk_widget_grab_focus(anchor));
  auto* previousFocus = gtk_window_get_focus(GTK_WINDOW(host));
  for (bool select : {true, false}) {
    send("popup", Value::List{
      Value::Map{{"label", "Disabled"}, {"enabled", false}},
      Value::Map{{"label", "Pin ✔"}, {"enabled", true}, {"checked", true}}});
    settle();
    auto *context = gtk_widget_get_last_child(host);
    assert(GTK_IS_POPOVER_MENU(context) && gtk_widget_get_mapped(context));
    assert(gtk_widget_get_state_flags(checkIcon(context)) & GTK_STATE_FLAG_CHECKED);
    if (select) assert(gtk_widget_activate_action(context, "dncontext.item2", nullptr));
    else gtk_popover_popdown(GTK_POPOVER(context));
    settle();
    assert(menu_command() == (select ? 2 : 0));
    assert(previousFocus && gtk_window_get_focus(GTK_WINDOW(host)) == previousFocus);
    assert(bar == find(host, GTK_TYPE_POPOVER_MENU_BAR));
  }
  gtk_box_remove(parent, anchor);
  puts("PASS GTK context command, dismissal and focus return");
  send("clear");
  assert(!find(host, GTK_TYPE_POPOVER_MENU_BAR));
  {
    auto shortcut = [](int id, const char* key, bool control, bool shift) {
      return Value::Map{{"id", id}, {"group", "View"}, {"label", "Shortcut"}, {"key", key},
                        {"role", ""}, {"control", control}, {"option", false}, {"shift", shift},
                        {"enabled", true}};
    };
    send("install", Value::List{shortcut(10, "\x1b", false, false), shortcut(11, "\t", true, true),
                                 shortcut(12, "s", true, false), shortcut(13, "s", false, false)});
    auto* controllers = gtk_widget_observe_controllers(host);
    auto press = [&](guint key, int state) {
      for (guint i = 0; i < g_list_model_get_n_items(controllers); ++i) {
        auto* c = GTK_EVENT_CONTROLLER(g_list_model_get_item(controllers, i));
        gboolean handled = FALSE;
        if (GTK_IS_EVENT_CONTROLLER_KEY(c) && gtk_event_controller_get_propagation_phase(c) == GTK_PHASE_CAPTURE)
          g_signal_emit_by_name(c, "key-pressed", key, 0u, state, &handled);
        g_object_unref(c);
        if (handled) return true;
      }
      return false;
    };
    gtk_window_set_focus(GTK_WINDOW(host), nullptr);
    assert(!press(GDK_KEY_Tab, 0) && !press(GDK_KEY_ISO_Left_Tab, GDK_SHIFT_MASK));
    send("next");
    assert(press(GDK_KEY_Escape, 0) && menu_command() == 10);
    send("next");
    assert(press(GDK_KEY_ISO_Left_Tab, GDK_CONTROL_MASK | GDK_SHIFT_MASK) && menu_command() == 11);
    auto* input = gtk_entry_new();
    auto* second = gtk_entry_new();
    auto* container = GTK_BOX(gtk_window_get_child(GTK_WINDOW(host)));
    gtk_box_append(container, input);
    gtk_box_append(container, second);
    assert(gtk_widget_grab_focus(input));
    assert(!press(GDK_KEY_Escape, 0) && !press(GDK_KEY_s, 0));
    assert(!press(GDK_KEY_ISO_Left_Tab, GDK_CONTROL_MASK | GDK_SHIFT_MASK));
    send("next");
    assert(press(GDK_KEY_s, GDK_CONTROL_MASK) && menu_command() == 12);
    assert(gtk_widget_child_focus(GTK_WIDGET(container), GTK_DIR_TAB_FORWARD));
    assert(gtk_widget_is_ancestor(gtk_window_get_focus(GTK_WINDOW(host)), second));
    assert(gtk_widget_child_focus(GTK_WIDGET(container), GTK_DIR_TAB_BACKWARD));
    assert(gtk_widget_is_ancestor(gtk_window_get_focus(GTK_WINDOW(host)), input));
    g_object_unref(controllers);
    send("clear");
    puts("PASS GTK Escape, Ctrl+Shift+Tab, editor precedence and Tab traversal");
  }
  {
    auto history = [](int id, const char* role) {
      return Value::Map{{"id", id}, {"group", "Edit"}, {"label", role}, {"key", ""},
                        {"role", role}, {"control", false}, {"option", false}, {"shift", false},
                        {"enabled", false}};
    };
    send("install", Value::List{history(30, "undo"), history(31, "redo")});
    auto* box = GTK_BOX(gtk_window_get_child(GTK_WINDOW(host)));
    auto* entry = gtk_entry_new();
    gtk_box_append(box, entry);
    assert(gtk_widget_grab_focus(entry));
    g_signal_emit_by_name(gtk_window_get_focus(GTK_WINDOW(host)), "insert-at-cursor", "abc");
    settle();
    assert(gtk_widget_activate_action(host, "dnmenu.item0", nullptr));
    assert(g_str_equal(gtk_editable_get_text(GTK_EDITABLE(entry)), ""));
    assert(gtk_widget_activate_action(host, "dnmenu.item1", nullptr));
    assert(g_str_equal(gtk_editable_get_text(GTK_EDITABLE(entry)), "abc"));
    auto* view = gtk_text_view_new();
    gtk_box_append(box, view);
    auto* buffer = gtk_text_view_get_buffer(GTK_TEXT_VIEW(view));
    gtk_text_buffer_set_enable_undo(buffer, TRUE);
    assert(gtk_widget_grab_focus(view));
    gtk_text_buffer_insert_at_cursor(buffer, "written", -1);
    auto* popup = find(find(host, GTK_TYPE_POPOVER_MENU_BAR), GTK_TYPE_POPOVER);
    gtk_popover_popup(GTK_POPOVER(popup));
    settle();
    assert(gtk_widget_activate_action(host, "dnmenu.item0", nullptr));
    assert(gtk_text_buffer_get_char_count(buffer) == 0);
    gtk_popover_popdown(GTK_POPOVER(popup));
    settle();
    assert(gtk_widget_activate_action(host, "dnmenu.item1", nullptr));
    assert(gtk_text_buffer_get_char_count(buffer) == 7);
    send("clear");
    puts("PASS GTK native entry and multiline undo and redo with disabled document history");
  }
  bool closed = false;
  g_signal_connect(host, "close-request", G_CALLBACK(+[](GtkWindow*, gpointer data) -> gboolean {
    *static_cast<bool*>(data) = true;
    return TRUE;
  }), &closed);
  for (int i = 0; i < 2; ++i) {
    settings.handlers.at("nextClose")({}, std::make_shared<dotnative::Reply>(++id));
    gtk_window_close(GTK_WINDOW(host));
    gtk_window_close(GTK_WINDOW(host));
    assert(!closed);
  }
  settings.handlers.at("allowClose")({}, std::make_shared<dotnative::Reply>(++id));
  settle();
  assert(closed);
  puts("PASS GTK close veto, repeated request and approval");
  gtk_window_destroy(GTK_WINDOW(host));
  puts("PASS GTK action, checked and enabled deltas in mapped popup, clear");
}
