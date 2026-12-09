using System.Runtime.InteropServices;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Views.Accessibility;
using Android.Views.InputMethods;
using Android.Widget;
using DotNative;
using DotNative.Skia;
using SkiaSharp;

namespace DotNative.Generated;

internal sealed class MobileSkiaHost : IDisposable
{
    private readonly SkiaRenderer renderer;
    private readonly RenderHost host;
    private readonly GpuView view;
    private readonly Editor editor;
    private readonly Activity activity;
    private uint editingId;
    private bool syncing;
    private TextInputOptions? inputOptions;
    private long revision = -1;
    private long accessibilityRevision = -1;
    private int semanticsHash;
    private readonly float density;

    internal MobileSkiaHost(SkiaRenderer renderer, RenderHost host)
    {
        this.renderer = renderer;
        this.host = host;
        activity =
            ManagedApplication.CurrentActivity
            ?? throw new InvalidOperationException("Android activity is unavailable.");
        density = activity.Resources!.DisplayMetrics!.Density;
        var content = (ViewGroup)activity.FindViewById(Android.Resource.Id.Content)!;
        var safe = (ViewGroup)content.GetChildAt(0)!;
        var mount = safe; // Sibling of the native NodeView: it only accepts native node children.
        view = new GpuView(activity, this);
        mount.AddView(view, new ViewGroup.LayoutParams(-1, -1));
        editor = new Editor(activity, Edited)
        {
            Alpha = 0,
            ImportantForAccessibility = ImportantForAccessibility.No,
        };
        editor.TextChanged += (_, _) => Edited();
        editor.EditorAction += (_, e) =>
        {
            if (renderer.TextInput is { Multiline: true, Input.Action: TextInputAction.Default })
            {
                e.Handled = false;
                return;
            }
            if (renderer.TextInput?.Input.Action == TextInputAction.Next)
            {
                renderer.FocusNext(host);
                SyncEditor();
            }
            else
                renderer.SubmitText(host);
            e.Handled = true;
        };
        mount.AddView(editor, new ViewGroup.LayoutParams(1, 1));
        Console.WriteLine("DotNative Skia: Android EGL surface attached");
    }

    internal void Tick()
    {
        SyncEditor();
        if (
            revision != renderer.Revision
            || view.Dirty
            || accessibilityRevision != host.AccessibilityRevision
        )
        {
            if (view.Paint(renderer, density))
                revision = renderer.Revision;
            accessibilityRevision = host.AccessibilityRevision;
            var hash = new HashCode();
            foreach (var node in renderer.AccessibilityNodes(host))
            {
                hash.Add(node.Id);
                hash.Add(node.Label);
                hash.Add(node.Value);
                hash.Add(node.Enabled);
                hash.Add(node.Bounds);
                hash.Add(node.Role);
            }
            int value = hash.ToHashCode();
            if (value != semanticsHash)
            {
                semanticsHash = value;
                view.SendAccessibilityEvent(EventTypes.WindowContentChanged);
            }
        }
    }

