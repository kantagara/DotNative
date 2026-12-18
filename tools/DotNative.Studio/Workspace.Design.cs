namespace DotNative.Studio;

public sealed partial class Workspace
{
    private VStack SourceOutline(SourceDesign design)
    {
        var rows = new List<Element>
        {
            Row(Mark("layers"), Type("Layers", 13, Ink, true)).Height(36),
            Rule(),
        };
        foreach (var m in design.Motions.Where(m => !m.Style || design.Value(m.Curve) != "None"))
            rows.Add(
                Row(
                        Mark("play", Blue, 12),
                        Type(m.Name, 12, Ink, true).Grow().FlexBasis(0),
                        Type(m.Curve.Line.ToString(), 11, Muted)
                    )
                    .Padding(8)
                    .BackgroundColor(activeMotion.Value == m ? Tint : Color.Transparent)
                    .CornerRadius(5)
                    .OnTap(() => SelectMotion(m))
            );
        void Add(int index, int depth)
        {
            var layer = design.Layers[index];
            var selected = activeMotion.Value == null && sourceSelection.Value == index;
            rows.Add(
                Row(
                        Mark(
                            layer.Children.Count > 0 ? "frame" : "text",
                            selected ? Blue : Muted,
                            14
                        ),
                        Type(layer.Kind, 13, selected ? Blue : Ink, selected),
                        new Spacer(),
                        Type($"{layer.Line}", 11, Muted)
                    )
                    .Padding(8 + Math.Min(depth, 5) * 10, 8, 8, 8)
                    .CornerRadius(5)
                    .BackgroundColor(selected ? Tint : Color.Transparent)
                    .OnTap(() =>
                    {
                        SelectMotion(null);
                        sourceSelection.Value = index;
                    })
            );
            foreach (var child in layer.Children)
                Add(child, depth + 1);
        }
        foreach (var root in design.Roots)
            Add(root, 0);
        return new VStack(rows.ToArray()).Spacing(4).Padding(10);
    }

    private VStack SourceProperties(SourceDesign design)
    {
        if (activeMotion.Value is { } motion)
            return MotionProperties(design, motion);
        var items = new List<Element>
        {
            Row(Mark("control"), Type("Properties", 13, Ink, true)).Height(32),
            Rule(),
        };
        if (design.Layers.Count > 0)
        {
            var layer = design.Layers[sourceSelection.Value];
            items.Add(
                Row(
                    Type(layer.Kind, 15, Ink, true),
                    new Spacer(),
                    Type($"Ln {layer.Line}", 12, Muted)
                )
            );
            foreach (var field in layer.Fields)
            {
                var value = design.Value(field);
                var dirty = value != design.SavedValue(field);
                void Set(string next) => SourceAction(() => design.Set(field, next));
                if (field.IsText)
                {
                    items.Add(Type("Text", 13, dirty ? Blue : Ink, true));
                    items.Add(
                        new TextField(value, Set)
                            .TextColor(Ink)
                            .BackgroundColor(Paper)
                            .CornerRadius(5)
                            .Height(36)
                            .Semantics(label: "Text")
                            .WithKey($"text-{sourceSelection.Value}")
                    );
                    continue;
                }
                var current = int.Parse(value);
                var min = field.Name == "FontSize" ? 1 : 0;
                void Adjust(int delta) =>
                    Set(Math.Clamp(current + delta, min, field.Max).ToString());
                items.Add(
                    Row(
                        Type(field.Name, 13, dirty ? Blue : Ink, true),
                        new Spacer(),
                        Type(value, 13, Blue, true)
                    )
                );
                items.Add(
                    Row(
                        ActionButton("−", () => Adjust(-1)),
                        new Slider(
                            current,
                            v => Set(((int)Math.Round(v)).ToString()),
                            min,
                            field.Max
                        )
                            .Grow()
                            .FlexBasis(0)
                            .Height(26)
                            .Semantics(label: field.Name),
                        ActionButton("+", () => Adjust(1))
                    )
                );
            }
            if (layer.Fields.Count == 0)
                items.Add(Type("No editable literals on this layer.", 13, Muted));
            items.Add(Rule());
            if (
                design.Motions.FirstOrDefault(m => m.Layer == sourceSelection.Value) is
                { } transition
            )
            {
                var add = design.Value(transition.Curve) == "None";
                items.Add(
                    ActionButton(
                        add ? "+ Add transition" : "Edit transition",
                        () =>
                        {
                            if (add)
                                UpdateSource(() => design.SetCurve(transition, MotionCurve.Both));
                            SelectMotion(transition);
                        }
                    )
                );
            }
            items.Add(Type("Expressions and event handlers stay in C#.", 12, Muted));
        }
        return new VStack(items.ToArray()).Padding(14).Spacing(12);
    }

    private VStack SourceCanvas(SourceDesign design, float width, float height)
    {
        if (activeMotion.Value is { } m)
            return MotionCanvas(design, m, width, height);
        Element Render(int index)
        {
            var layer = design.Layers[index];
            int? Number(string name) =>
                layer.Fields.LastOrDefault(f => f.Name == name) is { } field
                    ? int.Parse(design.Value(field))
                    : null;
            ContainerNode view;
            if (layer.Kind is "VStack" or "HStack" or "ScrollView")
            {
                var children = layer.Children.Select(Render).ToArray();
                view = layer.Kind == "HStack" ? new HStack(children) : new VStack(children);
                view = view.Spacing(Number("Spacing") ?? 0);
            }
            else if (layer.Kind == "Spacer")
                view = new VStack().MinHeight(12).Grow();
            else
            {
                var literal = layer.Fields.FirstOrDefault(f => f.IsText);
                var text = literal != null ? design.Value(literal) : layer.Caption ?? layer.Kind;
                var button = layer.Kind is "Button" or "PrimaryButton";
                var ink =
                    button ? Color.White
                    : literal == null ? new Color(105, 113, 134)
                    : new Color(31, 36, 49);
                view = new VStack(Type(text, Number("FontSize") ?? 16, ink, button));
                if (button)
                    view = view.BackgroundColor(Accent)
                        .Padding(12, 9)
                        .CornerRadius(7)
                        .CrossAlignment(CrossAxisAlignment.Center);
            }
            if (Number("Padding") is int padding)
                view = view.Padding(padding);
            if (Number("CornerRadius") is int radius)
                view = view.CornerRadius(radius);
            if (Number("Width") is int w)
                view = view.Width(w);
            if (Number("Height") is int h)
                view = view.Height(h);
            if (sourceSelection.Value == index)
                view = view.Border(1, SelectionColor);
            return view.MinHeight(8)
                .OnTap(() =>
                {
                    SelectMotion(null);
                    sourceSelection.Value = index;
                });
        }
        var content =
            design.Roots.Count == 0
                ? new VStack(Type("No supported controls in this file.", 14, Muted)).Padding(16)
                : new VStack(design.Roots.Select(Render).ToArray())
                    .Spacing(12)
                    .MinHeight(height - 88)
                    .BackgroundColor(Color.White)
                    .CornerRadius(10)
                    .ClipToBounds();
        return new VStack(
            Type("Static preview", 12, Muted),
            new ScrollView(content)
                .Width(Math.Max(220, Math.Min(390, width - 36)))
                .Height(height - 58)
        )
            .Height(height)
            .Padding(12)
            .Spacing(10)
            .CrossAlignment(CrossAxisAlignment.Center)
            .BackgroundColor(Stage)
            .BackgroundImage(Asset(dark.Value ? "grid-dark" : "grid"));
    }
}
