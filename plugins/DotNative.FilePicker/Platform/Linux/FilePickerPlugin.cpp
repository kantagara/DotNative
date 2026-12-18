#include <gtk/gtk.h>
#include <DotNativePlugins.hpp>
#include "DotNative.FilePicker.Contracts.g.hpp"
#include "NativeFilePickerFiles.hpp"
#include <memory>
#include <string>
namespace {
using DotNative::FilePicker::FilePickerSelection;
using PickResult = dotnative::Completer<std::optional<FilePickerSelection>>;
struct State;
struct Pick { std::shared_ptr<State> state; GtkFileChooserNative* dialog; int64_t operation; PickResult result; };
struct State { dotnative_file_picker::Files files; Pick* active=nullptr; GtkWindow* parent=nullptr; };
void Finish(Pick* pick, int response) {
 auto state=pick->state; auto* dialog=pick->dialog; auto result=pick->result;
 if(state->active==pick) {
   state->active=nullptr;
   if(response==GTK_RESPONSE_ACCEPT) {
     GFile* file=gtk_file_chooser_get_file(GTK_FILE_CHOOSER(dialog));
     char* path=file?g_file_get_path(file):nullptr;
     if(path) { try { result.Success(state->files.Add(std::filesystem::path(path))); } catch(const std::exception& e) { result.Failure("file_access_failed",e.what()); } }
     else result.Failure("unsupported_provider","The selected item is not a local file.");
     g_free(path); if(file)g_object_unref(file);
   } else result.Success(std::nullopt);
 }
 gtk_native_dialog_hide(GTK_NATIVE_DIALOG(dialog)); g_object_unref(dialog);
}
void Response(GtkNativeDialog*, int response, gpointer data) { Finish(static_cast<Pick*>(data),response); }
void DestroyPick(gpointer data,GClosure*) { delete static_cast<Pick*>(data); }
// Implements the generated FilePickerApi (DotNative.FilePicker.Contracts.g.hpp, generated from FilePickerContract.cs).
// Everything runs on the GTK main thread; file I/O is short and stays inline.
class Picker final : public DotNative::FilePicker::FilePickerApi {
  std::shared_ptr<State> state;
  template <class T, class F> static void Guarded(const dotnative::Completer<T>& result, F&& work) {
    try { work(); } catch(const std::exception& e) { result.Failure("file_access_failed",e.what()); }
  }
public:
  explicit Picker(std::shared_ptr<State> s) : state(std::move(s)) {}
  void pick(int64_t operation, PickResult result) override {
   if(state->active){result.Failure("busy","A file picker is already open.");return;}
   if(!state->parent){result.Failure("unavailable","No active desktop window.");return;}
   auto* dialog=gtk_file_chooser_native_new("Select a file",state->parent,GTK_FILE_CHOOSER_ACTION_OPEN,"Open","Cancel");
   gtk_file_chooser_set_select_multiple(GTK_FILE_CHOOSER(dialog),FALSE);
   auto* pick=new Pick{state,dialog,operation,result};state->active=pick;
   auto st=state;
   result.OnCancel([st,pick]{ if(st->active==pick){st->active=nullptr;gtk_native_dialog_hide(GTK_NATIVE_DIALOG(pick->dialog));g_object_unref(pick->dialog);} });
   g_signal_connect_data(dialog,"response",G_CALLBACK(Response),pick,DestroyPick,G_CONNECT_DEFAULT);
   gtk_native_dialog_show(GTK_NATIVE_DIALOG(dialog));
  }
  void cancelPick(int64_t operation, dotnative::Completer<void> result) override {
   if(state->active&&state->active->operation==operation){auto* pick=state->active;state->active=nullptr;pick->result.Success(std::nullopt);gtk_native_dialog_hide(GTK_NATIVE_DIALOG(pick->dialog));g_object_unref(pick->dialog);}
   result.Success();
  }
  void openRead(int64_t handle, dotnative::Completer<int64_t> result) override { Guarded(result,[&]{result.Success(state->files.OpenRead(handle));}); }
  void read(int64_t handle, int32_t count, dotnative::Completer<std::vector<uint8_t>> result) override { Guarded(result,[&]{result.Success(state->files.Read(handle,count));}); }
  void closeStream(int64_t handle, dotnative::Completer<void> result) override { state->files.CloseStream(handle); result.Success(); }
  void releaseFile(int64_t handle, dotnative::Completer<void> result) override { state->files.ReleaseFile(handle); result.Success(); }
};
}
void FilePickerPlugin(const dotnative::PluginRegistrar& registrar) {
 auto state=std::make_shared<State>(); state->parent=static_cast<GtkWindow*>(registrar.NativeWindow());
 DotNative::FilePicker::RegisterFilePickerApi(registrar,std::make_shared<Picker>(state));
 auto& channel=registrar.Channel(DotNative::FilePicker::FilePickerApiContract.name,DotNative::FilePicker::FilePickerApiContract.version);
 channel.OnReset=[state]{ if(state->active){auto* pick=state->active;state->active=nullptr;gtk_native_dialog_hide(GTK_NATIVE_DIALOG(pick->dialog));g_object_unref(pick->dialog);}state->files.Reset(); };
}
