# Text input

`TextField.Input` configures native iOS and Android editors. The default remains a
single-line text field. `OnSubmitted` receives the current native text when the
user invokes a keyboard action, and runs through the same UI dispatcher as
`OnChanged`. It does not log the text or automatically submit a network request.

```csharp
private readonly FocusNode passwordFocus = new();

new TextField(email.Value, value => email.Value = value)
{
    Placeholder = "Email",
    Input = new()
    {
        Keyboard = TextKeyboard.Email,
        Action = TextInputAction.Next,
        Autofill = TextAutofill.Username,
        Autocorrect = false,
    },
    OnSubmitted = _ => passwordFocus.RequestFocus(),
};

new TextField(password.Value, value => password.Value = value)
{
    Focus = passwordFocus,
    Input = new()
    {
        IsPassword = true,
        Action = TextInputAction.Done,
        Autofill = TextAutofill.Password,
    },
    OnSubmitted = _ => passwordFocus.Unfocus(),
};
```

`TextKeyboard` supports text, email, number, decimal, telephone and URL keyboards.
These are OS hints, not validation rules. Password mode uses the text password
editor and disables autocorrection, spell checking and automatic capitalization.
`TextAutofill` supports username, password, new password, email and one-time code;
the OS decides whether to offer a suggestion. Number-pad keyboards on iOS may
not display a return key; provide an explicit submit/dismiss button when needed.

The available actions are Default, Done, Next, Search, Send and Go. The application
owns focus traversal and completion. There is no implicit form submission.

For a chat composer or description:

```csharp
new TextField(message.Value, value => message.Value = value)
{
    Placeholder = "Message",
    Input = new()
    {
        IsMultiline = true,
        Action = TextInputAction.Send,
        Capitalization = TextCapitalization.Sentences,
    },
    OnSubmitted = SendMessage,
}.Height(100);
```

Multiline requires the text keyboard and cannot be combined with password mode.
With `Action = Default`, Return inserts a newline. An explicit action such as
Send invokes `OnSubmitted`. iOS uses UITextView; single-line fields use
UITextField. Android uses EditText. Changing `IsMultiline` replaces the native
editor and loses its native focus/selection; text remains controlled by `Value`.
Changing other options, including revealing a password, retains node identity.
The renderer leaves marked text alone and avoids replacing text when an edit
comes back unchanged through managed state.

Desktop editor support depends on the adapter.

| Adapter | Password | Multiline |
| --- | --- | --- |
| AppKit | Secure field | Native multiline editor covered by a smoke test |
| WinUI | PasswordBox without a password caret API | TextBox accepts returns and wraps |
| GTK 4 | Masked entry | GtkTextView in a scrollable container |

Check IME composition, focus and selection on each target. The WidgetSamples
mobile form demo appears only for iOS and Android. Applications can use window
insets to keep the focused field visible. Keep authentication and storage of
credentials separate from the editor.

## Forms and async submission

Create a `FormController` once per screen on the UI thread. Register the
fields outside `Build`. A validator returns a localized error or `null`.
This example shares a single submit path between the keyboard and a button.

~~~csharp
sealed class ProfileForm : IDisposable
{
    readonly FormController form = new();
    readonly FormField name;
    readonly State<string> status = new("");
    readonly Func<string, CancellationToken, Task> save;

    public ProfileForm(Func<string, CancellationToken, Task> save)
    {
        this.save = save;
        name = form.Register(new State<string>(""), text =>
            string.IsNullOrWhiteSpace(text) ? "Enter a display name" : null);
    }

    public Element Build() => new VStack(
        new TextField(name.State)
        {
            Focus = name.Focus,
            Input = new() { Action = TextInputAction.Done },
            OnSubmitted = text =>
            {
                name.State.Value = text;
                _ = SubmitAsync();
            },
        }.Enabled(name.IsEnabled && !form.IsBusy),
        new Text(name.Error ?? status.Value),
        new Button("Save", () => _ = SubmitAsync()).Enabled(!form.IsBusy),
        new Button("Cancel", form.Cancel).Enabled(form.IsBusy)
    );

