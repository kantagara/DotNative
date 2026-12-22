namespace DotNative.Studio;

public sealed partial class Workspace
{
    private readonly State<bool> dark = new(true);
    private Color Ink =>
        options.Value.Contrast ? (dark.Value ? Color.White : new Color(0, 0, 0))
        : dark.Value ? new(236, 238, 242)
        : new(32, 36, 45);
    private Color Muted =>
        options.Value.Contrast ? (Ink)
        : dark.Value ? new(174, 180, 192)
        : new(103, 111, 126);
    private Color Blue =>
        options.Value.Contrast ? (dark.Value ? new Color(188, 211, 255) : new Color(23, 46, 165))
        : dark.Value ? new(154, 183, 255)
        : new(65, 85, 220);
    private Color Accent => dark.Value ? new(65, 94, 219) : Blue;
    private Color Tint => dark.Value ? new(45, 62, 100) : new(232, 237, 255);
    private Color Paper => dark.Value ? new(48, 51, 59) : new(244, 245, 247);
    private Color Surface =>
        options.Value.Contrast ? (dark.Value ? new Color(8, 10, 14) : Color.White)
        : dark.Value ? new(32, 34, 40)
        : Color.White;
    private Color Edge =>
        options.Value.Contrast ? (dark.Value ? new Color(150, 157, 178) : new Color(78, 83, 100))
        : dark.Value ? new(56, 59, 67)
        : new(223, 226, 232);
    private Color Stage => dark.Value ? new(21, 23, 28) : new(235, 237, 241);
    private Color Dim =>
        options.Value.Contrast ? (Ink)
        : dark.Value ? new(146, 153, 165)
        : new(137, 144, 157);
    private Color Removed => dark.Value ? new(255, 152, 151) : new(163, 47, 52);
    private Color Added => dark.Value ? new(123, 221, 168) : new(12, 116, 75);
}
