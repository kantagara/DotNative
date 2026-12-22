#define NOMINMAX
#include <windows.h>
#include <shobjidl.h>
#include <DotNativePlugins.hpp>
#include "DotNative.FilePicker.Contracts.g.hpp"
#include "NativeFilePickerFiles.hpp"
#include <memory>
#include <variant>
#include <string>
#pragma comment(lib,"ole32.lib")
#pragma comment(lib,"uuid.lib")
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
struct State { dotnative_file_picker::Files files; HWND parent=nullptr; bool picking=false; int64_t operation=0; };
// Implements the generated FilePickerApi (DotNative.FilePicker.Contracts.g.hpp, generated from FilePickerContract.cs).
// IFileDialog::Show is modal on the renderer thread, so a pick completes before it returns.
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
   auto state=this->state;
   if(state->picking){result.Failure("busy","A file picker is already open.");return;}
   if(!state->parent||!IsWindow(state->parent)){result.Failure("unavailable","No active desktop window.");return;}
   state->picking=true;state->operation=operation;
   auto finish=[state]{state->picking=false;state->operation=0;};
   result.OnCancel(finish);
   const auto init=CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);
   const bool uninit=SUCCEEDED(init);
   if(FAILED(init)&&init!=RPC_E_CHANGED_MODE){finish();result.Failure("unavailable","Cannot initialize the Windows file dialog.");return;}
   auto* local = std::get_if<LocalPath>(&result.reply);
   const bool save = local && !local->name.empty();
   IFileDialog* dialog = nullptr;
   HRESULT hr = CoCreateInstance(save ? CLSID_FileSaveDialog : CLSID_FileOpenDialog,
       nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&dialog));
   if(SUCCEEDED(hr)){
     FILEOPENDIALOGOPTIONS options{};hr=dialog->GetOptions(&options);
     if(SUCCEEDED(hr))hr=dialog->SetOptions(options|FOS_FORCEFILESYSTEM|
         (save ? FOS_OVERWRITEPROMPT | FOS_PATHMUSTEXIST : result.folder()?FOS_PICKFOLDERS:FOS_FILEMUSTEXIST)|
         (result.multiple()?FOS_ALLOWMULTISELECT:0));
     if(SUCCEEDED(hr))hr=dialog->SetTitle(save ? L"Save As" : result.folder()?L"Select folder":result.multiple()?L"Select files":L"Select a file");
     if (SUCCEEDED(hr) && save)
       hr = dialog->SetFileName(std::filesystem::u8path(local->name).c_str());
     std::wstring pattern;
     if (SUCCEEDED(hr) && local && !local->extensions.empty()) {
       for (auto& ext : local->extensions) {
         if (!pattern.empty()) pattern += L";";
         pattern += L"*." + std::wstring(ext.begin(), ext.end());
       }
       COMDLG_FILTERSPEC filter{L"Supported files", pattern.c_str()};
       hr = dialog->SetFileTypes(1, &filter);
     }
     if(SUCCEEDED(hr))hr=dialog->Show(state->parent);
     if(hr==HRESULT_FROM_WIN32(ERROR_CANCELLED)){finish();result.Success({});}
     else if(SUCCEEDED(hr)){
       IShellItemArray* items=nullptr;
       DWORD count=1;
       if (!save) {
         IFileOpenDialog* open = nullptr;
         hr = dialog->QueryInterface(IID_PPV_ARGS(&open));
         if (SUCCEEDED(hr)) {
           hr = open->GetResults(&items);
           open->Release();
         }
         if(SUCCEEDED(hr))hr=items->GetCount(&count);
       }
       Selections selected;
       try{
         if(FAILED(hr)||!count)throw std::runtime_error("No selected files.");
         selected.reserve(count);
         for(DWORD i=0;i<count;++i){
           IShellItem* item=nullptr;
           hr=save ? dialog->GetResult(&item) : items->GetItemAt(i,&item);
           PWSTR raw=nullptr;
           if(SUCCEEDED(hr)){hr=item->GetDisplayName(SIGDN_FILESYSPATH,&raw);item->Release();}
           std::unique_ptr<wchar_t,decltype(&CoTaskMemFree)> path(raw,CoTaskMemFree);
           if(FAILED(hr)||!path)throw std::runtime_error("Windows could not return a file path.");
           if(!result.ReturnPath(path.get()))selected.push_back(state->files.Add(std::filesystem::path(path.get())));
         }
         if(!std::holds_alternative<LocalPath>(result.reply))result.Success(selected);
       else if(!count)result.Success({});
       }catch(const std::exception& e){
         for(auto& file:selected)state->files.ReleaseFile(file.handle);
         result.Failure("file_access_failed",e.what());
       }
       if(items)items->Release();
       finish();
     } else {finish();result.Failure("picker_failed","Windows could not open the file dialog.");}
     dialog->Release();
   }else{finish();result.Failure("picker_failed","Windows could not create the file dialog.");}
   if(uninit)CoUninitialize();
  }
  void cancelPick(int64_t operation, dotnative::Completer<void> result) override {
   // IFileDialog::Show is modal on the renderer thread. Its own native Cancel
   // button always completes the original request; the managed token observes
   // cancellation after the modal call returns and releases any late selection.
   (void)operation;result.Success();
  }
  void openRead(int64_t handle, dotnative::Completer<int64_t> result) override { Guarded(result,[&]{result.Success(state->files.OpenRead(handle));}); }
  void read(int64_t handle, int32_t count, dotnative::Completer<std::vector<uint8_t>> result) override { Guarded(result,[&]{result.Success(state->files.Read(handle,count));}); }
  void closeStream(int64_t handle, dotnative::Completer<void> result) override { state->files.CloseStream(handle); result.Success(); }
  void releaseFile(int64_t handle, dotnative::Completer<void> result) override { state->files.ReleaseFile(handle); result.Success(); }
};
}
void FilePickerPlugin(const dotnative::PluginRegistrar& registrar) {
 auto state=std::make_shared<State>();state->parent=static_cast<HWND>(registrar.NativeWindow());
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
 channel.OnReset=[state]{state->picking=false;state->files.Reset();};
}