    async Task SubmitAsync()
    {
        try
        {
            var result = await form.SubmitAsync(token => save(name.State.Value, token));
            if (result == FormResult.Submitted)
                status.Value = "Saved";
        }
        catch (Exception)
        {
            status.Value = "Save failed. Try again.";
        }
    }

    public void Dispose() => form.Dispose();
}
~~~

`new TextField(state)` reads a `State<string>` during the build and writes
edits back to it. The callback constructor remains available. Pass the native
submitted text into state before saving so the last edit reaches the handler.

- `ValidateAsync()` returns `Valid` or `Invalid` after checking enabled fields
  in registration order. Assign each field's `Focus` to its editor so the
  first invalid field can request focus. Render error messages explicitly.
  Mirror `IsEnabled` on the editor. Dispose a field when removing it.
- Use `validateAsync: (text, token) => CheckNameAsync(text, token)` for a
  `Task<string?>` check after local validation. Edits clear errors across
  the form and cancel pending validation, including cross-field checks.
- `SubmitAsync` runs the save callback only after successful validation.
  Duplicate validation or submission returns `Busy`. Cancellation returns
  `Canceled` and ignores stale validation results. Work must honor its token.
  Busy state lasts until the callback finishes. Cancellation cannot undo
  an external write. Other exceptions propagate to the awaiting caller.
- Start async work from a DotNative UI callback with its dispatcher context.
  `Reset()` requests cancellation and restores initial field values.
  Dispose the controller on screen teardown to cancel work and detach
  listeners. Keep separate controllers for independent or nested forms.

## Request a desktop selection or caret

Keep one `FocusNode` per editor across renders. Request a range from a UI
callback, for example to highlight the matching text in an editor.

```csharp
private readonly FocusNode editor = new();
private readonly State<string> note = new("Call Ada");

public override Element Build(BuildContext context) =>
    new VStack(
        new TextField(note) { Focus = editor },
        new Button("Find Ada", () =>
        {
            int start = note.Value.IndexOf("Ada", StringComparison.Ordinal);
            if (start >= 0)
                editor.RequestSelection(start, 3);
        }),
        new Button("Go to end", () => editor.RequestCaret(note.Value.Length))
    );
```

Each request asks for focus and applies once per mounted editor. The latest
request before a render wins. An unrelated render does not reselect the range.
Use `RequestFocus()` to request focus without specifying a selection.
These calls do not read back user selections.

Offsets and lengths use UTF-16 code units, as in C# strings. Both must be
nonnegative and their sum may be at most 16,777,216. The editor clamps to
its live text and rounds offsets inside surrogate pairs down. Choose grapheme
boundaries yourself for combining characters or joined emoji.

AppKit and GTK support single-line and multiline fields. WinUI supports
`TextBox`. A WinUI password box and mobile editors receive focus only.
An active IME composition can suppress a request. Issue another request
after composition finishes if needed.

## Verification

- `dotnet run --project tests/DotNative.Tests -c Release`: options, validation,
  resetting, fresh submit callbacks, disabled/deleted nodes and editor replacement.
- `cargo test --manifest-path native/core/Cargo.toml`: malformed payload rejection,
  transactional rollback, incompatible nodes and multiline replacement contract.
- `cargo build --manifest-path native/core/Cargo.toml --target aarch64-apple-ios-sim --example ios_input_smoke`
  followed by `xcrun simctl spawn booted "$PWD/native/core/target/aarch64-apple-ios-sim/debug/examples/ios_input_smoke"`:
  real UIKit traits, identity, multiline behavior and native submit callbacks.
  This executable invokes target/delegate callbacks; it is not an end-to-end
  software-keyboard or autofill test.
- The AppKit multiline smoke verifies focus and a selection across an unrelated
  update, then copies and pastes Unicode through a private pasteboard. It checks
  the resulting UTF-16 caret position and change event without touching the
  system clipboard.
- The desktop control checks exercise UTF-16 emoji selection, retained carets
  and surrogate boundaries in GTK Entry, GTK TextView and WinUI TextBox.
  The WinUI test routes Undo and Redo to the focused editor after insertion.
- WidgetSamples Android `TextInputTest`: actual EditText password transformation,
  selection, option reset, autofill hints and multiline/IME configuration.

Test real typing, IME composition, autofill and keyboard visibility on physical
phones before relying on them in a release application.
