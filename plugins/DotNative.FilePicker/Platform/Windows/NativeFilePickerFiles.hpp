#pragma once
#include "DotNative.FilePicker.Contracts.g.hpp"
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>
namespace dotnative_file_picker {
// File and stream handle tables behind the generated FilePickerApi. Methods throw
// std::runtime_error; the plugin reports them as `file_access_failed`.
class Files {
  struct File { std::filesystem::path path; std::string name; int64_t length; };
  std::map<int64_t,File> files;
  std::map<int64_t,std::unique_ptr<std::ifstream>> streams;
  int64_t next=0;
  int64_t Id() { if(next==INT64_MAX||files.size()+streams.size()>=256) throw std::runtime_error("File picker resource limit reached"); return ++next; }
public:
  DotNative::FilePicker::FilePickerSelection Add(const std::filesystem::path& path) {
    std::error_code ec; if(!std::filesystem::is_regular_file(path,ec)||ec) throw std::runtime_error("Selected path is not a readable local file");
    auto size=std::filesystem::file_size(path,ec); if(ec||size>uint64_t(INT64_MAX)) throw std::runtime_error("Cannot read selected file metadata");
    auto id=Id();auto name=path.filename().u8string(); files.emplace(id,File{path,std::string(name.begin(),name.end()),int64_t(size)});
    return DotNative::FilePicker::FilePickerSelection{id,files.at(id).name,files.at(id).length};
  }
  int64_t OpenRead(int64_t id) {
    auto it=files.find(id);if(it==files.end())throw std::runtime_error("Selected file was released");
    auto stream=std::make_unique<std::ifstream>(it->second.path,std::ios::binary);if(!*stream)throw std::runtime_error("Cannot open selected file");
    auto sid=Id();streams.emplace(sid,std::move(stream));return sid;
  }
  std::vector<uint8_t> Read(int64_t id,int32_t count) {
    auto it=streams.find(id);if(it==streams.end())throw std::runtime_error("File stream is closed");
    if(count<1||count>65536)throw std::runtime_error("Invalid file read length");
    std::vector<uint8_t> bytes(static_cast<std::size_t>(count), uint8_t{});it->second->read(reinterpret_cast<char*>(bytes.data()),std::streamsize(bytes.size()));bytes.resize(size_t(it->second->gcount()));return bytes;
  }
  void CloseStream(int64_t id){streams.erase(id);}
  void ReleaseFile(int64_t id){files.erase(id);}
  void Reset(){streams.clear();files.clear();}
};
}
