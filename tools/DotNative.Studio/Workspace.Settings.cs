namespace DotNative.Studio;

internal readonly record struct EditorOptions(bool Contrast, bool LargeText, bool HideGrid);

public sealed partial class Workspace
{
    private readonly State<bool> settingsOpen = new(false);
    private readonly State<EditorOptions> options = new(default);
    internal EditorOptions Options => options.Value;

    internal void SetOptions(EditorOptions value)
    {
        options.Value = value;
        saveFailed.Value = preference?.SaveOptions(value) == false;
    }

    private int EditorSize(int size) => options.Value.LargeText ? size + 2 : size;

    private void ToggleSettings()
    {
        if (!settingsOpen.Value)
            playback?.Stop();
        else
            ConfirmTheme();
        settingsOpen.Value = !settingsOpen.Value;
    }

    private VStack SettingsButton() => StartAction("Settings", ToggleSettings);

    private Element Settings(float width, float height)
    {
        var current = options.Value;
        HStack Option(string name, bool value, Action<bool> update) =>
            Row(Type(name, 14), new Spacer(), new Switch(value, update).Semantics(label: name))
                .Height(44);
        VStack Theme(string name, bool night) =>
            StartAction(name, () => PreviewTheme(night), IsDark == night).Grow().FlexBasis(0);
        var body = new VStack(
            Row(
                Type("Settings", 22, Ink, true),
                new Spacer(),
                StartAction("OK", ToggleSettings, true)
            ),
            Type("Appearance", 14, Muted, true),
            Row(Theme("Light", false), Theme("Dark", true)),
            Option(
                "Show canvas grid",
                !current.HideGrid,
                enabled => SetOptions(Options with { HideGrid = !enabled })
            ),
            Rule(),
            Type("Accessibility", 14, Muted, true),
            Option(
                "Increase contrast",
                current.Contrast,
                enabled => SetOptions(Options with { Contrast = enabled })
            ),
            Option(
                "Larger editor text",
                current.LargeText,
                enabled => SetOptions(Options with { LargeText = enabled })
            ),
            Rule(),
            Type(
                saveFailed.Value
                    ? "Could not save these settings."
                    : "These settings apply only to Studio.",
                13,
                saveFailed.Value ? Removed : Muted
            )
        )
            .Spacing(14)
            .Padding(26)
            .Width(Math.Clamp(width - 40, 270, 540))
            .BackgroundColor(Surface)
            .Border(1, Edge)
            .CornerRadius(12);
        return new ScrollView(
            new VStack(body)
                .Padding(16, Math.Max(20, (height - 515) / 2))
                .CrossAlignment(CrossAxisAlignment.Center)
        )
            .BackgroundColor(Stage)
            .HeightPercent(100);
    }
}
