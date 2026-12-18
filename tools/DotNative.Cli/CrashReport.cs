using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class Preview
{
    // Apple .ips crash logs are either one JSON report or a header line followed by the report.
    private static async Task<int> SymbolicateCrash(CliArguments args)
    {
        if (!OperatingSystem.IsMacOS())
            throw new NotSupportedException("Apple crash symbolication requires macOS and Xcode.");
        var binary = Path.GetFullPath(
            args.Value("--binary")
                ?? throw new CliUsageException("Provide --binary <executable>.", "crash")
        );
        var text = File.ReadAllText(args.Positional(0)!);
        var firstLine = text.IndexOf('\n');
        if (
            firstLine >= 0
            && text[..firstLine].TrimEnd().EndsWith('}')
            && text[(firstLine + 1)..].TrimStart().StartsWith('{')
        )
            text = text[(firstLine + 1)..];
        using var doc = JsonDocument.Parse(text);
        var report = doc.RootElement;
        var images = report.GetProperty("usedImages");
        var threads = report.GetProperty("threads");
        var thread = report.TryGetProperty("faultingThread", out var number)
            ? threads[number.GetInt32()]
            : threads
                .EnumerateArray()
                .FirstOrDefault(t =>
                    t.TryGetProperty("triggered", out var triggered) && triggered.GetBoolean()
                );
        if (thread.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("No faulting thread in this report.");
        var uuidInfo = await Capture("xcrun", ["dwarfdump", "--uuid", binary]);
        var match = Regex.Match(uuidInfo, @"UUID: ([a-fA-F0-9-]+) \(arm64\)");
        if (!Guid.TryParse(match.Groups[1].Value, out var uuid))
            throw new InvalidDataException("No arm64 UUID found for this binary.");
        var index = Array.FindIndex(
            images.EnumerateArray().ToArray(),
            image =>
                image.TryGetProperty("uuid", out var id)
                && Guid.TryParse(id.GetString(), out var value)
                && value == uuid
        );
        if (index < 0)
            throw new InvalidDataException(
                "Build UUID mismatch. Use the exact executable from the crash."
            );
        var load = images[index].GetProperty("base").GetUInt64();
        var frames = thread.GetProperty("frames").EnumerateArray().ToArray();
        var addresses = frames
            .Where(f => f.GetProperty("imageIndex").GetInt32() == index)
            .Select(f =>
                "0x" + checked(load + f.GetProperty("imageOffset").GetUInt64()).ToString("x")
            )
            .ToArray();
        var symbols = new Queue<string>();
        foreach (var batch in addresses.Chunk(128))
        {
            var result = await Capture(
                "xcrun",
                ["atos", "-o", binary, "-arch", "arm64", "-l", $"0x{load:x}", .. batch]
            );
            foreach (var line in result.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                symbols.Enqueue(line);
        }
        if (symbols.Count != addresses.Length)
            throw new InvalidDataException("Unexpected frame count from atos.");
        Console.WriteLine($"Faulting thread · {uuid}");
        for (int i = 0; i < frames.Length; i++)
        {
            var frame = frames[i];
            var imageIndex = frame.GetProperty("imageIndex").GetInt32();
            var name = images[imageIndex].TryGetProperty("name", out var n)
                ? n.GetString()
                : "unknown";
            var symbol =
                imageIndex == index ? symbols.Dequeue()
                : frame.TryGetProperty("symbol", out var existing) ? existing.GetString()
                : $"+0x{frame.GetProperty("imageOffset").GetUInt64():x}";
            Console.WriteLine($"{i, 3}  {name}  {symbol}");
        }
        return 0;
    }
}
