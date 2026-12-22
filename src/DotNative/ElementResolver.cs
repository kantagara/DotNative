namespace DotNative;

// Keeps mounted descriptions separate from native snapshots. Candidate entries
// acquire subscriptions only after the command transport commits successfully.
internal sealed class ElementResolver(Action schedule)
{
    internal sealed class Entry(Element source, BuildContext context, Action schedule)
    {
        internal readonly Element Source = source;
        internal readonly BuildContext Context = context;
        internal readonly HashSet<IStateDependency> Reads = [];
        internal readonly Dictionary<Type, object?> ContextReads = [];
        internal Entry[] Children = [];
        internal Element? Built;
        internal Node Node = null!;
        internal Entry? Parent;
        internal bool DirtySelf;
        internal bool DirtyBranch;
        internal bool Mounted;
        internal int Height;

        // ErrorBoundary occurrences only. Error survives commits until the
        // boundary is reset (generation changes) or replaced by another instance.
        internal Exception? Error;
        internal int ErrorGeneration;
        internal bool ShowingFallback;

        // Candidate boundary -> committed occurrence of the same instance. Cleared
        // on commit so committed entries never retain older generations.
        internal Entry? Committed;

        // The callback must target this mounted occurrence, not merely its
        // Component instance: one instance can appear in separate tree scopes.
        internal void Changed()
        {
            if (!Mounted)
                return;
            DirtySelf = true;
            for (Entry? entry = this; entry is not null; entry = entry.Parent)
                entry.DirtyBranch = true;
            schedule();
        }
    }

    private readonly List<Entry> _created = [];
    private readonly List<Entry> _replaced = [];
    private readonly List<Entry> _removed = [];
    private readonly List<(ErrorBoundary Boundary, Exception Error)> _caught = [];
    private readonly HashSet<Element> _path = new(ReferenceEqualityComparer.Instance);
    private bool _force;
    internal Component? MenuOwner;
    internal NativePlatform MenuPlatform;
    internal MenuEntry[]? PendingMenu;
    internal DesktopWindowOptions? PendingWindow;
    internal int Visited { get; private set; }

    internal Entry Resolve(Element root, Entry? old, BuildContext context, bool force)
    {
        PendingMenu = null;
        PendingWindow = null;
        _created.Clear();
        _replaced.Clear();
        _removed.Clear();
        _caught.Clear();
        _path.Clear();
        _force = force;
        Visited = 0;
        return Visit(root, old, context, 0);
    }

