namespace DotNative.Studio;

public sealed partial class Workspace
{
    private readonly State<float> leftWidth = new(220),
        rightWidth = new(278);
    private float? dragStart;
    private bool dragRight;
    private const float MinLeft = 200,
        MinRight = 262;
    private float budget;

    private float Width(bool right) => right ? rightWidth.Value : leftWidth.Value;

    private void Resize(bool right, float width)
    {
        var target = right ? rightWidth : leftWidth;
        var min = right ? MinRight : MinLeft;
        target.Value = Math.Clamp(width, min, Math.Max(min, budget - Width(!right)));
    }

    private void Drag(bool right, PanGesture pan)
    {
        if (pan.State == GestureState.Began)
        {
            dragStart = Width(right);
            dragRight = right;
        }
        if (dragStart is not { } start || right != dragRight)
            return;
        var delta = pan.State == GestureState.Cancelled ? 0 : pan.Translation.X;
        Resize(right, start + (right ? -delta : delta));
        if (pan.State is GestureState.Ended or GestureState.Cancelled)
            dragStart = null;
    }

    private Element Grip(bool right, float height) =>
        new VStack(new VStack().Width(1).Height(height).BackgroundColor(Edge))
            .Width(7)
            .Height(height)
            .BackgroundColor(Surface)
            .CrossAlignment(CrossAxisAlignment.Center)
            .Semantics(
                role: AccessibilityRole.Slider,
                label: right ? "Resize inspector" : "Resize outline",
                value: $"{Width(right):0} px"
            )
            .AccessibilityAdjustable(
                () => Resize(right, Width(right) + 8),
                () => Resize(right, Width(right) - 8)
            )
            .OnPan(p => Drag(right, p), PanAxis.Horizontal);

    internal void Menu(uint id)
    {
        if (snapshot.Value != null)
            return;
        if (InProject && id == 1)
        {
            if (!browsing.Value && !reviewing.Value && sourceFile != null)
                UpdateSource(sourceFile.Design.Undo);
            return;
        }
        if (id == 1 && document.CanUndo)
            Undo();
        if (budget <= 0)
            return;
        if (id == 2)
            Resize(false, Width(false) - 16);
        if (id == 3)
            Resize(false, Width(false) + 16);
        if (id == 4)
        {
            leftWidth.Value = 220;
            rightWidth.Value = 278;
        }
        if (id == 5)
            Resize(true, Width(true) - 16);
        if (id == 6)
            Resize(true, Width(true) + 16);
    }
}
