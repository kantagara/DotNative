using System.Buffers.Binary;

namespace DotNative;

// Opcodes 65–73: Picker, DatePicker, WebView and dialogs. See docs/protocol.md.
public sealed partial class CommandBuffer
{
    private static int StringSize(string value) => checked(4 + Utf8.GetByteCount(value));

    private static Span<byte> WriteString(Span<byte> p, string value)
    {
        int count = Utf8.GetBytes(value.AsSpan(), p[4..]);
        U32(p, (uint)count);
        return p[(4 + count)..];
    }

    internal void SetPicker(uint id, Picker picker)
    {
        RequireId(id);
        int size = checked(13 + StringSize(picker.Placeholder) + picker.Options.Sum(StringSize));
        var p = Begin(OpCode.SetPicker, size);
        U32(p, id);
        BinaryPrimitives.WriteInt32LittleEndian(p[4..], picker.SelectedIndex);
        p[8] = (byte)picker.Presentation;
        U32(p[9..], (uint)picker.Options.Count);
        p = WriteString(p[13..], picker.Placeholder);
        foreach (var option in picker.Options)
            p = WriteString(p, option);
    }

    internal void SetDatePicker(uint id, DatePicker picker)
    {
        RequireId(id);
        if (!Enum.IsDefined(picker.Presentation))
            throw new ArgumentOutOfRangeException(nameof(picker));
        var p = Begin(OpCode.SetDatePicker, 31);
        U32(p, id);
        p[4] = (byte)picker.Mode;
        p[5] = (byte)picker.Presentation;
        p[6] = (byte)((picker.Minimum is null ? 0 : 1) | (picker.Maximum is null ? 0 : 2));
        BinaryPrimitives.WriteInt64LittleEndian(p[7..], picker.Value);
        BinaryPrimitives.WriteInt64LittleEndian(p[15..], picker.Minimum ?? 0);
        BinaryPrimitives.WriteInt64LittleEndian(p[23..], picker.Maximum ?? 0);
    }

    internal void SetWebSource(uint id, uint revision, WebView view)
    {
        RequireId(id);
        (byte kind, string content, string baseUrl) = view.Url is { } url
            ? ((byte)1, url.AbsoluteUri, "")
            : ((byte)2, view.Html ?? "", view.BaseUrl?.AbsoluteUri ?? "");
        var p = Begin(OpCode.SetWebSource, checked(9 + StringSize(content) + StringSize(baseUrl)));
        U32(p, id);
        U32(p[4..], revision);
        p[8] = kind;
        WriteString(WriteString(p[9..], content), baseUrl);
    }

    internal void SetWebPolicy(uint id, WebView view)
    {
        RequireId(id);
        var hosts = view.AllowedHosts ?? [];
        var p = Begin(OpCode.SetWebPolicy, checked(9 + hosts.Sum(StringSize)));
        U32(p, id);
        p[4] = (byte)((view.AllowedHosts is null ? 0 : 1) | (view.JavaScriptEnabled ? 0 : 2));
        U32(p[5..], (uint)hosts.Count);
        p = p[9..];
        foreach (var host in hosts)
            p = WriteString(p, host);
    }

    internal void SetWebBridge(uint id, string name)
    {
        RequireId(id);
        var p = Begin(OpCode.SetWebBridge, checked(4 + StringSize(name)));
        U32(p, id);
        WriteString(p[4..], name);
    }

    internal void EvaluateScript(uint id, uint request, string script)
    {
        RequireId(id);
        RequireId(request);
        var p = Begin(OpCode.EvaluateScript, checked(8 + StringSize(script)));
        U32(p, id);
        U32(p[4..], request);
        WriteString(p[8..], script);
    }

    internal void WebCommand(uint id, byte command, string argument)
    {
        RequireId(id);
        var p = Begin(OpCode.WebCommand, checked(5 + StringSize(argument)));
        U32(p, id);
        p[4] = command;
        WriteString(p[5..], argument);
    }

    internal void ShowDialog(uint request, DialogRequest dialog, uint anchor)
    {
        RequireId(request);
        int size = checked(
            14
            + StringSize(dialog.Title)
            + StringSize(dialog.Message)
            + StringSize(dialog.Placeholder)
            + StringSize(dialog.InitialText)
            + dialog.Buttons.Sum(b => checked(1 + StringSize(b.Label)))
        );
        var p = Begin(OpCode.ShowDialog, size);
        U32(p, request);
        p[4] = (byte)dialog.Style;
        p[5] = (byte)((dialog.HasTextInput ? 1 : 0) | (dialog.SecureTextInput ? 2 : 0));
        U32(p[6..], anchor);
        p = WriteString(p[10..], dialog.Title);
        p = WriteString(p, dialog.Message);
        p = WriteString(p, dialog.Placeholder);
        p = WriteString(p, dialog.InitialText);
        U32(p, (uint)dialog.Buttons.Count);
        p = p[4..];
        foreach (var button in dialog.Buttons)
        {
            p[0] = (byte)button.Role;
            p = WriteString(p[1..], button.Label);
        }
    }

    internal void DismissDialog(uint request)
    {
        RequireId(request);
        U32(Begin(OpCode.DismissDialog, 4), request);
    }
}
