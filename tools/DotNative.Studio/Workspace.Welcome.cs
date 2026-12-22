namespace DotNative.Studio;

public sealed partial class Workspace
{
    private readonly ThemePreference? preference;
    private readonly State<bool> welcome = new(false);
    private readonly State<bool> saveFailed = new(false);
    internal bool NeedsTheme => welcome.Value;
    internal bool IsDark => dark.Value;

    internal void ChooseTheme(bool useDark)
    {
        dark.Value = useDark;
        saveFailed.Value = preference?.Save(useDark) == false;
        welcome.Value = false;
    }

    internal void PreviewTheme(bool night) => dark.Value = night;

    internal void ConfirmTheme() => ChooseTheme(IsDark);

    private VStack StartAction(string text, Action action, bool primary = false)
    {
        if (!OperatingSystem.IsMacOS())
            return new VStack(ActionButton(text, action, primary));
        return new VStack(Type(text, 13, primary ? Color.White : Blue, true))
            .CrossAlignment(CrossAxisAlignment.Center)
            .MainAlignment(MainAxisAlignment.Center)
            .Padding(13, 8)
            .BackgroundColor(primary ? Accent : Tint)
            .CornerRadius(6)
            .Semantics(role: AccessibilityRole.Button, label: text)
            .OnAccessibilityActivate(action)
            .OnTap(action);
    }

    private VStack ThemeSample(bool night)
    {
        var surface = night ? new Color(32, 34, 40) : Color.White;
        var area = night ? new Color(20, 22, 28) : new Color(232, 235, 242);
        var fg = night ? new Color(203, 208, 219) : new Color(52, 58, 71);
        var line = night ? new Color(66, 72, 83) : new Color(210, 215, 225);
        VStack stroke(int w) =>
            new VStack().Width(w).Height(4).CornerRadius(2).BackgroundColor(line);
        var sample = new VStack(
            Row(
                    Mark("logo", Accent, 14),
                    stroke(43),
                    new Spacer(),
                    new VStack().Width(19).Height(8).BackgroundColor(Accent).CornerRadius(2)
                )
                .Padding(9, 6),
            new HStack(
                new VStack(stroke(30), stroke(26), stroke(20), stroke(27))
                    .Spacing(7)
                    .Padding(7, 12),
                new VStack(
                    new VStack(
                        stroke(22),
                        new VStack()
                            .Height(30)
                            .Width(34)
                            .CornerRadius(4)
                            .BackgroundColor(new Color(68, 63, 214)),
                        stroke(30)
                    )
                        .Spacing(6)
                        .Padding(6)
                        .CornerRadius(5)
                        .BackgroundColor(Color.White)
                )
                    .MainAlignment(MainAxisAlignment.Center)
                    .CrossAlignment(CrossAxisAlignment.Center)
                    .BackgroundColor(area)
                    .Grow(),
                new VStack(stroke(26), stroke(32), stroke(30)).Spacing(9).Padding(8, 12)
            ).Height(100),
            Row(
                    Mark(night ? "moon" : "sun", fg),
                    Type(night ? "Dark" : "Light", 14, fg, true),
                    new Spacer(),
                    new VStack()
                        .Width(14)
                        .Height(14)
                        .CornerRadius(7)
                        .Border(2, night == IsDark ? Accent : line)
                        .BackgroundColor(night == IsDark ? Accent : surface)
                )
                .Padding(12, 11)
        )
            .Width(214)
            .BackgroundColor(surface)
            .Border(2, night == IsDark ? Accent : line)
            .CornerRadius(9)
            .ClipToBounds();
        return sample
            .Semantics(
                role: AccessibilityRole.RadioButton,
                label: night ? "Dark theme" : "Light theme",
                selected: IsDark == night
            )
            .OnAccessibilityActivate(() => PreviewTheme(night))
            .OnTap(() => PreviewTheme(night));
    }

    private Element Welcome(float width, float height)
    {
        ContainerNode choices =
            width >= 490
                ? new HStack(ThemeSample(true), ThemeSample(false)).Spacing(16)
                : new VStack(ThemeSample(true), ThemeSample(false)).Spacing(12);
        var content = new VStack(
            Row(Mark("logo", Color.White, 22)).Padding(8).BackgroundColor(Accent).CornerRadius(9),
            Type("Choose your editor theme", 23, Ink, true),
            Type("You can change this later in Settings.", 14, Muted),
            choices.Margin(0, 12, 0, 0),
            StartAction("OK", ConfirmTheme, true).Width(116).Margin(0, 12, 0, 0)
        )
            .Spacing(12)
            .Padding(18)
            .MinHeight(height)
            .MainAlignment(MainAxisAlignment.Center)
            .CrossAlignment(CrossAxisAlignment.Center)
            .BackgroundColor(Stage);
        return new ScrollView(content).HeightPercent(100).BackgroundColor(Stage);
    }
}
