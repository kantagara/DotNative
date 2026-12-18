using System.Runtime.InteropServices;
using CoreGraphics;
using DotNative;
using DotNative.Skia;
using Foundation;
using Metal;
using MetalKit;
using ObjCRuntime;
using SkiaSharp;
using UIKit;

namespace DotNative.Generated;

// The existing UIKit runner remains the owner of lifecycle, safe area and plugins.
// Metal and UIKit editing stay on its main thread, alongside the application session.
internal sealed class MobileSkiaHost : NSObject, IMTKViewDelegate
{
    private readonly SkiaRenderer renderer;
    private readonly RenderHost host;
    private readonly MTKView view;
    private readonly IMTLDevice device;
    private readonly IMTLCommandQueue queue;
    private readonly GRContext context;
    private readonly UITextView editor;
    private readonly EditorDelegate editorDelegate;
    private uint editingId;
    private bool syncing;
    private TextInputOptions? inputOptions;
    private float editorFontSize;
    private long revision = -1;
    private long accessibilityRevision = -1;
    private CGSize size;
    private bool drewFrame;
    private readonly Dictionary<uint, Accessible> accessibility = [];

    internal MobileSkiaHost(SkiaRenderer renderer, RenderHost host)
    {
        this.renderer = renderer;
        this.host = host;
        // The runner creates exactly one mount as the controller's first child.
        var window = UIApplication
            .SharedApplication.ConnectedScenes.OfType<UIWindowScene>()
            .SelectMany(s => s.Windows)
            .First(w => w.IsKeyWindow);
        var mount = window.RootViewController!.View!.Subviews[0];
        device =
            MTLDevice.SystemDefault ?? throw new InvalidOperationException("Metal is unavailable.");
        queue =
            device.CreateCommandQueue()
            ?? throw new InvalidOperationException("Metal queue creation failed.");
        using var backend = new GRMtlBackendContext
        {
            DeviceHandle = device.Handle,
            QueueHandle = queue.Handle,
        };
        context =
            GRContext.CreateMetal(backend)
            ?? throw new InvalidOperationException("Skia Metal context creation failed.");
        view = new MTKView(mount.Bounds, device)
        {
            FramebufferOnly = false,
            Paused = true,
            EnableSetNeedsDisplay = false,
            ColorPixelFormat = MTLPixelFormat.BGRA8Unorm,
            AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
        };
        view.Delegate = this;
        mount.AddSubview(view);
        editorDelegate = new(this);
        editor = new UITextView(new CGRect(0, 0, 1, 1))
        {
            Delegate = editorDelegate,
            BackgroundColor = UIColor.Clear,
            TextColor = UIColor.Clear,
            TintColor = UIColor.Clear,
            ScrollEnabled = false,
            AccessibilityLabel = "Text input",
        };
        view.AddSubview(editor);
        var tap = new UITapGestureRecognizer(g =>
        {
            var p = g.LocationInView(view);
            renderer.Activate(host, (float)p.X, (float)p.Y);
            SyncEditor();
        });
        view.AddGestureRecognizer(tap);
        var pan = new UIPanGestureRecognizer(g =>
        {
            var p = g.LocationInView(view);
            var delta = g.TranslationInView(view);
            renderer.ScrollBy(host, (float)p.X, (float)p.Y, -(float)delta.Y);
            g.SetTranslation(CGPoint.Empty, view);
        });
        view.AddGestureRecognizer(pan);
        Console.WriteLine("DotNative Skia: Metal surface attached");
    }

    internal void Tick()
    {
        SyncEditor();
        if (UIApplication.SharedApplication.ApplicationState != UIApplicationState.Active)
        {
            revision = -1;
            return;
        }
        if (view.Window is null || view.Bounds.Width <= 0 || view.Bounds.Height <= 0)
            return;
        if (
            revision == renderer.Revision
            && size == view.DrawableSize
            && accessibilityRevision == host.AccessibilityRevision
        )
            return;
        drewFrame = false;
        view.Draw();
        if (drewFrame)
        {
            revision = renderer.Revision;
            size = view.DrawableSize;
        }
        SyncAccessibility();
        accessibilityRevision = host.AccessibilityRevision;
    }

    public void DrawableSizeWillChange(MTKView view, CGSize size)
    {
        revision = -1;
    }

