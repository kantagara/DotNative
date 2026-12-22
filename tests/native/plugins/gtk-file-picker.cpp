// Exercise native chooser state without selecting or modifying a user's files.
#include "../../../plugins/DotNative.FilePicker/Platform/Linux/FilePickerPlugin.cpp"
#include <cassert>
#include <iostream>

extern "C" int32_t dotnative_register_channel(uint32_t, void (*)(const uint8_t*, size_t)) { return 0; }
extern "C" int32_t dotnative_plugin_reply(const uint8_t*, size_t) { return 0; }

int main() {
  gtk_init();
  auto state = std::make_shared<State>();
  state->parent = GTK_WINDOW(gtk_window_new());
  Picker picker(state);
  for (const std::string name : {"Ž.txt", ""}) {
    auto reply = std::make_shared<dotnative::Reply>(1);
    picker.choose(0, PickResult{LocalPath{reply, false, name, {"txt"}}});
    assert(state->active);
    auto* chooser = GTK_FILE_CHOOSER(state->active->dialog);
    assert(gtk_file_chooser_get_action(chooser) ==
           (name.empty() ? GTK_FILE_CHOOSER_ACTION_OPEN : GTK_FILE_CHOOSER_ACTION_SAVE));
    if (!name.empty()) {
      auto* current = gtk_file_chooser_get_current_name(chooser);
      assert(current && name == current);
      g_free(current);
    }
    auto* filters = gtk_file_chooser_get_filters(chooser);
    assert(g_list_model_get_n_items(filters) == 1);
    auto* filter = GTK_FILTER(g_list_model_get_item(filters, 0));
    auto* info = g_file_info_new();
    g_file_info_set_display_name(info, "example.TXT");
    assert(gtk_filter_match(filter, info));
    g_file_info_set_display_name(info, "example.pdf");
    assert(!gtk_filter_match(filter, info));
    g_object_unref(info);
    g_object_unref(filter);
    g_object_unref(filters);
    reply->Cancel();
    assert(!state->active);
  }
  gtk_window_destroy(state->parent);
  std::cout << "PASS GTK filtered open, Save As, Unicode name and cancellation\n";
}
