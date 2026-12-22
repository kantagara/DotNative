namespace DotNative;

[Flags]
public enum Modifier
{
    None = 0,
    Primary = 1,
    Ctrl = 2,
    Shift = 4,
    Alt = 8,
}

public enum Key
{
    A = 'a',
    B,
    C,
    D,
    E,
    F,
    G,
    H,
    I,
    J,
    K,
    L,
    M,
    N,
    O,
    P,
    Q,
    R,
    S,
    T,
    U,
    V,
    W,
    X,
    Y,
    Z,
    D0 = '0',
    D1,
    D2,
    D3,
    D4,
    D5,
    D6,
    D7,
    D8,
    D9,
    Comma = ',',
    Period = '.',
    Slash = '/',
    LeftBracket = '[',
    RightBracket = ']',
    Minus = '-',
    Equal = '=',
    Escape = '\u001b',
    Tab = '\t',
}

public enum MenuRole
{
    Normal,
    Settings,
    Undo,
    Redo,
    Layout,
}

/// <summary>Modifiers are literal. Primary maps to Command on Mac and Control elsewhere.</summary>
public readonly record struct MenuShortcut(Key Key, Modifier Modifiers)
{
    internal MenuShortcut Resolve(NativePlatform platform) =>
        platform != NativePlatform.MacOS && Modifiers.HasFlag(Modifier.Primary)
            ? this with
            {
                Modifiers = (Modifiers & ~Modifier.Primary) | Modifier.Ctrl,
            }
            : this;
}

public sealed record MenuItem
{
    private readonly Func<Task> execute;
    public string Title { get; }
    public bool IsEnabled { get; private init; } = true;
    public bool? IsChecked { get; private init; }
    public MenuRole CommandRole { get; private init; }
    public MenuShortcut? Gesture { get; private init; }

    public MenuItem(string title, Func<Task> action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        Title = title;
        execute = action ?? throw new ArgumentNullException(nameof(action));
    }

    public MenuItem(string title, Action action)
        : this(
            title,
            () =>
            {
                action();
                return Task.CompletedTask;
            }
        )
    {
        ArgumentNullException.ThrowIfNull(action);
    }

    public MenuItem Enabled(bool enabled) => this with { IsEnabled = enabled };

    public MenuItem Checked(bool isChecked) => this with { IsChecked = isChecked };

    public MenuItem Role(MenuRole role) => this with { CommandRole = role };

    public MenuItem Shortcut(Key key, params Modifier[] modifiers)
    {
        if (!Enum.IsDefined(key))
            throw new ArgumentOutOfRangeException(nameof(key));
        var flags = Modifier.None;
        foreach (var modifier in modifiers)
            flags |= modifier;
        if ((flags & ~(Modifier.Primary | Modifier.Ctrl | Modifier.Shift | Modifier.Alt)) != 0)
            throw new ArgumentOutOfRangeException(nameof(modifiers));
        if (key == Key.Tab && (flags & ~Modifier.Shift) != Modifier.Ctrl)
            throw new ArgumentException(
                "Use Ctrl+Tab or Ctrl+Shift+Tab. Tab traversal and system switching are reserved.",
                nameof(modifiers)
            );
        if (key == Key.Escape && flags != Modifier.None)
            throw new ArgumentException("Use Escape without modifiers.", nameof(modifiers));
        return this with { Gesture = new(key, flags) };
    }

    public Task InvokeAsync() => IsEnabled ? execute() : Task.CompletedTask;
}

public sealed class Menu
{
    public string Title { get; }
    public IReadOnlyList<MenuItem> Items { get; }

    public Menu(string title, params MenuItem[] items)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        Title = title;
        Items = Array.AsReadOnly(items.ToArray());
    }
}

public sealed class MenuBar
{
    public IReadOnlyList<Menu> Menus { get; }

    public MenuBar(params Menu[] menus) => Menus = Array.AsReadOnly(menus.ToArray());

    internal MenuEntry[] Snapshot(NativePlatform platform)
    {
        var used = new HashSet<MenuShortcut>();
        var entries = new List<MenuEntry>();
        foreach (var group in Menus)
        foreach (var item in group.Items)
        {
            var gesture = item.Gesture?.Resolve(platform);
            if (gesture is { } g && !used.Add(g))
                throw new ArgumentException(
                    $"Duplicate menu shortcut for {item.Title} on {platform}."
                );
            entries.Add(new(group.Title, item, gesture));
        }
        return entries.ToArray();
    }
}

internal sealed record MenuEntry(string Group, MenuItem Item, MenuShortcut? Gesture)
{
    internal bool SameShape(MenuEntry other) =>
        Group == other.Group
        && Item.Title == other.Item.Title
        && Item.IsChecked.HasValue == other.Item.IsChecked.HasValue
        && Gesture == other.Gesture
        && Item.CommandRole == other.Item.CommandRole;

    internal object Encode(long id)
    {
        var flags = Gesture?.Modifiers ?? Modifier.None;
        return new Dictionary<string, object?>
        {
            ["id"] = id,
            ["group"] = Group,
            ["label"] = Item.Title,
            ["role"] = Item.CommandRole.ToString().ToLowerInvariant(),
            ["key"] = Gesture is { } g ? ((char)g.Key).ToString() : "",
            ["primary"] = flags.HasFlag(Modifier.Primary),
            ["control"] = flags.HasFlag(Modifier.Ctrl),
            ["shift"] = flags.HasFlag(Modifier.Shift),
            ["option"] = flags.HasFlag(Modifier.Alt),
            ["enabled"] = Item.IsEnabled,
            ["checked"] = Item.IsChecked,
        };
    }
}
