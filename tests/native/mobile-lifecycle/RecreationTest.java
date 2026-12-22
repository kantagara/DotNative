package com.dotnative.runtime;

import android.app.Instrumentation;
import android.content.pm.ActivityInfo;
import android.content.res.Configuration;
import android.os.SystemClock;
import android.test.ActivityInstrumentationTestCase2;
import android.view.View;
import android.view.ViewGroup;
import android.widget.EditText;
import android.widget.TextView;
import android.text.InputType;
import android.text.method.PasswordTransformationMethod;
import android.view.inputmethod.BaseInputConnection;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputConnection;
import java.io.File;
import java.util.function.BooleanSupplier;

/** Runs only in the disposable lifecycle app's instrumentation APK. */
@SuppressWarnings("deprecation")
public final class RecreationTest extends ActivityInstrumentationTestCase2<NativeHost> {
    public RecreationTest() { super(NativeHost.class); }

    private EditText editor(View view, boolean password) {
        if (view instanceof EditText field && view.isShown()
                && (field.getTransformationMethod() instanceof PasswordTransformationMethod) == password)
            return field;
        if (view instanceof ViewGroup group) {
            for (int i = 0; i < group.getChildCount(); ++i) {
                EditText match = editor(group.getChildAt(i), password);
                if (match != null) return match;
            }
        }
        return null;
    }

    private EditText editor(NativeHost host) {
        return editor(host.getWindow().getDecorView(), false);
    }

    private void await(String message, BooleanSupplier check) {
        long deadline = SystemClock.uptimeMillis() + 10000;
        boolean[] done = {false};
        while (SystemClock.uptimeMillis() < deadline) {
            getInstrumentation().runOnMainSync(() -> done[0] = check.getAsBoolean());
            if (done[0]) return;
            SystemClock.sleep(50);
        }
        fail(message);
    }

    private boolean hasLabel(View view, String label) {
        if (view instanceof TextView text && label.contentEquals(text.getText()) && text.isShown())
            return true;
        if (view instanceof ViewGroup group) {
            for (int i = 0; i < group.getChildCount(); ++i)
                if (hasLabel(group.getChildAt(i), label)) return true;
        }
        return false;
    }

    private void verifyInput(NativeHost host) {
        Instrumentation test = getInstrumentation();
        View root = host.getWindow().getDecorView();
        InputConnection[] input = new InputConnection[1];
        test.runOnMainSync(() -> {
            // Do not send fixture data to an autofill provider.
            root.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS);
            EditText field = editor(host);
            assertTrue(field.requestFocus());
            input[0] = field.onCreateInputConnection(new EditorInfo());
            assertNotNull(input[0]);
            assertTrue(input[0].setComposingText("하", 1));
        });
        await("Managed composition echo missing", () -> hasLabel(root, "Draft length 1"));
        test.runOnMainSync(() -> {
            EditText field = editor(host);
            assertEquals(0, BaseInputConnection.getComposingSpanStart(field.getText()));
            assertEquals(1, BaseInputConnection.getComposingSpanEnd(field.getText()));
            assertTrue(input[0].setComposingText("한", 1));
            assertTrue(input[0].commitText("한글", 1));
        });
        await("Managed commit missing", () -> hasLabel(root, "Draft length 2"));
        test.runOnMainSync(() -> {
            EditText field = editor(host);
            assertEquals("한글", field.getText().toString());
            assertEquals(-1, BaseInputConnection.getComposingSpanStart(field.getText()));
            assertEquals(2, field.getSelectionStart());
            EditText masked = editor(root, true);
            assertNotNull(masked);
            assertEquals(View.AUTOFILL_HINT_PASSWORD, masked.getAutofillHints()[0]);
            assertTrue(masked.requestFocus());
            EditorInfo info = new EditorInfo();
            InputConnection connection = masked.onCreateInputConnection(info);
            assertNotNull(connection);
            assertEquals(InputType.TYPE_TEXT_VARIATION_PASSWORD,
                    info.inputType & InputType.TYPE_MASK_VARIATION);
            assertEquals(EditorInfo.IME_ACTION_DONE, info.imeOptions & EditorInfo.IME_MASK_ACTION);
            assertTrue(connection.commitText("fixture", 1));
        });
        await("Managed masked edit missing", () -> hasLabel(root, "Masked length 7"));
        test.runOnMainSync(() -> {
            EditText masked = editor(root, true);
            assertEquals("fixture", masked.getText().toString());
            CharSequence rendered = masked.getLayout().getText();
            assertEquals(7, rendered.length());
            for (int i = 0; i < rendered.length(); ++i)
                assertFalse("Unmasked character", Character.isLetterOrDigit(rendered.charAt(i)));
            masked.setText("");
        });
    }

    public void testRotateAndRecreate() throws Exception {
        Instrumentation test = getInstrumentation();
        File root = test.getTargetContext().getDataDir();
        assertTrue(new File(root, "lifecycle.log.recreate").createNewFile());
        NativeHost host = getActivity();
        await("Missing editor or checkpoint", () -> editor(host) != null &&
                new File(root, "lifecycle.log.checkpoint.A").exists());
        verifyInput(host);
        int initial = host.getResources().getConfiguration().orientation;
        int other = initial == Configuration.ORIENTATION_PORTRAIT
                ? Configuration.ORIENTATION_LANDSCAPE : Configuration.ORIENTATION_PORTRAIT;
        test.runOnMainSync(() -> {
            EditText field = editor(host);
            field.requestFocus();
            field.setText("Draft 123");
            field.setSelection(2, 5);
        });
        for (int orientation : new int[]{other, initial}) {
            test.runOnMainSync(() -> host.setRequestedOrientation(
                    orientation == Configuration.ORIENTATION_LANDSCAPE
                    ? ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE : ActivityInfo.SCREEN_ORIENTATION_PORTRAIT));
            await("Orientation or focus did not settle", () ->
                    host.getResources().getConfiguration().orientation == orientation &&
                    editor(host) != null && editor(host).hasFocus() &&
                    (host.getWindow().getDecorView().getWidth() > host.getWindow().getDecorView().getHeight())
                            == (orientation == Configuration.ORIENTATION_LANDSCAPE));
            test.runOnMainSync(() -> {
                EditText field = editor(host);
                assertEquals("Draft 123", field.getText().toString());
                assertEquals(2, field.getSelectionStart());
                assertEquals(5, field.getSelectionEnd());
            });
        }
        Instrumentation.ActivityMonitor monitor = test.addMonitor(NativeHost.class.getName(), null, false);
        test.runOnMainSync(host::recreate);
        NativeHost next = (NativeHost)test.waitForMonitorWithTimeout(monitor, 10000);
        assertNotNull("Missing replacement Activity", next);
        assertNotSame(host, next);
        await("Room was not restored", () -> host.isDestroyed() && editor(next) != null);
        test.runOnMainSync(next::finish);
    }
}