    private void SyncEditor()
    {
        var input = renderer.TextInput;
        var ime = (InputMethodManager)activity.GetSystemService(Context.InputMethodService)!;
        if (input is null)
        {
            if (editingId != 0)
            {
                ime.HideSoftInputFromWindow(editor.WindowToken, 0);
                editor.ClearFocus();
            }
            editingId = 0;
            return;
        }
        syncing = true;
        try
        {
            bool changed = editingId != input.Id;
            editingId = input.Id;
            if (changed || inputOptions != input.Input)
            {
                inputOptions = input.Input;
                editor.InputType =
                    InputTypes.ClassText
                    | (
                        input.Password ? InputTypes.TextVariationPassword
                        : input.Multiline ? InputTypes.TextFlagMultiLine
                        : InputTypes.TextVariationNormal
                    );
                editor.InputType = input.Password
                    ? InputTypes.ClassText | InputTypes.TextVariationPassword
                    : input.Input.Keyboard switch
                    {
                        TextKeyboard.Email => InputTypes.ClassText
                            | InputTypes.TextVariationEmailAddress,
                        TextKeyboard.Number => InputTypes.ClassNumber,
                        TextKeyboard.Decimal => InputTypes.ClassNumber
                            | InputTypes.NumberFlagDecimal,
                        TextKeyboard.Telephone => InputTypes.ClassPhone,
                        TextKeyboard.Url => InputTypes.ClassText | InputTypes.TextVariationUri,
                        _ => InputTypes.ClassText
                            | (input.Multiline ? InputTypes.TextFlagMultiLine : 0)
                            | (
                                input.Input.Autocorrect
                                    ? InputTypes.TextFlagAutoCorrect
                                    : InputTypes.TextFlagNoSuggestions
                            ),
                    };
                editor.ImeOptions = input.Input.Action switch
                {
                    TextInputAction.Next => ImeAction.Next,
                    TextInputAction.Done => ImeAction.Done,
                    TextInputAction.Search => ImeAction.Search,
                    TextInputAction.Send => ImeAction.Send,
                    TextInputAction.Go => ImeAction.Go,
                    _ => input.Multiline ? ImeAction.None : ImeAction.Done,
                };
                editor.SetSingleLine(!input.Multiline);
                if (editor.HasFocus)
                    ime.RestartInput(editor);
            }
            if (
                changed
                || (
                    (
                        editor.EditableText is not { } editable
                        || BaseInputConnection.GetComposingSpanStart(editable) < 0
                    )
                    && editor.Text != input.Text
                )
            )
            {
                editor.Text = input.Text;
                editor.SetSelection(input.Text.Length);
            }
            if (!editor.HasFocus)
            {
                editor.RequestFocus();
                ime.ShowSoftInput(editor, ShowFlags.Implicit);
            }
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
        string text = editor.Text ?? "";
        int start = Math.Clamp(
            Math.Min(editor.SelectionStart, editor.SelectionEnd),
            0,
            text.Length
        );
        int length = Math.Clamp(
            Math.Abs(editor.SelectionEnd - editor.SelectionStart),
            0,
            text.Length - start
        );
        bool composing =
            editor.EditableText is { } editable
            && BaseInputConnection.GetComposingSpanStart(editable) >= 0;
        renderer.UpdateEditing(input.Id, text, start, length, composing);
        if (!composing)
            renderer.CommitText(host, input.Id, text);
    }

    private sealed class Editor(Context context, System.Action changed) : EditText(context)
    {
        protected override void OnSelectionChanged(int start, int end)
        {
            base.OnSelectionChanged(start, end);
            changed?.Invoke();
        }
    }

    public void Dispose()
    {
        (
            (InputMethodManager)activity.GetSystemService(Context.InputMethodService)!
        ).HideSoftInputFromWindow(editor.WindowToken, 0);
        ((ViewGroup?)editor.Parent)?.RemoveView(editor);
        editor.Dispose();
        ((ViewGroup?)view.Parent)?.RemoveView(view);
        view.Release();
        view.Dispose();
    }

    private sealed class GpuView : TextureView, TextureView.ISurfaceTextureListener
    {
        private readonly MobileSkiaHost owner;
        private nint display,
            context,
            surface,
            window;
        private GRContext? skia;
        private Surface? androidSurface;
        private readonly Nodes nodes;
        private float downX,
            downY,
            lastY;
        private bool dragging;
        internal bool Dirty = true;

        public GpuView(Context context, MobileSkiaHost owner)
            : base(context)
        {
            this.owner = owner;
            SurfaceTextureListener = this;
            Focusable = true;
            ImportantForAccessibility = ImportantForAccessibility.Yes;
            nodes = new(this, owner);
        }

        public override AccessibilityNodeProvider? AccessibilityNodeProvider => nodes;

        protected override bool DispatchHoverEvent(MotionEvent? e)
        {
            var manager = (AccessibilityManager)
                Context!.GetSystemService(Context.AccessibilityService)!;
            if (e is not null && manager.IsTouchExplorationEnabled)
            {
                nodes.Hover(
                    e.ActionMasked == MotionEventActions.HoverExit ? -1
                    : owner
                        .renderer.AccessibilityNodes(owner.host)
                        .LastOrDefault(n =>
                            n.Bounds.Contains(e.GetX() / owner.density, e.GetY() / owner.density)
                        )
                        ?.Id
                        is { } id
                        ? (int)id
                    : -1
                );
                return true;
            }
            return base.DispatchHoverEvent(e);
        }

        public override bool OnTouchEvent(MotionEvent? e)
        {
            if (e is null)
                return false;
            float x = e.GetX() / owner.density,
                y = e.GetY() / owner.density;
            switch (e.ActionMasked)
            {
                case MotionEventActions.Down:
                    downX = x;
                    downY = lastY = y;
                    dragging = false;
                    return true;
                case MotionEventActions.Move:
                    dragging |= Math.Abs(y - downY) > 8 || Math.Abs(x - downX) > 8;
                    if (dragging)
                        owner.renderer.ScrollBy(owner.host, x, y, lastY - y);
                    lastY = y;
                    return true;
                case MotionEventActions.Up:
                    if (!dragging)
                    {
                        owner.renderer.Activate(owner.host, x, y);
                        owner.SyncEditor();
                    }
                    return true;
                case MotionEventActions.Cancel:
                    dragging = false;
                    return true;
            }
            return true;
        }

        public void OnSurfaceTextureAvailable(SurfaceTexture texture, int width, int height)
        {
            Release();
            androidSurface = new Surface(texture);
            window = Egl.ANativeWindow_fromSurface(JNIEnv.Handle, androidSurface.Handle);
            display = Egl.eglGetDisplay(0);
            if (window == 0 || Egl.eglInitialize(display, out _, out _) == 0)
                throw new InvalidOperationException("EGL initialization failed.");
            int[] attributes =
            [
                0x3024,
                8,
                0x3023,
                8,
                0x3022,
                8,
                0x3021,
                8,
                0x3026,
                8,
                0x3033,
                4,
                0x3040,
                4,
                0x3038,
            ];
            var configs = new nint[1];
            if (
                Egl.eglChooseConfig(display, attributes, configs, 1, out int count) == 0
                || count == 0
            )
                throw new InvalidOperationException("No EGL window config.");
            context = Egl.eglCreateContext(display, configs[0], 0, [0x3098, 2, 0x3038]);
            surface = Egl.eglCreateWindowSurface(display, configs[0], window, [0x3038]);
            MakeCurrent();
            using var gl = GRGlInterface.CreateGles(Egl.eglGetProcAddress);
            skia =
                GRContext.CreateGl(gl)
                ?? throw new InvalidOperationException("Skia GLES context creation failed.");
            Dirty = true;
        }

        public void OnSurfaceTextureSizeChanged(SurfaceTexture texture, int width, int height) =>
            Dirty = true;

        public bool OnSurfaceTextureDestroyed(SurfaceTexture texture)
        {
            Release();
            return true;
        }

        public void OnSurfaceTextureUpdated(SurfaceTexture texture) { }

        private void MakeCurrent()
        {
            if (
                context == 0
                || surface == 0
                || Egl.eglMakeCurrent(display, surface, surface, context) == 0
            )
                throw new InvalidOperationException("EGL context is unavailable.");
        }

        internal bool Paint(SkiaRenderer renderer, float density)
        {
            if (skia is null || Width <= 0 || Height <= 0)
                return false;
            MakeCurrent();
            using var target = new GRBackendRenderTarget(
                Width,
                Height,
                0,
                8,
                new GRGlFramebufferInfo(0, 0x8058)
            );
            using var frame =
                SKSurface.Create(skia, target, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888)
                ?? throw new InvalidOperationException("Skia GLES surface creation failed.");
            frame.Canvas.Clear(SKColors.White);
            frame.Canvas.Scale(density);
            renderer.Draw(frame.Canvas);
            frame.Flush();
            skia.Flush();
            skia.Submit();
            if (Egl.eglSwapBuffers(display, surface) == 0)
                throw new InvalidOperationException("EGL swap failed.");
            Dirty = false;
            return true;
        }

        internal void Release()
        {
            if (context != 0 && surface != 0)
                Egl.eglMakeCurrent(display, surface, surface, context);
            skia?.Dispose();
            skia = null;
            if (display != 0)
            {
                Egl.eglMakeCurrent(display, 0, 0, 0);
                if (surface != 0)
                    Egl.eglDestroySurface(display, surface);
                if (context != 0)
                    Egl.eglDestroyContext(display, context);
                Egl.eglTerminate(display);
            }
            if (window != 0)
                Egl.ANativeWindow_release(window);
            androidSurface?.Dispose();
            androidSurface = null;
            display = context = surface = window = 0;
        }
    }

    private sealed class Nodes(GpuView view, MobileSkiaHost owner) : AccessibilityNodeProvider
    {
        private int focus = -1,
            hover = -1;

        internal void Hover(int id)
        {
            if (hover == id)
                return;
            if (hover != -1)
                Send(hover, EventTypes.ViewHoverExit);
            hover = id;
            if (hover != -1)
                Send(hover, EventTypes.ViewHoverEnter);
        }

        private void Send(int id, EventTypes type)
        {
            using var e = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? new AccessibilityEvent { EventType = type }
                : AccessibilityEvent.Obtain(type)!;
            e.SetSource(view, id);
            view.Parent?.RequestSendAccessibilityEvent(view, e);
        }

        public override AccessibilityNodeInfo? FindFocus(NodeFocus type)
        {
            int id =
                type == NodeFocus.Accessibility ? focus : (int)(owner.renderer.TextInput?.Id ?? 0);
            return id > 0 ? CreateAccessibilityNodeInfo(id) : null;
        }

        public override AccessibilityNodeInfo? CreateAccessibilityNodeInfo(int id)
        {
            var info = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? new AccessibilityNodeInfo()
                : AccessibilityNodeInfo.Obtain()!;
            if (id == -1)
            {
                view.OnInitializeAccessibilityNodeInfo(info);
                info.SetSource(view);
                foreach (var node in owner.renderer.AccessibilityNodes(owner.host))
                    info.AddChild(view, (int)node.Id);
                return info;
            }
            var item = owner
                .renderer.AccessibilityNodes(owner.host)
                .FirstOrDefault(n => n.Id == (uint)id);
            if (item is null)
            {
                info.Dispose();
                return null;
            }
            info.SetSource(view, id);
            info.SetParent(view);
            info.PackageName = owner.activity.PackageName;
            info.ClassName =
                item.Role == SkiaAccessibilityRole.Button ? "android.widget.Button"
                : item.Role == SkiaAccessibilityRole.TextField ? "android.widget.EditText"
                : item.Role == SkiaAccessibilityRole.ScrollView ? "android.widget.ScrollView"
                : item.Role == SkiaAccessibilityRole.Image ? "android.widget.ImageView"
                : "android.widget.TextView";
            info.Text = item.Role == SkiaAccessibilityRole.TextField ? item.Value : item.Label;
            info.ContentDescription = item.Label;
            info.AccessibilityFocused = focus == id;
            info.Password = item.Password;
            info.Enabled = item.Enabled;
            info.VisibleToUser = true;
            info.Focusable = true;
            info.Focused = owner.renderer.TextInput?.Id == (uint)id;
            info.Editable = item.Role == SkiaAccessibilityRole.TextField;
            info.Clickable =
                item.Enabled
                && item.Role is SkiaAccessibilityRole.Button or SkiaAccessibilityRole.TextField;
            info.Scrollable = item.Role == SkiaAccessibilityRole.ScrollView;
            var b = item.Bounds;
            int[] origin = new int[2];
            view.GetLocationOnScreen(origin);
            var rect = new Rect(
                (int)(b.Left * owner.density),
                (int)(b.Top * owner.density),
                (int)(b.Right * owner.density),
                (int)(b.Bottom * owner.density)
            );
            rect.Offset(origin[0], origin[1]);
            info.SetBoundsInScreen(rect);
            if (item.Enabled && item.Role == SkiaAccessibilityRole.TextField)
                info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionSetText);
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionAccessibilityFocus);
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionClearAccessibilityFocus);
            if (item.Enabled && item.Role == SkiaAccessibilityRole.ScrollView)
            {
                info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionScrollForward);
                info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionScrollBackward);
            }
            if (info.Clickable)
                info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionClick);
            return info;
        }

        public override bool PerformAction(
            int id,
            Android.Views.Accessibility.Action action,
            Bundle? arguments
        )
        {
            if (
                action
                is Android.Views.Accessibility.Action.ScrollForward
                    or Android.Views.Accessibility.Action.ScrollBackward
            )
                return owner.renderer.AccessibilityScroll(
                    owner.host,
                    (uint)id,
                    action == Android.Views.Accessibility.Action.ScrollForward
                );
            if (action == Android.Views.Accessibility.Action.SetText)
            {
                var node = owner
                    .renderer.AccessibilityNodes(owner.host)
                    .FirstOrDefault(n =>
                        n.Id == (uint)id && n.Role == SkiaAccessibilityRole.TextField && n.Enabled
                    );
                if (node is null)
                    return false;
                owner.renderer.SetFocus(owner.host, (uint)id);
                string value =
                    arguments?.GetCharSequence(
                        AccessibilityNodeInfo.ActionArgumentSetTextCharsequence
                    ) ?? "";
                owner.renderer.UpdateEditing((uint)id, value, value.Length, 0);
                owner.renderer.CommitText(owner.host, (uint)id, value);
                owner.SyncEditor();
                return true;
            }
            if (action == Android.Views.Accessibility.Action.Click)
            {
                bool result = owner.renderer.AccessibilityActivate(owner.host, (uint)id);
                owner.SyncEditor();
                return result;
            }
            if (
                action
                is Android.Views.Accessibility.Action.AccessibilityFocus
                    or Android.Views.Accessibility.Action.ClearAccessibilityFocus
            )
            {
                if (action == Android.Views.Accessibility.Action.AccessibilityFocus)
                {
                    if (!owner.renderer.AccessibilityNodes(owner.host).Any(n => n.Id == (uint)id))
                        return false;
                    if (focus == id)
                        return false;
                    if (focus != -1)
                        Send(focus, EventTypes.ViewAccessibilityFocusCleared);
                    focus = id;
                    Send(id, EventTypes.ViewAccessibilityFocused);
                }
                else
                {
                    if (focus != id)
                        return false;
                    focus = -1;
                    Send(id, EventTypes.ViewAccessibilityFocusCleared);
                }
                return true;
            }
            return false;
        }
    }

    private static class Egl
    {
        [DllImport("libandroid.so")]
        internal static extern nint ANativeWindow_fromSurface(nint env, nint surface);

        [DllImport("libandroid.so")]
        internal static extern void ANativeWindow_release(nint window);

        [DllImport("libEGL.so")]
        internal static extern nint eglGetProcAddress([MarshalAs(UnmanagedType.LPStr)] string name);

        [DllImport("libEGL.so")]
        internal static extern nint eglGetDisplay(nint display);

        [DllImport("libEGL.so")]
        internal static extern int eglInitialize(nint display, out int major, out int minor);

        [DllImport("libEGL.so")]
        internal static extern int eglChooseConfig(
            nint display,
            int[] attributes,
            nint[] configs,
            int capacity,
            out int count
        );

        [DllImport("libEGL.so")]
        internal static extern nint eglCreateContext(
            nint display,
            nint config,
            nint shared,
            int[] attributes
        );

        [DllImport("libEGL.so")]
        internal static extern nint eglCreateWindowSurface(
            nint display,
            nint config,
            nint window,
            int[] attributes
        );

        [DllImport("libEGL.so")]
        internal static extern int eglMakeCurrent(nint display, nint draw, nint read, nint context);

        [DllImport("libEGL.so")]
        internal static extern int eglSwapBuffers(nint display, nint surface);

        [DllImport("libEGL.so")]
        internal static extern int eglDestroySurface(nint display, nint surface);

        [DllImport("libEGL.so")]
        internal static extern int eglDestroyContext(nint display, nint context);

        [DllImport("libEGL.so")]
        internal static extern int eglTerminate(nint display);
    }
}
