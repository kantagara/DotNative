#include <gtk/gtk.h>
#include <DotNativePlugins.hpp>
#include "DotNative.FilePicker.Contracts.g.hpp"
#include "NativeFilePickerFiles.hpp"
#include <memory>
#include <variant>
#include <string>
namespace {
using DotNative::FilePicker::FilePickerSelection;
using Single = dotnative::Completer<std::optional<FilePickerSelection>>;
using Selections = std::vector<FilePickerSelection>;
using Many = dotnative::Completer<Selections>;
struct LocalPath {
  std::shared_ptr<dotnative::Reply> reply;
  bool folder;
  std::string name{};
  std::vector<std::string> extensions{};
  void OnCancel(std::function<void()> fn) const { reply->OnCancel=std::move(fn); }
  void Failure(const std::string& code,const std::string& message) const { reply->Error(code,message); }
};
struct PickResult {
  std::variant<Single,Many,LocalPath> reply;
  bool folder() const { auto* path=std::get_if<LocalPath>(&reply); return path && path->folder; }
  bool ReturnPath(const std::filesystem::path& path) const {
    auto* local=std::get_if<LocalPath>(&reply);
    if(!local)return false;
    auto bytes=path.u8string();
    local->reply->Success(std::string(bytes.begin(),bytes.end()));
    return true;
  }
  bool multiple() const { return std::holds_alternative<Many>(reply); }
  void OnCancel(std::function<void()> fn) const { std::visit([&](auto& r){r.OnCancel(fn);},reply); }
  void Failure(const std::string& code,const std::string& message) const { std::visit([&](auto& r){r.Failure(code,message);},reply); }
  void Success(const Selections& files) const {
    if(auto* path=std::get_if<LocalPath>(&reply))path->reply->Success();
    else if(multiple())std::get<Many>(reply).Success(files);
    else if(files.empty())std::get<Single>(reply).Success(std::nullopt);
    else std::get<Single>(reply).Success(files.front());
  }
};
struct State;
struct Pick { std::shared_ptr<State> state; GtkFileChooserNative* dialog; int64_t operation; PickResult result; };
struct State { dotnative_file_picker::Files files; Pick* active=nullptr; GtkWindow* parent=nullptr; };
void Finish(Pick* pick, int response) {
 auto state=pick->state; auto* dialog=pick->dialog; auto result=pick->result;
 if(state->active==pick) {
   state->active=nullptr;
   if(response==GTK_RESPONSE_ACCEPT) {
     GListModel* model=gtk_file_chooser_get_files(GTK_FILE_CHOOSER(dialog));
     Selections selected;
     try {
       const auto count=g_list_model_get_n_items(model);
       selected.reserve(count);
       for(guint i=0;i<count;++i){
         auto* item=G_FILE(g_list_model_get_item(model,i));
         std::unique_ptr<char,decltype(&g_free)> path(g_file_get_path(item),g_free);
         g_object_unref(item);
         if(!path)throw std::runtime_error("The selected item is not a local file.");
         if(!result.ReturnPath(path.get()))selected.push_back(state->files.Add(std::filesystem::path(path.get())));
       }
       if(!std::holds_alternative<LocalPath>(result.reply))result.Success(selected);
       else if(!count)result.Success({});
     } catch(const std::exception& e){
       for(auto& file:selected)state->files.ReleaseFile(file.handle);
       result.Failure("file_access_failed",e.what());
     }
     g_object_unref(model);
   } else result.Success({});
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
  void pick(int64_t operation, Single result) override { choose(operation, PickResult{result}); }
  void pickMany(int64_t operation, Many result) override { choose(operation, PickResult{result}); }
  void choose(int64_t operation, PickResult result) {
   if(state->active){result.Failure("busy","A file picker is already open.");return;}
   if(!state->parent){result.Failure("unavailable","No active desktop window.");return;}
   auto* local = std::get_if<LocalPath>(&result.reply);
   const bool save = local && !local->name.empty();
   auto* dialog = gtk_file_chooser_native_new(
       save ? "Save As" : result.folder() ? "Select folder" : result.multiple() ? "Select files" : "Select a file",
       state->parent, save ? GTK_FILE_CHOOSER_ACTION_SAVE :
       result.folder() ? GTK_FILE_CHOOSER_ACTION_SELECT_FOLDER : GTK_FILE_CHOOSER_ACTION_OPEN,
       save ? "Save" : "Open", "Cancel");
   if (save) gtk_file_chooser_set_current_name(GTK_FILE_CHOOSER(dialog), local->name.c_str());
   if (local && !local->extensions.empty()) {
     auto* filter = gtk_file_filter_new();
     gtk_file_filter_set_name(filter, "Supported files");
     for (auto& ext : local->extensions) gtk_file_filter_add_suffix(filter, ext.c_str());
     gtk_file_chooser_add_filter(GTK_FILE_CHOOSER(dialog), filter);
     g_object_unref(filter);
   }
   gtk_file_chooser_set_select_multiple(GTK_FILE_CHOOSER(dialog),result.multiple());
   auto* pick=new Pick{state,dialog,operation,result};state->active=pick;
   auto st=state;
   result.OnCancel([st,pick]{ if(st->active==pick){st->active=nullptr;gtk_native_dialog_hide(GTK_NATIVE_DIALOG(pick->dialog));g_object_unref(pick->dialog);} });
   g_signal_connect_data(dialog,"response",G_CALLBACK(Response),pick,DestroyPick,G_CONNECT_DEFAULT);
   gtk_native_dialog_show(GTK_NATIVE_DIALOG(dialog));
  }
  void cancelPick(int64_t operation, dotnative::Completer<void> result) override {
   if(state->active&&state->active->operation==operation){auto* pick=state->active;state->active=nullptr;pick->result.Success({});gtk_native_dialog_hide(GTK_NATIVE_DIALOG(pick->dialog));g_object_unref(pick->dialog);}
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
 auto picker=std::make_shared<Picker>(state);
 DotNative::FilePicker::RegisterFilePickerApi(registrar,picker);
 registrar.Channel("dotnative.file-picker.paths").Handle("choose",
   [picker](const dotnative::Value& value, std::shared_ptr<dotnative::Reply> reply){
     picker->choose(0,PickResult{LocalPath{reply,value.As<bool>()}});
   });
 registrar.Channel("dotnative.file-picker.paths").Handle("chooseFile",
   [picker](const dotnative::Value& value, std::shared_ptr<dotnative::Reply> reply){
     const auto& options = value.As<dotnative::Value::Map>();
     LocalPath request{reply, false};
     request.name = options.at("name").As<std::string>();
     for (const auto& ext : options.at("extensions").As<dotnative::Value::List>())
       request.extensions.push_back(ext.As<std::string>());
     picker->choose(0, PickResult{std::move(request)});
   });
 auto& channel=registrar.Channel(DotNative::FilePicker::FilePickerApiContract.name,DotNative::FilePicker::FilePickerApiContract.version);
 channel.OnReset=[state]{ if(state->active){auto* pick=state->active;state->active=nullptr;gtk_native_dialog_hide(GTK_NATIVE_DIALOG(pick->dialog));g_object_unref(pick->dialog);}state->files.Reset(); };
}