    public void Draw(MTKView view)
    {
        using var drawable = view.CurrentDrawable;
        if (drawable is null)
            return;
        using var target = new GRBackendRenderTarget(
            (int)drawable.Texture.Width,
            (int)drawable.Texture.Height,
            new GRMtlTextureInfo(drawable.Texture.Handle)
        );
        using var surface =
            SKSurface.Create(context, target, GRSurfaceOrigin.TopLeft, SKColorType.Bgra8888)
            ?? throw new InvalidOperationException("Skia Metal surface creation failed.");
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);
        canvas.Scale(
            (float)(drawable.Texture.Width / view.Bounds.Width),
            (float)(drawable.Texture.Height / view.Bounds.Height)
        );
        renderer.Draw(canvas);
        surface.Flush();
        context.Flush();
        context.Submit();
        using var command =
            queue.CommandBuffer()
            ?? throw new InvalidOperationException("Metal command buffer creation failed.");
        command.PresentDrawable(drawable);
        command.Commit();
        drewFrame = true;
    }

    private void SyncEditor()
    {
        var input = renderer.TextInput;
        if (input is null)
        {
            if (editingId != 0)
                editor.ResignFirstResponder();
            editingId = 0;
            editor.IsAccessibilityElement = false;
            return;
        }
        syncing = true;
        try
        {
            bool changed = editingId != input.Id;
            editingId = input.Id;
            if (inputOptions != input.Input)
            {
                inputOptions = input.Input;
                editor.SecureTextEntry = input.Password;
                editor.KeyboardType = input.Input.Keyboard switch
                {
                    TextKeyboard.Email => UIKeyboardType.EmailAddress,
                    TextKeyboard.Number => UIKeyboardType.NumberPad,
                    TextKeyboard.Decimal => UIKeyboardType.DecimalPad,
                    TextKeyboard.Telephone => UIKeyboardType.PhonePad,
                    TextKeyboard.Url => UIKeyboardType.Url,
                    _ => UIKeyboardType.Default,
                };
                editor.ReturnKeyType = input.Input.Action switch
                {
                    TextInputAction.Done => UIReturnKeyType.Done,
                    TextInputAction.Next => UIReturnKeyType.Next,
                    TextInputAction.Search => UIReturnKeyType.Search,
                    TextInputAction.Send => UIReturnKeyType.Send,
                    TextInputAction.Go => UIReturnKeyType.Go,
                    _ => UIReturnKeyType.Default,
                };
                editor.AutocorrectionType = input.Input.Autocorrect
                    ? UITextAutocorrectionType.Yes
                    : UITextAutocorrectionType.No;
                editor.AutocapitalizationType = input.Input.Capitalization switch
                {
                    TextCapitalization.Words => UITextAutocapitalizationType.Words,
                    TextCapitalization.Sentences => UITextAutocapitalizationType.Sentences,
                    TextCapitalization.Characters => UITextAutocapitalizationType.AllCharacters,
                    _ => UITextAutocapitalizationType.None,
                };
                editor.TextContentType = input.Input.Autofill switch
                {
                    TextAutofill.Username => UITextContentType.Username,
                    TextAutofill.Password => UITextContentType.Password,
                    TextAutofill.NewPassword => UITextContentType.NewPassword,
                    TextAutofill.Email => UITextContentType.EmailAddress,
                    TextAutofill.OneTimeCode => UITextContentType.OneTimeCode,
                    _ => new NSString(""),
                };
                if (editor.IsFirstResponder)
                    editor.ReloadInputViews();
            }
            if (editorFontSize != input.FontSize)
            {
                editorFontSize = input.FontSize;
                editor.Font = UIFont.SystemFontOfSize(input.FontSize);
            }
            if (changed || (editor.MarkedTextRange is null && editor.Text != input.Text))
                editor.Text = input.Text;
            var b = input.Bounds;
            // Native editor supplies OS IME/autofill; text and selection are painted by Skia.
            var frame = new CGRect(b.Left, b.Top, Math.Max(1, b.Width), Math.Max(1, b.Height));
            if (editor.Frame != frame)
                editor.Frame = frame;
            editor.UserInteractionEnabled = true;
            editor.AccessibilityIdentifier = "skia-editor";
            editor.IsAccessibilityElement = true;
            if (!editor.IsFirstResponder)
                editor.BecomeFirstResponder();
        }
        finally
        {
            syncing = false;
        }
    }

    private void Edited()
    {
        if (syncing || renderer.TextInput is not { } input)
            return;
        var selection = editor.SelectedRange;
        bool composing = editor.MarkedTextRange is not null;
        renderer.UpdateEditing(
            input.Id,
            editor.Text ?? "",
            (int)selection.Location,
            (int)selection.Length,
            composing
        );
        if (!composing)
            renderer.CommitText(host, input.Id, editor.Text ?? "");
    }

    private sealed class EditorDelegate(MobileSkiaHost owner) : UITextViewDelegate
    {
        public override void Changed(UITextView textView) => owner.Edited();

        public override void SelectionChanged(UITextView textView) => owner.Edited();

        public override bool ShouldChangeText(UITextView textView, NSRange range, string text)
        {
            if (text == "\n" && owner.renderer.TextInput is { Multiline: false })
            {
                if (owner.renderer.TextInput.Input.Action == TextInputAction.Next)
                {
                    owner.renderer.FocusNext(owner.host);
                    owner.SyncEditor();
                }
                else
                    owner.renderer.SubmitText(owner.host);
                return false;
            }
            return true;
        }
    }

    private void SyncAccessibility()
    {
        var elements = new List<NSObject>();
        var seen = new HashSet<uint>();
        foreach (var node in renderer.AccessibilityNodes(host))
        {
            seen.Add(node.Id);
            if (node.Id == editingId)
            {
                editor.AccessibilityLabel = node.Label;
                elements.Add(editor);
                continue;
            }
            if (!accessibility.TryGetValue(node.Id, out var item))
            {
                uint id = node.Id;
                item = new Accessible(
                    view,
                    () =>
                    {
                        bool handled = renderer.AccessibilityActivate(host, id);
                        SyncEditor();
                        return handled;
                    },
                    forward => renderer.AccessibilityScroll(host, id, forward)
                );
                accessibility.Add(id, item);
            }
            item.AccessibilityLabel = node.Label;
            item.AccessibilityValue = node.Password ? "" : node.Value;
            item.AccessibilityTraits = (ulong)(
                (
                    node.Role == SkiaAccessibilityRole.Button ? UIAccessibilityTrait.Button
                    : node.Role == SkiaAccessibilityRole.Text ? UIAccessibilityTrait.StaticText
                    : node.Role == SkiaAccessibilityRole.Image ? UIAccessibilityTrait.Image
                    : UIAccessibilityTrait.None
                ) | (node.Enabled ? UIAccessibilityTrait.None : UIAccessibilityTrait.NotEnabled)
            );
            item.AccessibilityFrameInContainerSpace = new CGRect(
                node.Bounds.Left,
                node.Bounds.Top,
                node.Bounds.Width,
                node.Bounds.Height
            );
            elements.Add(item);
        }
        using var array = NSArray.FromNSObjects(elements.ToArray());
        using var key = new NSString("accessibilityElements");
        view.SetValueForKey(array, key);
        foreach (uint id in accessibility.Keys.Where(id => !seen.Contains(id)).ToArray())
        {
            accessibility[id].Dispose();
            accessibility.Remove(id);
        }
    }

    private sealed class Accessible(
        NSObject container,
        Func<bool> activate,
        Func<bool, bool> scroll
    ) : UIAccessibilityElement(container)
    {
        [Export("accessibilityActivate")]
        public bool Activate() => activate();

        [Export("accessibilityScroll:")]
        public bool Scroll(UIAccessibilityScrollDirection direction)
        {
            if (
                direction
                is not (
                    UIAccessibilityScrollDirection.Down
                    or UIAccessibilityScrollDirection.Up
                    or UIAccessibilityScrollDirection.Left
                    or UIAccessibilityScrollDirection.Right
                )
            )
                return false;
            bool moved = scroll(
                direction
                    is UIAccessibilityScrollDirection.Down
                        or UIAccessibilityScrollDirection.Left
            );
            if (moved)
                UIAccessibility.PostNotification(
                    UIAccessibilityPostNotification.PageScrolled,
                    null
                );
            return moved;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            editor.ResignFirstResponder();
            editor.Delegate = null!;
            editor.RemoveFromSuperview();
            editor.Dispose();
            editorDelegate.Dispose();
            view.Delegate = null!;
            view.RemoveFromSuperview();
            view.Dispose();
            foreach (var item in accessibility.Values)
                item.Dispose();
            context.Dispose();
            queue.Dispose();
            device.Dispose();
        }
        base.Dispose(disposing);
    }
}
