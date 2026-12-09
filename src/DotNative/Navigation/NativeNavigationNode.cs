namespace DotNative;

internal sealed record NativeNavigationNode(
    Element[] Screens,
    int Depth,
    ThemeMode Mode,
    NavigationTransition TransitionOptions,
    Action<int> Shown,
    Action<bool> Transition
) : ContainerNode(Screens)
{
    /// <summary>Opcode 56: the top screen guards back; native gestures report event 35.</summary>
    public bool InterceptBack { get; init; }

    public Action? BackRequested { get; init; }
}

// Modal hosts (kind 17) follow the page content as additional children.
internal sealed record NativeNavigationPage(
    Element Screen,
    ScreenOptions Options,
    Element[]? Modals = null
) : ContainerNode(Modals is null ? [Screen] : [Screen, .. Modals]);

// Resolve the screen normally, then size its root to the remaining host space.
internal sealed record FillNavigationContent(Element Child, string Key) : Element;
