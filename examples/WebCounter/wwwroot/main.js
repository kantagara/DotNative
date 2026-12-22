import { dotnet } from "./_framework/dotnet.js";
import { mount } from "./dom.js";
import * as picker from "./dotnative.file-picker.js";

const runtime = await dotnet.create();
runtime.setModuleImports("dotnative.file-picker", picker);
await mount(runtime, document.querySelector("main"));
