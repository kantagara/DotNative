#define NOMINMAX
#include <windows.h>
#include <shobjidl.h>
#include <DotNativePlugins.hpp>
#include "DotNative.FilePicker.Contracts.g.hpp"
#include "NativeFilePickerFiles.hpp"
#include <memory>
#include <string>
#pragma comment(lib,"ole32.lib")
#pragma comment(lib,"uuid.lib")
namespace {
using DotNative::FilePicker::FilePickerSelection;
using PickResult = dotnative::Completer<std::optional<FilePickerSelection>>;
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
  void pick(int64_t operation, PickResult result) override {
   auto state=this->state;
   if(state->picking){result.Failure("busy","A file picker is already open.");return;}
   if(!state->parent||!IsWindow(state->parent)){result.Failure("unavailable","No active desktop window.");return;}
   state->picking=true;state->operation=operation;
   auto finish=[state]{state->picking=false;state->operation=0;};
   result.OnCancel(finish);
   const auto init=CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);
   const bool uninit=SUCCEEDED(init);
   if(FAILED(init)&&init!=RPC_E_CHANGED_MODE){finish();result.Failure("unavailable","Cannot initialize the Windows file dialog.");return;}
   IFileOpenDialog* dialog=nullptr;HRESULT hr=CoCreateInstance(CLSID_FileOpenDialog,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&dialog));
   if(SUCCEEDED(hr)){
     FILEOPENDIALOGOPTIONS options{};hr=dialog->GetOptions(&options);
     if(SUCCEEDED(hr))hr=dialog->SetOptions(options|FOS_FORCEFILESYSTEM|FOS_FILEMUSTEXIST);
     if(SUCCEEDED(hr))hr=dialog->SetTitle(L"Select a file");
     if(SUCCEEDED(hr))hr=dialog->Show(state->parent);
     if(hr==HRESULT_FROM_WIN32(ERROR_CANCELLED)){finish();result.Success(std::nullopt);}
     else if(SUCCEEDED(hr)){
       IShellItem* item=nullptr;hr=dialog->GetResult(&item);PWSTR path=nullptr;
       if(SUCCEEDED(hr))hr=item->GetDisplayName(SIGDN_FILESYSPATH,&path);
       if(SUCCEEDED(hr)&&path){try{result.Success(state->files.Add(std::filesystem::path(path)));}catch(const std::exception& e){result.Failure("file_access_failed",e.what());}}
       else result.Failure("file_access_failed","Windows could not return the selected file path.");
       if(path)CoTaskMemFree(path);if(item)item->Release();finish();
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
 DotNative::FilePicker::RegisterFilePickerApi(registrar,std::make_shared<Picker>(state));
 auto& channel=registrar.Channel(DotNative::FilePicker::FilePickerApiContract.name,DotNative::FilePicker::FilePickerApiContract.version);
 channel.OnReset=[state]{state->picking=false;state->files.Reset();};
}
