namespace DotNative;

public sealed partial class CommandBuffer
{
    // Opcode 60: u32 id, u8 mask, u8 tap count, f32 long-press seconds,
    // u8 pan axis, u8 swipe directions, u8 flags. Exactly 13 bytes.
    internal void SetGestures(uint id, GestureConfig config)
    {
        RequireId(id);
        if (
            config.Mask > 127
            || config.TapCount is < 1 or > 3
            || !float.IsFinite(config.LongPressSeconds)
            || config.LongPressSeconds is < 0.1f or > 10
            || !Enum.IsDefined(config.Axis)
            || (byte)config.Swipe > 15
            || (config.Swipe != SwipeDirection.None)
                != ((config.Mask & GestureConfig.SwipeBit) != 0)
            || config.Flags > 1
        )
            throw new ArgumentOutOfRangeException(nameof(config));
        var p = Begin(OpCode.SetGestures, 13);
        U32(p, id);
        p[4] = config.Mask;
        p[5] = config.TapCount;
        F32(p[6..], config.LongPressSeconds);
        p[10] = (byte)config.Axis;
        p[11] = (byte)config.Swipe;
        p[12] = config.Flags;
    }

    // Opcode 61: u32 id, u8 enabled, u8 refreshing, u32 completion revision.
    internal void SetRefresh(uint id, bool enabled, bool refreshing, uint revision)
    {
        RequireId(id);
        if (refreshing && !enabled)
            throw new ArgumentException("A refreshing control must be enabled.");
        var p = Begin(OpCode.SetRefresh, 10);
        U32(p, id);
        p[4] = enabled ? (byte)1 : (byte)0;
        p[5] = refreshing ? (byte)1 : (byte)0;
        U32(p[6..], revision);
    }

    // Opcode 62: u32 id, u8 leading count, u8 trailing count, then per action
    // u8 destructive, RGBA background, RGBA foreground, u32 length, UTF-8 title.
    internal void SetSwipeActions(
        uint id,
        IReadOnlyList<SwipeAction> leading,
        IReadOnlyList<SwipeAction> trailing
    )
    {
        RequireId(id);
        ArgumentNullException.ThrowIfNull(leading);
        ArgumentNullException.ThrowIfNull(trailing);
        if (leading.Count > 3 || trailing.Count > 3)
            throw new ArgumentOutOfRangeException(nameof(leading));
        int length = 6;
        foreach (var action in leading.Concat(trailing))
            length = checked(length + 13 + Utf8.GetByteCount(action.Title));
        var p = Begin(OpCode.SetSwipeActions, length);
        U32(p, id);
        p[4] = (byte)leading.Count;
        p[5] = (byte)trailing.Count;
        int offset = 6;
        foreach (var action in leading.Concat(trailing))
        {
            p[offset] = action.IsDestructive ? (byte)1 : (byte)0;
            Rgba(p[(offset + 1)..], action.Background);
            Rgba(p[(offset + 5)..], action.Foreground);
            int count = Utf8.GetBytes(action.Title, p[(offset + 13)..]);
            U32(p[(offset + 9)..], (uint)count);
            offset += 13 + count;
        }
    }
}