    private Entry Visit(Element element, Entry? old, BuildContext context, int depth)
    {
        Visited++;
        if (depth > 256)
            throw new InvalidOperationException("UI depth exceeds 256.");
        if (!_path.Add(element))
            throw new InvalidOperationException("Cyclic component/tree.");
        var previousReads = BuildScope.Reads;
        var previousContextReads = BuildScope.ContextReads;
        try
        {
            bool sameSource = old is not null && ReferenceEquals(element, old.Source);
            if (sameSource && !_force && !old!.DirtyBranch && context.SameValues(old.Context))
            {
                if (depth + old.Height > 256)
                    throw new InvalidOperationException("UI depth exceeds 256.");
                return old;
            }

            var next = new Entry(element, context, schedule);
            _created.Add(next);
            if (old is not null)
                _replaced.Add(old);
            BuildScope.Reads = next.Reads;
            BuildScope.ContextReads = next.ContextReads;

            if (element is Component component)
            {
                bool rebuild =
                    !sameSource || _force || old!.DirtySelf || !context.Matches(old.ContextReads);
                if (rebuild)
                {
                    if (ReferenceEquals(component, MenuOwner))
                    {
                        PendingMenu = component.BuildMenu()?.Snapshot(MenuPlatform) ?? [];
                        PendingWindow = component.BuildWindow();
                    }
                    next.Built =
                        component.Build(context)
                        ?? throw new InvalidOperationException("Build returned null.");
                }
                else
                {
                    next.Built = old!.Built;
                    next.Reads.UnionWith(old.Reads);
                    foreach (var read in old.ContextReads)
                        next.ContextReads.Add(read.Key, read.Value);
                }
                next.Children = [Visit(next.Built!, SingleChild(old), context, depth + 1)];
                next.Node = next.Children[0].Node;
            }
            else if (element is ErrorBoundary boundary)
                VisitBoundary(boundary, next, old, sameSource, context, depth);
            else if (element is IContextScope scope)
            {
                next.Children =
                [
                    Visit(scope.Child, SingleChild(old), scope.Apply(context), depth + 1),
                ];
                next.Node = next.Children[0].Node;
            }
            else if (element is FillNavigationContent fill)
            {
                next.Children = [Visit(fill.Child, SingleChild(old), context, depth + 1)];
                var content = next.Children[0].Node;
                next.Node = content with
                {
                    Key = fill.Key,
                    Layout = content.Layout with { Height = 0, FlexGrow = 1 },
                };
            }
            else if (element is ContainerNode container)
            {
                var prior = old?.Children ?? [];
                var children = container.Children;
                var matches = MatchChildren(prior, children);
                next.Children = new Entry[children.Count];
                var nodes = new Element[children.Count];
                HashSet<string>? keys = null;
                for (int i = 0; i < children.Count; i++)
                {
                    var match = i < matches.Length ? matches[i] : null;
                    var child = Visit(children[i], match, context, depth + 1);
                    next.Children[i] = child;
                    nodes[i] = child.Node;
                    if (child.Node.Key is not { } key)
                        continue;
                    // The committed keys were already unique. Start tracking at
                    // the first new key and include every key in the prefix.
                    if (keys is null)
                    {
                        if (i < prior.Length && prior[i].Node.Key == key)
                            continue;
                        keys = new(StringComparer.Ordinal);
                        for (int j = 0; j < i; j++)
                            if (next.Children[j].Node.Key is { } earlier)
                                keys.Add(earlier);
                    }
                    if (!keys.Add(key))
                        throw new InvalidOperationException($"Duplicate sibling key: {key}");
                }
                next.Node = container with
                {
                    Children = Array.AsReadOnly(nodes),
                    ResolvedControl = RenderHost.Control(container),
                };
            }
            else if (element is Node node)
            {
                if (old is not null)
                    _removed.AddRange(old.Children);
                var theme = Theme.Of(context);
                next.Node = node with
                {
                    ResolvedControl = RenderHost.Control(node),
                    Style = node.Style with
                    {
                        Foreground = node.HasForegroundOverride
                            ? node.Style.Foreground
                            : theme.Foreground,
                        FontSize = node.HasFontSizeOverride ? node.Style.FontSize : theme.FontSize,
                    },
                };
            }
            else
                throw new NotSupportedException($"Unsupported element: {element.GetType().Name}");
            next.Height =
                next.Children.Length == 0 ? 0 : next.Children.Max(child => child.Height) + 1;
            return next;
        }
        finally
        {
            BuildScope.Reads = previousReads;
            BuildScope.ContextReads = previousContextReads;
            _path.Remove(element);
        }
    }

    private void VisitBoundary(
        ErrorBoundary boundary,
        Entry next,
        Entry? old,
        bool sameSource,
        BuildContext context,
        int depth
    )
    {
        // Subscribes this occurrence to Reset.
        int generation = boundary.Generation;
        if (sameSource)
            next.Committed = old;
        bool oldFallback = old is { ShowingFallback: true };
        var hint = SingleChild(old);
        Exception? error = null;
        if (sameSource && old!.Error is { } kept && old.ErrorGeneration == generation)
            error = kept;
        else
        {
            int created = _created.Count,
                replaced = _replaced.Count,
                removed = _removed.Count,
                caught = _caught.Count;
            try
            {
                next.Children =
                [
                    Visit(boundary.Child, oldFallback ? null : hint, context, depth + 1),
                ];
                if (oldFallback && hint is not null)
                    _removed.Add(hint);
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                // Discard the failed candidate branch. Nested Visit frames have
                // already restored BuildScope and the cycle path.
                _created.RemoveRange(created, _created.Count - created);
                _replaced.RemoveRange(replaced, _replaced.Count - replaced);
                _removed.RemoveRange(removed, _removed.Count - removed);
                _caught.RemoveRange(caught, _caught.Count - caught);
                _caught.Add((boundary, failure));
                error = failure;
            }
        }
        if (error is not null)
        {
            if (!oldFallback && hint is not null)
                _removed.Add(hint);
            next.Error = error;
            next.ErrorGeneration = generation;
            next.ShowingFallback = true;
            var fallback =
                boundary.Fallback(error)
                ?? throw new InvalidOperationException("ErrorBoundary fallback returned null.");
            next.Children = [Visit(fallback, oldFallback ? hint : null, context, depth + 1)];
        }
        next.Node = next.Children[0].Node;
    }

