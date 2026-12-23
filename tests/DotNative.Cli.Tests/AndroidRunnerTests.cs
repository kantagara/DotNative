/// <summary>A project keeps its own Android classes. Both builds must refuse a copy that does not match.</summary>
internal static class AndroidRunnerTests
{
    internal static void Run()
    {
        var sdk = Directory.CreateTempSubdirectory("dotnative-runner-sdk-").FullName;
        var application = Directory.CreateTempSubdirectory("dotnative-runner-app-").FullName;
        try
        {
            Write(Path.Combine(sdk, "templates/DotNative.App"), "static final int RUNNER = 2;");
            AndroidRunner.Check(application, sdk); // No Android host: nothing to compare.

            Write(application, "static final int RUNNER = 2;\n// Other lines may differ.");
            AndroidRunner.Check(application, sdk);

            Write(application, "static final int RUNNER = 1;");
            Reject(application, sdk);
            Write(application, "class NativeHost {}"); // Before 0.1.0-rc.7 there was no number.
            Reject(application, sdk);
        }
        finally
        {
            Directory.Delete(sdk, true);
            Directory.Delete(application, true);
        }
        Console.WriteLine("PASS Android classes of another version are refused with DNANDROID001");
    }

    private static void Write(string root, string source)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, AndroidRunner.Classes)).FullName;
        File.WriteAllText(Path.Combine(folder, "NativeHost.java"), source);
    }

    private static void Reject(string application, string sdk)
    {
        try
        {
            AndroidRunner.Check(application, sdk);
        }
        catch (InvalidOperationException error) when (error.Message.StartsWith("DNANDROID001"))
        {
            return;
        }
        throw new Exception("Android classes of another version were accepted.");
    }
}
