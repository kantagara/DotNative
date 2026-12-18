using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace DotNative.Contracts
{
    /// <summary>A generated file, relative to the plugin project directory ('/' separators).</summary>
    public sealed record GeneratedFile(string RelativePath, string Content);

    /// <summary>What an emitter may know about the plugin project it generates for.</summary>
    public sealed class NativeEmitContext
    {
        public NativeEmitContext(
            string projectDirectory,
            string? kotlinPackage,
            Func<string, bool> directoryExists,
            string pluginName = "Plugin"
        )
        {
            ProjectDirectory = projectDirectory;
            KotlinPackage = kotlinPackage;
            DirectoryExists = directoryExists;
            PluginName = pluginName;
        }

        /// <summary>
        /// The plugin's name (its .csproj file name without extension, for example "DotNative.Share").
        /// Generated files are named after it, because an app compiles the native sources of every
        /// plugin into one Swift module / Kotlin package / C++ link, where two files called
        /// "Contracts.g.swift" are an error.
        /// </summary>
        public string PluginName { get; }

        /// <summary>
        /// The project-relative path of a generated file: <c>{directory}/{PluginName}.Contracts.g.{extension}</c>.
        /// </summary>
        public string GeneratedPath(string directory, string extension) =>
            directory + "/" + GeneratedFileName(PluginName, extension);

        /// <summary>The unique generated file name, <c>{pluginName}.Contracts.g.{extension}</c>.</summary>
        public static string GeneratedFileName(string pluginName, string extension) =>
            pluginName + ".Contracts.g." + extension;

        public string ProjectDirectory { get; }

        /// <summary>"kotlinPackage" from dotnative/plugin.json, else the package of an existing Android .kt file.</summary>
        public string? KotlinPackage { get; }

        /// <summary>Whether a project-relative directory exists, for example "Platform/iOS".</summary>
        public Func<string, bool> DirectoryExists { get; }
    }

    /// <summary>
    /// A native-language emitter (Swift, Kotlin, C++). Receives every contract of the plugin project
    /// (the model, DTOs and errors, canonical hashes) and returns whole files, which
    /// 'dotnative plugin generate' writes and records in dotnative/contracts.lock. Emitters must be
    /// deterministic: same input, byte-identical output, '\n' line endings, no timestamps.
    /// </summary>
    public interface INativeEmitter
    {
        string Name { get; }

        IReadOnlyList<GeneratedFile> Emit(ContractSet contracts, NativeEmitContext context);
    }

    public static class NativeEmitters
    {
        /// <summary>Phase 2 adds the Swift, Kotlin and C++ emitters here.</summary>
        public static IReadOnlyList<INativeEmitter> All() =>
            new INativeEmitter[] { new SwiftEmitter(), new KotlinEmitter(), new CppEmitter() };
    }

    /// <summary>Source text the CLI compiles when the plugin project does not reference the DotNative runtime.</summary>
    public static class ContractSources
    {
        /// <summary>The attribute declarations, identical to src/DotNative/Plugins/Contracts/ContractAttributes.cs.</summary>
        public static string Attributes => Read("ContractAttributes.cs");

        /// <summary>Declarations (no behaviour) of the section 7 runtime types.</summary>
        public static string RuntimeDeclarations => Read("Section7Declarations.cs");

        private static string Read(string name)
        {
            using var stream =
                typeof(ContractSources).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException("Missing embedded source " + name);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