    private static bool CanMatchInPlace(Entry[] prior, IReadOnlyList<Element> children)
    {
        if (prior.Length != children.Count)
            return false;
        int changed = -1;
        for (int i = 0; i < prior.Length; i++)
        {
            if (!ReferenceEquals(prior[i].Source, children[i]))
            {
                if (changed >= 0)
                    return false;
                changed = i;
            }
            else if (
                changed >= 0
                && (
                    ReferenceEquals(children[i], prior[changed].Source)
                    || ReferenceEquals(children[i], children[changed])
                )
            )
            {
                // An insertion or deletion of a repeated instance shifts which
                // occurrence is retained. Preserve FIFO matching in that case.
                return false;
            }
        }
        return true;
    }

    private Entry?[] MatchChildren(Entry[] prior, IReadOnlyList<Element> children)
    {
        if (prior.Length == 0 || CanMatchInPlace(prior, children))
            return prior;

        var used = new HashSet<Entry>();
        var byIdentity = new Dictionary<Element, Queue<Entry>>(ReferenceEqualityComparer.Instance);
        foreach (var child in prior)
        {
            if (!byIdentity.TryGetValue(child.Source, out var occurrences))
                byIdentity.Add(child.Source, occurrences = new());
            occurrences.Enqueue(child);
        }
        var matches = new Entry?[children.Count];
        // Reserve retained instances before positional matching. An
        // insertion must not consume the old entry of a later sibling.
        for (int i = 0; i < children.Count; i++)
        {
            if (
                byIdentity.TryGetValue(children[i], out var occurrences)
                && occurrences.TryDequeue(out var candidate)
            )
            {
                matches[i] = candidate;
                used.Add(candidate);
            }
        }
        for (int i = 0; i < prior.Length; i++)
        {
            if (used.Contains(prior[i]))
                continue;
            if (i < matches.Length && matches[i] is null)
                matches[i] = prior[i];
            else
                _removed.Add(prior[i]);
        }
        return matches;
    }

    private Entry? SingleChild(Entry? old)
    {
        if (old is null || old.Children.Length == 0)
            return null;
        for (int i = 1; i < old.Children.Length; i++)
            _removed.Add(old.Children[i]);
        return old.Children[0];
    }

    // Returns boundary captures that became visible in this transaction.
    internal (ErrorBoundary Boundary, Exception Error)[] Commit()
    {
        var caught = _caught.ToArray();
        foreach (var removed in _removed)
            Unmount(removed);
        foreach (var replaced in _replaced)
            Unsubscribe(replaced);
        foreach (var entry in _created)
        {
            entry.Mounted = true;
            entry.Committed = null;
            foreach (var child in entry.Children)
                child.Parent = entry;
            foreach (var read in entry.Reads)
                read.Subscribe(entry.Changed);
        }
        Clear();
        return caught;
    }

    internal void Clear()
    {
        _created.Clear();
        _replaced.Clear();
        _removed.Clear();
        _caught.Clear();
    }

    internal static void Unmount(Entry entry)
    {
        Unsubscribe(entry);
        foreach (var child in entry.Children)
            Unmount(child);
    }

    private static void Unsubscribe(Entry entry)
    {
        entry.Mounted = false;
        foreach (var read in entry.Reads)
            read.Unsubscribe(entry.Changed);
    }
}
