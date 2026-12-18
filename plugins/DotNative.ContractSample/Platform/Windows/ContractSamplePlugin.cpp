#include <DotNativePlugins.hpp>

#include "ContractSampleImpl.hpp"

#include <memory>

void ContractSamplePlugin(const dotnative::PluginRegistrar &registrar) {
  // Keeps the implementation alive for the process; registration runs once on the UI thread.
  static auto implementation = std::make_shared<DotNative::ContractSample::ContractSampleImpl>();
  DotNative::ContractSample::SampleHost::Register(registrar);
  DotNative::ContractSample::RegisterSampleApi(registrar, implementation);
}
