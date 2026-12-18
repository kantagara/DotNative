internal static class Devices
{
    public static void Print(IReadOnlyList<Device> devices)
    {
        Console.WriteLine(
            "ID                                      PLATFORM  KIND       STATE         ARCH         NAME"
        );
        foreach (var d in devices)
            Console.WriteLine(
                $"{d.Id, -39} {d.Platform, -9} {d.Kind, -10} {d.State, -13} {d.Architecture, -12} {d.Name}{(d.CanPreview ? "" : " [hot reload unavailable]")}"
            );
        Console.WriteLine("Select with: dotnative run --device <id> --hot-reload");
    }

    public static Device Select(IReadOnlyList<Device> devices, string? id, string? platform)
    {
        var matches = devices.Where(d => platform is null || d.Platform == platform).ToList();
        if (id is not null)
        {
            matches =
                id == "booted"
                    ? matches
                        .Where(d =>
                            d.Platform == "ios" && d.Kind == "simulator" && d.State == "Booted"
                        )
                        .ToList()
                    : matches
                        .Where(d =>
                            d.Id.Equals(id, StringComparison.OrdinalIgnoreCase)
                            || d.Name.Equals(id, StringComparison.OrdinalIgnoreCase)
                        )
                        .ToList();
        }
        else
            matches = matches
                .Where(d => d.CanPreview && d.State is "ready" or "Booted" or "device")
                .ToList();
        if (matches.Count == 1)
            return matches[0];
        if (matches.Count == 0)
            throw new ArgumentException(
                "No matching device. Run dotnative devices and select an available ID."
            );
        Print(matches);
        if (id is not null || Console.IsInputRedirected)
            throw new ArgumentException(
                "Multiple devices match. Select an exact ID with --device."
            );
        Console.WriteLine("Choose a device:");
        for (int i = 0; i < matches.Count; i++)
            Console.WriteLine($"  {i + 1}. {matches[i].Name} ({matches[i].Id})");
        Console.Write("Device number: ");
        if (
            !int.TryParse(Console.ReadLine(), out var selection)
            || selection < 1
            || selection > matches.Count
        )
            throw new ArgumentException("Invalid device selection.");
        return matches[selection - 1];
    }
}
