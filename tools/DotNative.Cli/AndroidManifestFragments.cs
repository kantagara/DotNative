using System.Xml.Linq;

/// <summary>
/// Merges the optional Platform/Android/AndroidManifest.fragment.xml of each plugin into the
/// app manifest, so a plugin can declare what it needs (package visibility via queries,
/// permissions, features) instead of every app repeating it.
/// </summary>
internal static class AndroidManifestFragments
{
    internal const string FileName = "AndroidManifest.fragment.xml";

    internal static string FragmentPath(string pluginDirectory) =>
        Path.Combine(pluginDirectory, "Platform/Android", FileName);

    /// <summary>Adds fragment children to the manifest root, skipping duplicates; queries are merged into one element.</summary>
    internal static void Merge(XDocument manifest, IEnumerable<string> fragmentFiles)
    {
        var root = manifest.Root ?? throw new InvalidOperationException("Manifest has no root.");
        foreach (var file in fragmentFiles.Where(File.Exists))
        {
            var fragment = XDocument.Load(file).Root;
            if (fragment is null || fragment.Name != "manifest")
                throw new InvalidDataException($"{file}: root element must be <manifest>.");
            foreach (var element in fragment.Elements())
            {
                if (element.Name == "application")
                    throw new InvalidDataException(
                        $"{file}: <application> is not allowed in a fragment."
                    );
                if (element.Name == "queries")
                {
                    var queries = root.Element("queries");
                    if (queries is null)
                    {
                        queries = new XElement("queries");
                        root.AddFirst(queries);
                    }
                    foreach (var child in element.Elements())
                        AddOnce(queries, child);
                }
                else
                    AddOnce(root, element);
            }
        }
        static void AddOnce(XElement parent, XElement child)
        {
            if (!parent.Elements().Any(item => XNode.DeepEquals(item, child)))
                parent.AddFirst(new XElement(child));
        }
    }

    internal static void MergeFile(string manifestPath, IEnumerable<string> pluginDirectories)
    {
        var fragments = pluginDirectories.Select(FragmentPath).Where(File.Exists).ToList();
        if (fragments.Count == 0)
            return;
        var document = XDocument.Load(manifestPath);
        Merge(document, fragments);
        File.WriteAllText(manifestPath, document.ToString());
    }
}
