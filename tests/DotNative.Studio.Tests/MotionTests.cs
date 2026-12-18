using DotNative;
using DotNative.Studio;

internal static class MotionTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Motion assertion failed");
    }

    public static void Run()
    {
        var project = new SourceProject(
            Path.GetFullPath(
                Path.Combine(AppContext.BaseDirectory, "../../../../../Samples/FaliNamIgrac")
            )
        );
        int animations = 0;
        foreach (var name in project.AnimationFiles())
        {
            if (!File.ReadAllText(Path.Combine(project.Root, name)).Contains(".AnimateToAsync("))
                continue;
            var model = project.Open(name).Design;
            var motion = model.Motions.Single(m => !m.Style);
            var source = model.Render();
            var custom = new MotionCurve(.18f, -.1f, .72f, 1.28f);
            model.SetCurve(motion, custom);
            model.SetDuration(motion, 0, 745);
            if (motion.Durations.Length == 2)
                Check(model.Duration(motion, 1) == 450 && model.Render().Contains("? 745 : 450"));
            var rendered = model.Render();
            var reopened = new SourceDesign(rendered);
            var edited = reopened.Motions.Single(m => !m.Style);
            Check(reopened.Curve(edited) == custom && reopened.Duration(edited) == 745);
            Check(rendered.Contains("Token") || rendered.Contains("token"));
            model.Undo();
            model.Undo();
            Check(model.Render() == source && !model.Dirty);
            model.Redo();
            model.Redo();
            Check(model.Render() == rendered);
            animations++;
        }
        Check(animations == 5);
        var keyed = new SourceDesign(
            "class X{void Run()=>a.AnimateToAsync(1,TimeSpan.FromSeconds(1));}"
        );
        var move = keyed.Motions.Single();
        var baseline = keyed.Render();
        keyed.SetKey(move, .75f, .5f);
        keyed.SetKey(move, .5f, .9f);
        keyed.SetCurve(move, MotionCurve.Both);
        var parsed = new SourceDesign(keyed.Render());
        var sample = parsed.Track(parsed.Motions.Single()).Sample();
        Check(sample(0) == 0 && sample(.5f) == .9f && sample(.75f) == .5f && sample(1) == 1);
        Check(Math.Abs(sample(.625f) - .7f) < .001);
        keyed.SetKey(move, .5f, null);
        keyed.Undo();
        Check(keyed.Track(move).Keys.Length == 2);
        keyed.Undo();
        keyed.Undo();
        keyed.Undo();
        Check(keyed.Render() == baseline);
        foreach (var invalid in new[] { float.NaN, -1, 0, .4f, 1, 2 })
        {
            try
            {
                Easings.Keyframes(Easings.Linear, (.4f, .5f), (invalid, .7f));
                throw new Exception("Invalid times accepted");
            }
            catch (ArgumentOutOfRangeException) { }
        }
        Check(
            new SourceDesign(
                "class X{void Run()=>a.AnimateToAsync(1,TimeSpan.FromSeconds(1),Easings.Keyframes(Easings.Linear,(t,.4f)));}"
            )
                .Motions
                .Count == 0
        );
        var layer = new SourceDesign(
            "class App { object Build()=> new Text(\"Hi\").FontSize(18); }"
        );
        var transition = layer.Motions.Single();
        layer.SetCurve(transition, MotionCurve.CubicIn);
        layer.SetDuration(transition, 0, 600);
        var reload = new SourceDesign(layer.Render());
        Check(
            reload.Curve(reload.Motions.Single()) == MotionCurve.CubicIn
                && reload.Duration(reload.Motions.Single()) == 600
        );
        var unknown = new SourceDesign(
            "class App { void Run()=> x.AnimateToAsync(1,TimeSpan.FromSeconds(2), custom); }"
        );
        Check(unknown.Motions.Count == 0);
        Check(Math.Abs(MotionCurve.Both.Sample()(.3f) - Easings.EaseInOut(.3f)) < .0001f);
        Check(MotionCurve.In.Sample()(.5f) < .5f && MotionCurve.Out.Sample()(.5f) > .5f);
        Console.WriteLine(
            $"PASS {animations} FNI animations, curves, named arguments, transition insertion and round trips"
        );
    }
}
