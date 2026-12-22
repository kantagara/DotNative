package com.dotnative.runtime;

import android.app.Activity;
import android.os.Bundle;
import android.view.*;
import android.widget.*;
import android.graphics.drawable.GradientDrawable;
import android.util.TypedValue;
import androidx.recyclerview.widget.RecyclerView;
import androidx.recyclerview.widget.LinearLayoutManager;
import androidx.recyclerview.widget.DiffUtil;

/** Native controls only. Rust owns the model and Taffy layout; C# owns state. */
public final class NativeHost extends Activity implements Choreographer.FrameCallback {
    static { System.loadLibrary(BuildConfig.DOTNATIVE_LIBRARY); }
    private static native int start(NativeHost host, float width, float height);
    private static native int resize(float width, float height);
    private static native int windowInsets(float top, float bottom, float keyboard);
    private static native int tick();
    private static native int stop();
    private static native int activity(int activity);
    private static native int accessibility(int reduceMotion,float fontScale,int highContrast);
    private static native int systemTheme(int theme);
    private static native int locale(String tags, int direction);
    private static native void click(int id);
    private static native void event(int id,int kind,float value,String text);
    private static native boolean webNavigation(int id,String url);
    private static native boolean webBridgeAllows(int id,String url);
    private static native void dateSelected(int id,double millis);
    // The core's event queue belongs to the main thread. Callbacks from other threads
    // (plugins, platform views, executors) are marshalled instead of being lost.
    static void emit(int id,int kind,float value,String text){
        if(android.os.Looper.myLooper()==android.os.Looper.getMainLooper())event(id,kind,value,text);
        else mainHandler.post(()->event(id,kind,value,text));
    }
    static void emitClick(int id){
        if(android.os.Looper.myLooper()==android.os.Looper.getMainLooper())click(id);
        else mainHandler.post(()->click(id));
    }
    private NodeView mount;
    private FrameLayout safeArea;
    private int chromeBackground;
    private boolean chromeApplied;
    private TextView measureText;
    private Button measureButton;
    // Detached, lazy prototypes: at most one per supported control kind.
    private final android.util.SparseArray<View> measureControls = new android.util.SparseArray<>();
    private boolean started, resumed, visible, destroyed;
    private static boolean runtimeStopping;
    private static final android.os.Handler mainHandler = new android.os.Handler(android.os.Looper.getMainLooper());
    public interface PlatformViewFactory {
        View create(int nodeId);
        default void rebind(View child, int nodeId) {}
        default void detach(View child, int nodeId) {}
    }
    private static final java.util.Map<String, PlatformViewFactory> platformViewFactories = new java.util.HashMap<>();
    public static void registerPlatformView(String type, PlatformViewFactory factory) {
        if (type == null || factory == null || type.isEmpty() || type.length() > 64) throw new IllegalArgumentException("platform view type");
        for (int i = 0; i < type.length(); i++) {
            char c = type.charAt(i);
            boolean ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
            if (!ok) throw new IllegalArgumentException("platform view type");
        }
        platformViewFactories.put(type, factory);
    }
    private float density;
    private static void check(int status) { if(status!=0) throw new IllegalStateException("DotNative native failure: "+status); }
    static final String TAG = "DotNative";
    // Runner configuration is declared in AndroidManifest.xml <application> meta-data so
    // every app shares this file unchanged (tests/DotNative.Template.Tests checks drift):
    //   com.dotnative.edgeToEdge (bool): draw under system bars; the app applies safe areas
    //       from the published top/bottom insets. Default false pads the root instead.
    //   com.dotnative.dataDirectoryVariable / com.dotnative.dataDirectoryName (string):
    //       export <filesDir>/<name> under an app-specific environment variable.
    // DOTNATIVE_DATA_DIRECTORY always names the app's private files directory.
    private boolean edgeToEdge;
    private android.os.Bundle runnerConfiguration() {
        try {
            android.os.Bundle data = getPackageManager().getApplicationInfo(getPackageName(), android.content.pm.PackageManager.GET_META_DATA).metaData;
            return data != null ? data : new android.os.Bundle();
        } catch (android.content.pm.PackageManager.NameNotFoundException error) {
            return new android.os.Bundle();
        }
    }
    private void configureEnvironment(android.os.Bundle configuration) {
        String files = getFilesDir().getAbsolutePath();
        String variable = configuration.getString("com.dotnative.dataDirectoryVariable");
        String name = configuration.getString("com.dotnative.dataDirectoryName");
        try {
            android.system.Os.setenv("DOTNATIVE_DATA_DIRECTORY", files, true);
            if (variable != null && !variable.isEmpty())
                android.system.Os.setenv(variable, name == null || name.isEmpty() ? files : files + "/" + name, true);
        } catch (android.system.ErrnoException error) {
            throw new IllegalStateException("Cannot configure application storage", error);
        }
    }
    // Every system inset that can cover content. Left/right cannot be expressed by the
    // core's (top,bottom,keyboard) ABI, so they are always applied as root padding.
    private static final int SAFE_TYPES = WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout();
    private void publishWindowInsets(WindowInsets insets) {
        if (!started || insets == null) return;
        android.graphics.Insets bars = insets.getInsets(SAFE_TYPES);
        int ime = insets.getInsets(WindowInsets.Type.ime()).bottom;
        if (edgeToEdge) check(windowInsets(bars.top / density, bars.bottom / density, ime / density));
        else check(windowInsets(0, 0, Math.max(0, ime - bars.bottom) / density));
    }
    @Override public void onCreate(Bundle state) {
        // Apps may launch with a splash theme and declare their runtime theme as NormalTheme.
        int normalTheme = getResources().getIdentifier("NormalTheme", "style", getPackageName());
        if (normalTheme != 0) setTheme(normalTheme);
        super.onCreate(state);
        android.os.Bundle configuration = runnerConfiguration();
        edgeToEdge = configuration.getBoolean("com.dotnative.edgeToEdge", false);
        configureEnvironment(configuration);
        density=getResources().getDisplayMetrics().density;
        headerHeight=resolveHeaderHeight();
        measureText=new TextView(this); measureButton=new Button(this);
        measureText.setLayoutParams(new ViewGroup.LayoutParams(-2,-2));
        measureButton.setLayoutParams(new ViewGroup.LayoutParams(-2,-2));
        mount=new NodeView(this,0,1);
        mount.setBackgroundColor(0xffffffff);
        safeArea=new FrameLayout(this);
        safeArea.addView(mount,new FrameLayout.LayoutParams(-1,-1));
        safeArea.setOnApplyWindowInsetsListener((v,insets)->{
            publishWindowInsets(insets);
            android.graphics.Insets bars=insets.getInsets(SAFE_TYPES);
            if(edgeToEdge)v.setPadding(bars.left,0,bars.right,0);
            else v.setPadding(bars.left,bars.top,bars.right,bars.bottom);
            return new WindowInsets.Builder(insets).setInsets(SAFE_TYPES, android.graphics.Insets.NONE).build();
        });
        safeArea.setWindowInsetsAnimationCallback(new WindowInsetsAnimation.Callback(WindowInsetsAnimation.Callback.DISPATCH_MODE_CONTINUE_ON_SUBTREE) {
            @Override public WindowInsets onProgress(WindowInsets insets, java.util.List<WindowInsetsAnimation> runningAnimations) {
                publishWindowInsets(insets);
                return insets;
            }
        });
        getWindow().setDecorFitsSystemWindows(false);
        // The launch theme turns this flag off; without it the system paints opaque black bars
        // instead of letting the app surface show through the transparent ones.
        getWindow().addFlags(android.view.WindowManager.LayoutParams.FLAG_DRAWS_SYSTEM_BAR_BACKGROUNDS);
        getWindow().setStatusBarColor(android.graphics.Color.TRANSPARENT);
        getWindow().setNavigationBarColor(android.graphics.Color.TRANSPARENT);
        getWindow().setNavigationBarContrastEnforced(false);
        getWindow().setStatusBarContrastEnforced(false);
        setContentView(safeArea);
        boolean systemDark = (getResources().getConfiguration().uiMode & android.content.res.Configuration.UI_MODE_NIGHT_MASK) == android.content.res.Configuration.UI_MODE_NIGHT_YES;
        chrome(systemDark ? 0xff121212 : 0xffffffff);
        mount.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob)->{
            if(r-l<=0 || b-t<=0)return;
            if(!started){startWhenReady();}
            else check(resize((r-l)/density,(b-t)/density));
        });
    }
    // Android 15+ paints transparent system bars over the app surface. Updating
    // only statusBarColor cannot theme that surface; the inset owner must match.
    public void chrome(int background) {
        if (chromeApplied && chromeBackground == background) return;
        chromeBackground = background;
        chromeApplied = true;
        safeArea.setBackgroundColor(background);
        mount.setBackgroundColor(background);
        getWindow().setBackgroundDrawable(new android.graphics.drawable.ColorDrawable(background));
        double luminance = 0.2126 * linearChannel((background >> 16) & 255)
            + 0.7152 * linearChannel((background >> 8) & 255)
            + 0.0722 * linearChannel(background & 255);
        // Choose icon contrast from the painted surface, not the OS preference:
        // explicit app themes may differ from the phone's current appearance.
        int mask = WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS
            | WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS;
        WindowInsetsController bars = getWindow().getInsetsController();
        if (bars != null) bars.setSystemBarsAppearance(luminance > 0.179 ? mask : 0, mask);
    }

    private static double linearChannel(int value) {
        double srgb = value / 255.0;
        return srgb <= 0.04045 ? srgb / 12.92 : Math.pow((srgb + 0.055) / 1.055, 2.4);
    }

    private int previousMotion=-1,previousContrast=-1;private float previousFontScale=-1;
    private void syncAccessibility(){
        int motion=android.provider.Settings.Global.getFloat(getContentResolver(),android.provider.Settings.Global.ANIMATOR_DURATION_SCALE,1)==0?1:0;
        float scale=Math.max(.5f,Math.min(5f,getResources().getConfiguration().fontScale));
        int contrast=android.os.Build.VERSION.SDK_INT>=34 && getSystemService(android.app.UiModeManager.class).getContrast()>=.5f?1:0;
        if(motion!=previousMotion || scale!=previousFontScale || contrast!=previousContrast){check(accessibility(motion,scale,contrast));previousMotion=motion;previousFontScale=scale;previousContrast=contrast;}
    }
    private void syncSystemTheme() {
        int mode = getResources().getConfiguration().uiMode & android.content.res.Configuration.UI_MODE_NIGHT_MASK;
        check(systemTheme(mode == android.content.res.Configuration.UI_MODE_NIGHT_YES ? 2 : 1));
    }
    private String previousLocale;
    // Formatting locale first, then the user's preferred languages (BCP-47).
    private void syncLocale() {
        android.content.res.Configuration configuration = getResources().getConfiguration();
        android.os.LocaleList locales = configuration.getLocales();
        StringBuilder tags = new StringBuilder(java.util.Locale.getDefault(java.util.Locale.Category.FORMAT).toLanguageTag());
        for (int i = 0; i < locales.size(); i++) tags.append('\n').append(locales.get(i).toLanguageTag());
        int direction = configuration.getLayoutDirection() == View.LAYOUT_DIRECTION_RTL ? 2 : 1;
        String report = direction + tags.toString();
        if (report.equals(previousLocale)) return;
        previousLocale = report;
        check(locale(tags.toString(), direction));
    }
    @Override public void onConfigurationChanged(android.content.res.Configuration configuration) {
        super.onConfigurationChanged(configuration); headerHeight=resolveHeaderHeight(); syncSystemTheme(); syncLocale();
    }
    @Override public void onStart(){super.onStart();visible=true;if(started)check(activity(1));}
    @Override public void onResume(){super.onResume();resumed=true;if(started)check(activity(0));Choreographer.getInstance().postFrameCallback(this);}
    @Override public void onPause(){if(backNavigation!=null && backNavigation.predictiveFrom!=null){finishPredictive(backNavigation,false);if(backNavigation.navigationAnimation!=null)backNavigation.navigationAnimation.end();}if(started)check(activity(1));resumed=false;Choreographer.getInstance().removeFrameCallback(this);super.onPause();}
    private void memoryPressure(int signal) {
        if (!started) return;
        decodedImages.evictAll();
        check(activity(signal));
    }
    @Override public void onLowMemory() {
        super.onLowMemory();
        memoryPressure(5);
    }
    @Override public void onTrimMemory(int level) {
        super.onTrimMemory(level);
        // UI_HIDDEN (20) describes visibility only. Preserve legacy running levels.
        if (level >= 80 || level == 15) memoryPressure(5);
        else if (level >= 40 || (level >= 5 && level < 15)) memoryPressure(4);
    }
    @Override public void onStop(){visible=false;if(started)check(activity(2));super.onStop();}
    @Override public void doFrame(long time){if(started){syncAccessibility();check(tick());}if(resumed)Choreographer.getInstance().postFrameCallback(this);}
    private void startWhenReady() {
        if(destroyed || started || mount.getWidth()<=0 || mount.getHeight()<=0)return;
        if(runtimeStopping){mainHandler.postDelayed(this::startWhenReady,10);return;}
        syncSystemTheme();syncAccessibility();syncLocale();
        int status=start(this,mount.getWidth()/density,mount.getHeight()/density);
        // Replacement Activities may be laid out before their predecessor is
        // destroyed. Wait for its session instead of treating overlap as fatal.
        if(status==1){mainHandler.postDelayed(this::startWhenReady,10);return;}
        check(status);started=true;publishActivation(getIntent());publishWindowInsets(getWindow().getDecorView().getRootWindowInsets());check(activity(resumed?0:visible?1:2));
    }
    // Called by the native start() after the runtime is bound and before the app is constructed, so plugin
    // channels are registered when the app's first (startup) plugin calls run.
    public void registerPlugins() {
        pluginHook("com.dotnative.plugins.GeneratedPlugins", "register", new Class<?>[]{Activity.class}, this);
    }
    private static void pollStop() {
        int status=stop();
        if(status==1){mainHandler.postDelayed(NativeHost::pollStop,10);return;}
        runtimeStopping=false;check(status);
    }
    @Override public void onDestroy(){
        destroyed=true;
        decodedImages.evictAll();
        updateBack(0, false);
        for(int i=0;i<dialogs.size();i++){DialogState state=dialogs.valueAt(i);state.done=true;state.dialog.dismiss();}
        dialogs.clear();
        if(started){started=false;runtimeStopping=true;pollStop();}
        pluginHook("com.dotnative.plugins.NativeChannels", "detach", new Class<?>[]{});
        super.onDestroy();
    }

// Optional generated plugin registry; no dependency on any individual plugin.
private static void pluginHook(String type, String method, Class<?>[] arguments, Object... values) {
    try { Class.forName(type).getMethod(method, arguments).invoke(null, values); }
    catch (ClassNotFoundException absent) { /* App has no channel plugins. */ }
    catch (ReflectiveOperationException error) { throw new IllegalStateException("Cannot initialize plugin runtime", error); }
}
@Override public void onRequestPermissionsResult(int request, String[] permissions, int[] grants) {
    super.onRequestPermissionsResult(request, permissions, grants);
    pluginHook("com.dotnative.plugins.NativeChannels", "permissionResult", new Class<?>[]{int.class, String[].class, int[].class}, request, permissions, grants);
}
private void publishActivation(android.content.Intent intent) {
    if (intent == null) return;
    if (android.content.Intent.ACTION_VIEW.equals(intent.getAction()) && intent.getDataString() != null && intent.getDataString().length() <= 16384)
        emit(0, 20, 0, intent.getDataString());
    android.os.Bundle extras = intent.getExtras();
    if (extras != null && (extras.containsKey("google.message_id") || extras.containsKey("gcm.message_id"))) {
        org.json.JSONObject data = new org.json.JSONObject();
        for (String key : extras.keySet()) {
            Object value = extras.get(key);
            if (value instanceof String) try { data.put(key, value); } catch (org.json.JSONException ignored) { }
        }
        if (data.toString().length() <= 16384) emit(0, 21, 0, data.toString());
    }
}
@Override protected void onNewIntent(android.content.Intent intent) {
    super.onNewIntent(intent);
    setIntent(intent);
    if (started) publishActivation(intent);
    pluginHook("com.dotnative.plugins.NativeChannels", "newIntent", new Class<?>[]{android.content.Intent.class}, intent);
}
@Override protected void onActivityResult(int request, int result, android.content.Intent data) {
    super.onActivityResult(request, result, data);
    pluginHook("com.dotnative.plugins.NativeChannels", "activityResult", new Class<?>[]{int.class, int.class, android.content.Intent.class}, request, result, data);
}

    // Called synchronously by Rust JNI on this Activity's main thread. The Rust
    // registry holds GlobalRefs; Java's ViewGroup owns attached children as usual.
    // final: the Rust bridge caches jmethodIDs against NodeView and verifies the result type; an override could not be trusted.
    public final View create(int id,int kind){return create(id,kind,false);}
    public final View create(int id,int kind,boolean virtualized){return new NodeView(this,id,kind,virtualized);}
    public void virtualList(View view,View[] rows,float[] offsets){((NativeCollection)((NodeView)view).content).update(rows,offsets);}
    public void remove(View view){ModalSheet sheet=modalFor(view);if(sheet!=null){dropModal(sheet);return;}if(view.getParent()!=null)((ViewGroup)view.getParent()).removeView(view);}
    public void children(View view,View[] children){
        ViewGroup parent=((NodeView)view).childrenHost();
        java.util.Set<View> retained=new java.util.HashSet<>(java.util.Arrays.asList(children));
        // Keep retained editors attached: removing their ancestor transfers Android focus.
        for(int i=parent.getChildCount()-1;i>=0;i--)if(!retained.contains(parent.getChildAt(i))&&!DECOR.equals(parent.getChildAt(i).getTag()))parent.removeViewAt(i);
        // Modal hosts (kind 17) are presented in their own overlay, not in the page.
        for(View child:children)if(child.getParent()!=parent && !(child instanceof NodeView && ((NodeView)child).kind==17)){remove(child);parent.addView(child);}
    }
    public void clear(View view){((NodeView)view).childrenHost().removeAllViews();}
    public void attach(View parent,View child){remove(child);((NodeView)parent).childrenHost().addView(child);}
    public void root(View view){mount.removeAllViews();if(view!=null){remove(view);mount.addView(view);}}
    // Controlled fields echo each edit back through managed state. When typing outpaces
    // that round-trip an older echo arrives after newer text; writing it back would drop
    // keystrokes. Mirrors native/core/src/platform/text_echo.rs.
    private static final java.util.WeakHashMap<EditText,java.util.ArrayDeque<String>> textEchoes=new java.util.WeakHashMap<>();
    private static void echoed(EditText field,String text){
        java.util.ArrayDeque<String> pending=textEchoes.computeIfAbsent(field,k->new java.util.ArrayDeque<>());
        if(text.equals(pending.peekLast()))return;
        if(pending.size()==32)pending.pollFirst();
        pending.addLast(text);
    }
    private static boolean staleEcho(EditText field,String incoming){
        java.util.ArrayDeque<String> pending=textEchoes.get(field);
        if(pending==null)return false;
        int index=0,found=-1;
        for(String text:pending){if(text.equals(incoming)){found=index;break;}index++;}
        if(found>=0 && found+1<pending.size()){for(int i=0;i<=found;i++)pending.pollFirst();return true;}
        pending.clear();
        return false;
    }
    private void textStyle(TextView text,String value,float font,int fg){
        if(text.getText().toString().equals(value)){
            if(text instanceof EditText field){java.util.ArrayDeque<String> pending=textEchoes.get(field);if(pending!=null)pending.clear();}
        }else{
            boolean composing=text instanceof EditText && android.view.inputmethod.BaseInputConnection.getComposingSpanStart(((EditText)text).getText())>=0;
            if(!composing && !(text instanceof EditText field && staleEcho(field,value))){
                if(text instanceof EditText field){
                    int start=field.getSelectionStart(),end=field.getSelectionEnd();
                    boolean atEnd=start==end && end==field.length();
                    field.setText(value);
                    if(start>=0 && end>=0)field.setSelection(atEnd?field.length():Math.min(start,field.length()),atEnd?field.length():Math.min(end,field.length()));
                }else text.setText(value);
            }
        }
        text.setTextSize(TypedValue.COMPLEX_UNIT_SP,font);text.setTextColor(fg);
        if(text instanceof android.widget.RadioButton){text.setSingleLine(true);return;}
        text.setIncludeFontPadding(false);text.setPadding(0,0,0,0);
        text.setMinimumWidth(0);text.setMinimumHeight(0);text.setMinWidth(0);text.setMinHeight(0);
        if(text instanceof EditText){
            // The outer node owns background, radius and padding. Keep the real
            // editor/cursor/selection, but do not draw a second native underline.
            text.setBackground(null);
            text.setGravity((text.getInputType()&android.text.InputType.TYPE_TEXT_FLAG_MULTI_LINE)!=0?android.view.Gravity.TOP:android.view.Gravity.CENTER_VERTICAL);
            text.setHintTextColor((fg & 0x00ffffff) | 0x99000000);
            text.setHighlightColor((fg & 0x00ffffff) | 0x33000000);
            android.graphics.drawable.Drawable cursor = ((EditText)text).getTextCursorDrawable();
            if(cursor != null){cursor = cursor.mutate();cursor.setTint(fg);((EditText)text).setTextCursorDrawable(cursor);}
        }
        if(text instanceof Button){((Button)text).setAllCaps(false);text.setSingleLine(true);text.setBackground(null);}
    }
    // Header height follows the theme's action bar size (56dp portrait, 48dp on
    // landscape phones, 64dp on tablets) instead of a hard-coded value.
    private float headerHeight=56;
    private float resolveHeaderHeight(){
        TypedValue value=new TypedValue();
        if(getTheme().resolveAttribute(android.R.attr.actionBarSize,value,true)){
            int pixels=TypedValue.complexToDimensionPixelSize(value.data,getResources().getDisplayMetrics());
            if(pixels>0)return pixels/density;
        }
        return 56;
    }
    // Material icon names. Apps may ship their own drawable named ic_<name> (for example
    // Material Symbols vectors) which takes precedence; unknown names fall back to a
    // placeholder with a one-time warning instead of failing the whole commit.
    private static final java.util.Map<String,Integer> ICONS=new java.util.HashMap<>();
    static{
        Object[][] table={
            {"star",android.R.drawable.btn_star_big_on},{"star_border",android.R.drawable.btn_star_big_off},{"favorite",android.R.drawable.btn_star_big_on},
            {"check",android.R.drawable.checkbox_on_background},{"check_circle",android.R.drawable.checkbox_on_background},{"done",android.R.drawable.checkbox_on_background},
            {"info",android.R.drawable.ic_dialog_info},{"help",android.R.drawable.ic_menu_help},{"warning",android.R.drawable.ic_dialog_alert},{"error",android.R.drawable.ic_dialog_alert},
            {"search",android.R.drawable.ic_menu_search},{"add",android.R.drawable.ic_input_add},{"add_circle",android.R.drawable.ic_menu_add},
            {"close",android.R.drawable.ic_menu_close_clear_cancel},{"clear",android.R.drawable.ic_menu_close_clear_cancel},{"cancel",android.R.drawable.ic_menu_close_clear_cancel},
            {"delete",android.R.drawable.ic_menu_delete},{"edit",android.R.drawable.ic_menu_edit},{"share",android.R.drawable.ic_menu_share},
            {"settings",android.R.drawable.ic_menu_preferences},{"tune",android.R.drawable.ic_menu_manage},{"camera",android.R.drawable.ic_menu_camera},
            {"photo",android.R.drawable.ic_menu_gallery},{"image",android.R.drawable.ic_menu_gallery},{"call",android.R.drawable.ic_menu_call},{"phone",android.R.drawable.ic_menu_call},
            {"email",android.R.drawable.ic_dialog_email},{"mail",android.R.drawable.ic_dialog_email},{"send",android.R.drawable.ic_menu_send},{"save",android.R.drawable.ic_menu_save},
            {"undo",android.R.drawable.ic_menu_revert},{"refresh",android.R.drawable.ic_menu_rotate},{"sync",android.R.drawable.ic_popup_sync},
            {"person",android.R.drawable.ic_menu_myplaces},{"account_circle",android.R.drawable.ic_menu_myplaces},{"place",android.R.drawable.ic_menu_mylocation},
            {"location_on",android.R.drawable.ic_menu_mylocation},{"map",android.R.drawable.ic_menu_mapmode},{"directions",android.R.drawable.ic_menu_directions},
            {"explore",android.R.drawable.ic_menu_compass},{"calendar_today",android.R.drawable.ic_menu_my_calendar},{"event",android.R.drawable.ic_menu_agenda},
            {"today",android.R.drawable.ic_menu_today},{"history",android.R.drawable.ic_menu_recent_history},{"schedule",android.R.drawable.ic_menu_recent_history},
            {"visibility",android.R.drawable.ic_menu_view},{"home",android.R.drawable.ic_menu_view},{"upload",android.R.drawable.ic_menu_upload},
            {"zoom_in",android.R.drawable.ic_menu_zoom},{"sort",android.R.drawable.ic_menu_sort_by_size},{"lock",android.R.drawable.ic_lock_lock},
            {"power",android.R.drawable.ic_lock_power_off},{"notifications",android.R.drawable.ic_popup_reminder},{"mic",android.R.drawable.ic_btn_speak_now},
            {"play_arrow",android.R.drawable.ic_media_play},{"pause",android.R.drawable.ic_media_pause},{"skip_next",android.R.drawable.ic_media_next},
            {"skip_previous",android.R.drawable.ic_media_previous},{"fast_forward",android.R.drawable.ic_media_ff},{"fast_rewind",android.R.drawable.ic_media_rew},
            {"arrow_drop_down",android.R.drawable.arrow_down_float},{"arrow_drop_up",android.R.drawable.arrow_up_float},{"expand_more",android.R.drawable.arrow_down_float},
            {"expand_less",android.R.drawable.arrow_up_float},{"chat",android.R.drawable.sym_action_chat},{"attach_file",android.R.drawable.ic_menu_upload},
        };
        for(Object[] entry:table)ICONS.put((String)entry[0],(Integer)entry[1]);
    }
    private static final int PLACEHOLDER_ICON=android.R.drawable.ic_menu_report_image;
    private final java.util.Set<String> warnedIcons=new java.util.HashSet<>();
    private int icon(String name){
        int custom=name.isEmpty()?0:getResources().getIdentifier("ic_"+name,"drawable",getPackageName());
        if(custom!=0)return custom;
        Integer known=ICONS.get(name);
        if(known!=null)return known;
        if(warnedIcons.add(name))android.util.Log.w(TAG,"Unknown icon '"+name+"'; showing a placeholder. Add a drawable named ic_"+name+" to provide it.");
        return PLACEHOLDER_ICON;
    }
    public void configure(View view,String text,float left,float top,float right,float bottom,int bg,float radius,int fg,float font){
        NodeView n=(NodeView)view;n.updating=true;
        try{
            n.paddingLeft=left*density;n.paddingTop=top*density;n.paddingRight=right*density;n.paddingBottom=bottom*density;
            n.boxColor=bg;n.boxRadius=radius*density;applyBox(n);
            if(n.content instanceof TextView)textStyle((TextView)n.content,n.kind==19?n.dateLabel:text,font,fg);
            if(n.kind==9){ImageView image=(ImageView)n.content;image.setImageResource(icon(text));image.setColorFilter(fg);}
        }finally{n.updating=false;}
        n.requestLayout();
    }
    public void typography(View view,String family,int weight,boolean italic,int alignment,int maxLines,int overflow,float letterSpacing,float lineHeight,int decoration){
        NodeView n=(NodeView)view;
        if(n.content instanceof TextView)applyTypography((TextView)n.content,n.kind,family,weight,italic,alignment,maxLines,overflow,letterSpacing,lineHeight,decoration);
    }
    private void applyTypography(TextView text,int kind,String family,int weight,boolean italic,int alignment,int maxLines,int overflow,float letterSpacing,float lineHeight,int decoration){
        android.graphics.Typeface base=baseFont(family);
        text.setTypeface(android.graphics.Typeface.create(base,weight,italic));
        text.setLetterSpacing(letterSpacing*density/text.getTextSize());
        text.setLineSpacing(lineHeight==0?0:lineHeight*density-text.getPaint().getFontSpacing(),1);
        int flags=text.getPaintFlags() & ~(android.graphics.Paint.UNDERLINE_TEXT_FLAG|android.graphics.Paint.STRIKE_THRU_TEXT_FLAG);
        if((decoration&1)!=0)flags|=android.graphics.Paint.UNDERLINE_TEXT_FLAG;
        if((decoration&2)!=0)flags|=android.graphics.Paint.STRIKE_THRU_TEXT_FLAG;
        text.setPaintFlags(flags);
        if(kind==5){
            boolean multiline=(text.getInputType()&android.text.InputType.TYPE_TEXT_FLAG_MULTI_LINE)!=0;
            text.setGravity((multiline?android.view.Gravity.TOP:android.view.Gravity.CENTER_VERTICAL)|(alignment==1?android.view.Gravity.CENTER_HORIZONTAL:alignment==2?android.view.Gravity.RIGHT:android.view.Gravity.LEFT));
            return; // TextInputOptions owns wrapping and password transformation.
        }
        int lines=maxLines<0?(kind==2?0:1):maxLines;
        text.setSingleLine(lines==1);text.setMaxLines(lines==0?Integer.MAX_VALUE:lines);
        text.setGravity(android.view.Gravity.CENTER_VERTICAL|(kind==3&&alignment!=2?android.view.Gravity.CENTER_HORIZONTAL:alignment==1?android.view.Gravity.CENTER_HORIZONTAL:alignment==2?android.view.Gravity.RIGHT:android.view.Gravity.LEFT));
        text.setJustificationMode(alignment==3?android.text.Layout.JUSTIFICATION_MODE_INTER_WORD:android.text.Layout.JUSTIFICATION_MODE_NONE);
        int mode=overflow==0?(kind==2?1:5):overflow;
        text.setEllipsize(mode==3?android.text.TextUtils.TruncateAt.START:mode==4?android.text.TextUtils.TruncateAt.MIDDLE:mode==5?android.text.TextUtils.TruncateAt.END:null);
        text.setHorizontallyScrolling(mode==2 || lines==1);
    }

    public void gradient(View view,float[] offsets,int[] colors,int kind,float sx,float sy,float ex,float ey){
        NodeView n=(NodeView)view;n.gradientOffsets=offsets;n.gradientColors=colors;n.gradientKind=kind;
        n.gradientSx=sx;n.gradientSy=sy;n.gradientEx=ex;n.gradientEy=ey;applyBox(n);
    }
    public void projection(View view,float[] values) {
        NodeView node=(NodeView)view;
        // Almost every node is unprojected: no matrix, and no canvas operations in draw.
        boolean identity=true;
        for(int i=0;i<16;i++)identity&=values[i]==(i%5==0?1f:0f);
        if(identity){if(node.projection!=null){node.projection=null;node.invalidate();}return;}
        node.projection=new android.graphics.Matrix();
        node.projection.setValues(new float[]{values[0],values[4],values[12]*density,
            values[1],values[5],values[13]*density,values[3]/density,values[7]/density,values[15]});
        node.invalidate();
    }
    public void visual(View view,float[] values,int borderColor,int shadowColor,boolean clip){
        NodeView n=(NodeView)view;
        // Transform-only animation keeps its drawable and cached shadow bitmap.
        boolean boxChanged=n.borderWidth!=values[1]*density || n.shadowBlur!=values[2]*density
            || n.shadowX!=values[3]*density || n.shadowY!=values[4]*density
            || n.borderColor!=borderColor || n.shadowColor!=shadowColor || n.clip!=clip;
        n.setAlpha(values[0]);n.borderWidth=values[1]*density;
        n.shadowBlur=values[2]*density;n.shadowX=values[3]*density;n.shadowY=values[4]*density;
        n.setTranslationX(values[5]*density);n.setTranslationY(values[6]*density);
        n.setScaleX(values[7]);n.setScaleY(values[8]);n.setRotation(values[9]);
        n.borderColor=borderColor;n.shadowColor=shadowColor;n.clip=clip;
        n.setClipChildren(clip);n.setClipToPadding(clip);if(boxChanged)applyBox(n);
    }
    // Per-node resolved direction. Text uses first-strong with the node direction
    // as fallback, so neutral and mixed paragraphs follow the layout direction.
    public void direction(View view,boolean rtl){
        NodeView n=(NodeView)view;int direction=rtl?View.LAYOUT_DIRECTION_RTL:View.LAYOUT_DIRECTION_LTR;
        n.setLayoutDirection(direction);n.setTextDirection(rtl?View.TEXT_DIRECTION_FIRST_STRONG_RTL:View.TEXT_DIRECTION_FIRST_STRONG_LTR);
        if(n.content!=null){n.content.setLayoutDirection(direction);n.content.setTextDirection(rtl?View.TEXT_DIRECTION_FIRST_STRONG_RTL:View.TEXT_DIRECTION_FIRST_STRONG_LTR);}
    }
    private static final java.util.Map<String,android.graphics.Typeface> customFonts=new java.util.HashMap<>();
    private static final java.util.Map<String,java.util.List<android.graphics.fonts.Font>> customFontFaces=new java.util.HashMap<>();
    // `bytes` is a direct buffer over memory the native core keeps for the process lifetime.
    public void registerFont(String family,java.nio.ByteBuffer bytes){
        try{
            android.graphics.fonts.Font font=new android.graphics.fonts.Font.Builder(bytes).build();
            String key=family.toLowerCase(java.util.Locale.ROOT);
            java.util.List<android.graphics.fonts.Font> faces=new java.util.ArrayList<>(customFontFaces.getOrDefault(key,java.util.Collections.emptyList()));
            faces.add(font);
            android.graphics.fonts.FontFamily.Builder builder=new android.graphics.fonts.FontFamily.Builder(faces.get(0));
            for(int i=1;i<faces.size();i++)builder.addFont(faces.get(i));
            android.graphics.Typeface typeface=new android.graphics.Typeface.CustomFallbackBuilder(builder.build()).build();
            customFontFaces.put(key,faces);
            customFonts.put(key,typeface);
        }catch(java.io.IOException error){throw new IllegalArgumentException("Invalid font asset",error);}
    }
    private static android.graphics.Typeface baseFont(String family){android.graphics.Typeface custom=customFonts.get(family.toLowerCase(java.util.Locale.ROOT));return custom!=null?custom:family.isEmpty()?android.graphics.Typeface.DEFAULT:android.graphics.Typeface.create(family,0);}
    public void fontVariations(View view,String axes){NodeView n=(NodeView)view;n.fontAxes=axes;if(n.content instanceof TextView)((TextView)n.content).setFontVariationSettings(axes==null||axes.isEmpty()?null:axes);}
    public void richText(View view,byte[] runs){NodeView n=(NodeView)view;if(n.content instanceof TextView)applyRuns((TextView)n.content,runs,n.fontAxes);}
    private void applyRuns(TextView view,byte[] data,String axes){
        if(axes==null)axes="";
        if(data==null){view.setText(view.getText().toString());return;}
        java.nio.ByteBuffer b=java.nio.ByteBuffer.wrap(data).order(java.nio.ByteOrder.LITTLE_ENDIAN);
        int count=b.getInt();String text=view.getText().toString();
        if(count==0){view.setText(text);return;}
        android.text.SpannableString span=new android.text.SpannableString(text);int offset=0;
        for(int i=0;i<count;i++){
            int length=b.getInt();float size=b.getFloat()*density;int color=b.getInt(),weight=b.getInt();boolean italic=b.get()!=0;int decoration=b.get();byte[] familyBytes=new byte[b.getInt()];b.get(familyBytes);String family=new String(familyBytes,java.nio.charset.StandardCharsets.UTF_8);
            android.graphics.Typeface base=baseFont(family);
            span.setSpan(new RunSpan(size,color,android.graphics.Typeface.create(base,weight,italic),decoration,axes),offset,offset+length,android.text.Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);offset+=length;
        }
        view.setText(span);
    }
    private static final class RunSpan extends android.text.style.MetricAffectingSpan {
        final float size;final int color,decoration;final android.graphics.Typeface face;final String axes;
        RunSpan(float size,int color,android.graphics.Typeface face,int decoration,String axes){this.size=size;this.color=color;this.face=face;this.decoration=decoration;this.axes=axes;}
        private void apply(android.text.TextPaint p){p.setTextSize(size);p.setTypeface(face);if(!axes.isEmpty())p.setFontVariationSettings(axes);p.setColor(color);p.setUnderlineText((decoration&1)!=0);p.setStrikeThruText((decoration&2)!=0);}
        @Override public void updateMeasureState(android.text.TextPaint p){apply(p);}
        @Override public void updateDrawState(android.text.TextPaint p){apply(p);}
    }
    private static com.google.android.material.bottomnavigation.BottomNavigationView newBottomNavigation(android.content.Context context) {
        return new com.google.android.material.bottomnavigation.BottomNavigationView(new android.view.ContextThemeWrapper(context, com.google.android.material.R.style.Theme_MaterialComponents_DayNight_NoActionBar));
    }
    public void bottomNavigation(View view, int selected, String[] labels, int[] icons) {
        NodeView n = (NodeView)view;
        com.google.android.material.bottomnavigation.BottomNavigationView bar = (com.google.android.material.bottomnavigation.BottomNavigationView)n.content;
        n.updating = true;
        try {
            if (!java.util.Arrays.equals(labels, n.tabLabels) || !java.util.Arrays.equals(icons, n.tabIcons)) {
                int[] resources = {android.R.drawable.ic_menu_view, android.R.drawable.ic_menu_search, android.R.drawable.btn_star, android.R.drawable.ic_menu_myplaces, android.R.drawable.ic_menu_preferences};
                bar.getMenu().clear();
                for (int i = 0; i < labels.length; i++) {
                    int resource = icons[i] >= 0 && icons[i] < resources.length ? resources[icons[i]] : PLACEHOLDER_ICON;
                    if (resource == PLACEHOLDER_ICON) android.util.Log.w(TAG, "Unknown bottom navigation icon " + icons[i] + "; showing a placeholder.");
                    bar.getMenu().add(0, i + 1, i, labels[i]).setIcon(resource).setEnabled(n.isEnabled());
                }
                n.tabLabels = labels.clone(); n.tabIcons = icons.clone();
            }
            bar.setSelectedItemId(selected + 1);
        } finally { n.updating = false; }
    }
    public void enabled(View view,boolean enabled){NodeView n=(NodeView)view;n.setEnabled(enabled);if(n.content!=null)n.content.setEnabled(enabled);if(n.kind==14){android.view.Menu menu=((com.google.android.material.bottomnavigation.BottomNavigationView)n.content).getMenu();for(int i=0;i<menu.size();i++)menu.getItem(i).setEnabled(enabled);}}
    // Accessibility semantics (opcodes 50-53). The delegate maps roles, states and
    // actions onto AccessibilityNodeInfo; events 30-34 report screen-reader input.
    private static final int A11Y_CUSTOM_ACTION_BASE=0x7E0A0000;
    private static final class A11y {
        int role,heading,checked,expanded,flags,live,standard;boolean merged;
        String hint="",value="";String[] actions=new String[0];
    }
    private static View a11yTarget(NodeView n){
        switch(n.kind){case 2:case 3:case 5:case 6:case 7:case 8:case 9:case 12:return n.content!=null?n.content:n;default:return n;}
    }
    private static String a11yClass(int role){
        switch(role){
            case 1:case 3:return "android.widget.Button";
            case 4:return "android.widget.ImageView";
            case 5:return "android.widget.TextView";
            case 6:return "android.widget.CheckBox";
            case 7:return "android.widget.Switch";
            case 8:return "android.widget.RadioButton";
            case 9:return "android.widget.SeekBar";
            case 10:return "android.app.ActionBar$Tab";
            case 11:return "android.widget.ListView";
            case 13:return "android.widget.ProgressBar";
            default:return null;
        }
    }
    private static void a11yImportance(NodeView n){
        View target=a11yTarget(n);A11y s=n.a11y;
        int own=s==null?View.IMPORTANT_FOR_ACCESSIBILITY_AUTO:(s.flags&8)!=0?View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS:s.role==15?View.IMPORTANT_FOR_ACCESSIBILITY_NO:View.IMPORTANT_FOR_ACCESSIBILITY_AUTO;
        int wrapper=n.mergedAway?View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS:View.IMPORTANT_FOR_ACCESSIBILITY_AUTO;
        if(target==n)n.setImportantForAccessibility(n.mergedAway?wrapper:own);
        else{n.setImportantForAccessibility(wrapper);target.setImportantForAccessibility(own);}
    }
    private static final class SemanticDelegate extends androidx.core.view.AccessibilityDelegateCompat {
        private final NodeView node;
        SemanticDelegate(NodeView node){this.node=node;}
        @Override public void onInitializeAccessibilityNodeInfo(View host,androidx.core.view.accessibility.AccessibilityNodeInfoCompat info){
            super.onInitializeAccessibilityNodeInfo(host,info);
            A11y s=node.a11y;if(s==null)return;
            String type=a11yClass(s.role);if(type!=null)info.setClassName(type);
            if(s.role==2)info.setHeading(true);
            if(!s.hint.isEmpty())info.setHintText(s.hint);
            if(!s.value.isEmpty())info.setStateDescription(s.value);
            if(s.checked!=0){info.setCheckable(true);info.setChecked(s.checked==2);}
            if((s.flags&1)!=0)info.setSelected(true);
            if((s.flags&2)!=0)info.setEnabled(false);
            if(s.expanded==1)info.addAction(androidx.core.view.accessibility.AccessibilityNodeInfoCompat.ACTION_EXPAND);
            if(s.expanded==2)info.addAction(androidx.core.view.accessibility.AccessibilityNodeInfoCompat.ACTION_COLLAPSE);
            if((s.standard&1)!=0){info.setClickable(true);info.addAction(androidx.core.view.accessibility.AccessibilityNodeInfoCompat.ACTION_CLICK);}
            if((s.standard&2)!=0)info.addAction(androidx.core.view.accessibility.AccessibilityNodeInfoCompat.ACTION_SCROLL_FORWARD);
            if((s.standard&4)!=0)info.addAction(androidx.core.view.accessibility.AccessibilityNodeInfoCompat.ACTION_SCROLL_BACKWARD);
            for(int i=0;i<s.actions.length;i++)info.addAction(new androidx.core.view.accessibility.AccessibilityNodeInfoCompat.AccessibilityActionCompat(A11Y_CUSTOM_ACTION_BASE+i,s.actions[i]));
            if(s.merged)info.setScreenReaderFocusable(true);
        }
        @Override public boolean performAccessibilityAction(View host,int action,Bundle arguments){
            A11y s=node.a11y;int id=node.nodeId;
            if(s!=null){
                if(action==androidx.core.view.accessibility.AccessibilityNodeInfoCompat.ACTION_ACCESSIBILITY_FOCUS)event(id,34,1,"");
                else if(action==androidx.core.view.accessibility.AccessibilityNodeInfoCompat.ACTION_CLEAR_ACCESSIBILITY_FOCUS)event(id,34,0,"");
                else if(action==androidx.core.view.accessibility.AccessibilityNodeInfoCompat.ACTION_CLICK&&(s.standard&1)!=0){event(id,30,0,"");return true;}
                else if((action==androidx.core.view.accessibility.AccessibilityNodeInfoCompat.ACTION_EXPAND||action==androidx.core.view.accessibility.AccessibilityNodeInfoCompat.ACTION_COLLAPSE)&&s.expanded!=0){event(id,30,0,"");return true;}
                else if(action==androidx.core.view.accessibility.AccessibilityNodeInfoCompat.ACTION_SCROLL_FORWARD&&(s.standard&2)!=0){event(id,31,0,"");return true;}
                else if(action==androidx.core.view.accessibility.AccessibilityNodeInfoCompat.ACTION_SCROLL_BACKWARD&&(s.standard&4)!=0){event(id,32,0,"");return true;}
                else{int index=action-A11Y_CUSTOM_ACTION_BASE;if(index>=0&&index<s.actions.length){event(id,33,index,s.actions[index]);return true;}}
            }
            return super.performAccessibilityAction(host,action,arguments);
        }
    }
    public void semantics(View view,int role,int heading,int checked,int expanded,int flags,int live,String label,String hint,String value,int standard,String[] actions,View[] children,boolean merged){
        NodeView n=(NodeView)view;View target=a11yTarget(n);
        A11y s=new A11y();s.role=role;s.heading=heading;s.checked=checked;s.expanded=expanded;s.flags=flags;s.live=live;
        s.hint=hint;s.value=value;s.standard=standard;s.actions=actions;s.merged=merged;n.a11y=s;
        androidx.core.view.ViewCompat.setAccessibilityDelegate(target,new SemanticDelegate(n));
        androidx.core.view.ViewCompat.setAccessibilityLiveRegion(target,live==2?View.ACCESSIBILITY_LIVE_REGION_ASSERTIVE:live==1?View.ACCESSIBILITY_LIVE_REGION_POLITE:View.ACCESSIBILITY_LIVE_REGION_NONE);
        androidx.core.view.ViewCompat.setScreenReaderFocusable(target,merged);
        target.setContentDescription(label.isEmpty()?null:label);
        a11yImportance(n);
        if(children!=null)for(View child:children){NodeView c=(NodeView)child;c.mergedAway=merged;a11yImportance(c);}
    }
    public void accessibilityOrder(View[] children,boolean ordered){
        View previous=null;
        for(View child:children){
            View target=a11yTarget((NodeView)child);
            if(ordered && previous!=null){if(previous.getId()==View.NO_ID)previous.setId(View.generateViewId());target.setAccessibilityTraversalAfter(previous.getId());}
            else target.setAccessibilityTraversalAfter(View.NO_ID);
            previous=target;
        }
    }
    public void announce(View view,String text,boolean assertive){
        android.view.accessibility.AccessibilityManager manager=(android.view.accessibility.AccessibilityManager)getSystemService(ACCESSIBILITY_SERVICE);
        if(manager==null||!manager.isEnabled())return;
        if(assertive)manager.interrupt();
        (view!=null?a11yTarget((NodeView)view):mount).announceForAccessibility(text);
    }
    public void accessibilityFocus(View view){a11yTarget((NodeView)view).performAccessibilityAction(android.view.accessibility.AccessibilityNodeInfo.ACTION_ACCESSIBILITY_FOCUS,null);}
    public void decoration(View view,float[] values,int[] colors,int[] styles){
        NodeView n=(NodeView)view;for(int i=0;i<4;i++){n.cornerRadii[i]=(float)Math.min(Float.MAX_VALUE,(double)values[i]*density);n.borderWidths[i]=(float)Math.min(Float.MAX_VALUE,(double)values[i+4]*density);}
        n.borderColors=colors;n.borderStyles=styles;
        n.boxShape=null;
        n.hasBorder=false;
        for(int i=0;i<4;i++){
            if(n.borderWidths[i]>0 && (colors[i]>>>24)!=0)n.hasBorder=true;
        }
        applyBox(n);
    }
    private static final class BoxShape {
        final android.graphics.RectF bounds;
        final float[] widths;final android.graphics.Path outer,ring,center;final android.graphics.Path[] wedges;
        BoxShape(NodeView n,android.graphics.RectF box){
            bounds=box;
            float w=box.width(),h=box.height();
            float[] radii=n.cornerRadii.clone();
            double factor=1;int[][] edges={{0,1},{3,2},{0,3},{1,2}};
            for(int i=0;i<4;i++){double sum=(double)radii[edges[i][0]]+radii[edges[i][1]];if(sum>0)factor=Math.min(factor,(i<2?w:h)/sum);}
            for(int i=0;i<4;i++)radii[i]*=Math.max(0,factor);
            outer=inset(box,radii,0,0,0,0);
            // Fills and clips never need the four side paths or inner ring.
            if(!n.hasBorder){
                widths=null;ring=null;center=null;wedges=null;
                return;
            }
            widths=n.borderWidths.clone();
            for(int axis=0;axis<2;axis++){double sum=(double)widths[axis]+widths[axis+2];float limit=axis==0?w:h;if(sum>limit&&sum>0){double f=Math.max(0,limit)/sum;widths[axis]*=f;widths[axis+2]*=f;}}
            float l=widths[0],t=widths[1],r=widths[2],b=widths[3],x=box.left,y=box.top;
            ring=new android.graphics.Path(outer);ring.addPath(inset(box,radii,l,t,r,b));ring.setFillType(android.graphics.Path.FillType.EVEN_ODD);
            center=inset(box,radii,l/2,t/2,r/2,b/2);
            // Side ownership must extend through the rounded corners into the interior.
            // Stopping at the inner border rectangle cuts the curved parts out of the ring.
            double reach=Math.min(l+r>0?w/((double)l+r):Double.POSITIVE_INFINITY,t+b>0?h/((double)t+b):Double.POSITIVE_INFINITY);
            if(!Double.isFinite(reach))reach=1;
            float il=x+(float)(l*reach),it=y+(float)(t*reach),ir=x+w-(float)(r*reach),ib=y+h-(float)(b*reach);
            wedges=new android.graphics.Path[]{polygon(x,y,il,it,il,ib,x,y+h),polygon(x,y,x+w,y,ir,it,il,it),polygon(x+w,y,x+w,y+h,ir,ib,ir,it),polygon(x,y+h,il,ib,ir,ib,x+w,y+h)};
        }
        static android.graphics.Path polygon(float... p){android.graphics.Path path=new android.graphics.Path();path.moveTo(p[0],p[1]);for(int i=2;i<p.length;i+=2)path.lineTo(p[i],p[i+1]);path.close();return path;}
        static android.graphics.Path inset(android.graphics.RectF box,float[] r,float l,float t,float right,float b){
            android.graphics.Path path=new android.graphics.Path();float w=box.width()-l-right,h=box.height()-t-b;if(w<=0||h<=0)return path;
            float[] rr={Math.max(0,r[0]-l),Math.max(0,r[0]-t),Math.max(0,r[1]-right),Math.max(0,r[1]-t),Math.max(0,r[2]-right),Math.max(0,r[2]-b),Math.max(0,r[3]-l),Math.max(0,r[3]-b)};
            double factor=1;int[][] sums={{0,2},{6,4},{1,7},{3,5}};
            for(int i=0;i<4;i++){double sum=(double)rr[sums[i][0]]+rr[sums[i][1]];if(sum>0)factor=Math.min(factor,(i<2?w:h)/sum);}
            for(int i=0;i<8;i++)rr[i]*=factor;
            path.addRoundRect(new android.graphics.RectF(box.left+l,box.top+t,box.right-right,box.bottom-b),rr,android.graphics.Path.Direction.CW);return path;
        }
    }
    private static void drawBorders(android.graphics.Canvas canvas,NodeView node,BoxShape shape){
        android.graphics.Paint paint=new android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG);
        boolean uniformSolid=true;
        for(int i=0;i<4;i++)uniformSolid &= node.borderStyles[i]==0 && node.borderColors[i]==node.borderColors[0];
        if(uniformSolid){
            paint.setColor(node.borderColors[0]);canvas.drawPath(shape.ring,paint);return;
        }
        for(int i=0;i<4;i++){float width=shape.widths[i];if(width<=0 || android.graphics.Color.alpha(node.borderColors[i])==0)continue;
            int save=canvas.save();canvas.clipPath(shape.ring);canvas.clipPath(shape.wedges[i]);paint.setColor(node.borderColors[i]);
            if(node.borderStyles[i]==0){paint.setStyle(android.graphics.Paint.Style.FILL);paint.setPathEffect(null);canvas.drawPaint(paint);}
            else {paint.setStyle(android.graphics.Paint.Style.STROKE);paint.setStrokeWidth(width);paint.setStrokeCap(node.borderStyles[i]==2?android.graphics.Paint.Cap.ROUND:android.graphics.Paint.Cap.BUTT);paint.setPathEffect(new android.graphics.DashPathEffect(new float[]{node.borderStyles[i]==1?3*width:0.001f*width,2*width},0));canvas.drawPath(shape.center,paint);}
            canvas.restoreToCount(save);
        }
    }
    // Creating a node reaches this up to four times (configure, gradient, visual,
    // decoration). The drawable reads its NodeView when it draws, so one per view is
    // enough: a change only drops the cached shadow and redraws.
    private void applyBox(NodeView n){
        if(n.box!=null){n.box.changed();n.invalidateOutline();return;}
        n.box=new BoxDrawable(n);
        n.setBackground(n.kind==3?new android.graphics.drawable.RippleDrawable(android.content.res.ColorStateList.valueOf(0x33000000),n.box,null):n.box);
        n.setLayerType(View.LAYER_TYPE_NONE,null);
        n.setClipToOutline(false);n.invalidateOutline();
    }
    private static final class BoxDrawable extends android.graphics.drawable.Drawable {
        final NodeView node;
        final android.graphics.Paint paint=new android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG);
        android.graphics.Bitmap shadow;
        android.graphics.RectF shadowBounds;
        BoxDrawable(NodeView node){this.node=node;}
        void changed(){shadow=null;shadowBounds=null;invalidateSelf();}
        @Override protected void onBoundsChange(android.graphics.Rect bounds){shadow=null;shadowBounds=null;}
        private void drawShadow(android.graphics.Canvas canvas,BoxShape shape){
            android.graphics.RectF r=shape.bounds;
            if(node.clip || (node.shadowColor>>>24)==0 || r.width()<=0 || r.height()<=0)return;
            if(shadow==null){
                // Rasterize only the shadow in a bounded software surface; keep native controls accelerated.
                float pad=node.shadowBlur*3+Math.max(Math.abs(node.shadowX),Math.abs(node.shadowY))+2;
                shadowBounds=new android.graphics.RectF(r.left-pad,r.top-pad,r.right+pad,r.bottom+pad);
                float scale=Math.min(1f,2048f/Math.max(shadowBounds.width(),shadowBounds.height()));
                int w=Math.max(1,Math.round(shadowBounds.width()*scale)),h=Math.max(1,Math.round(shadowBounds.height()*scale));
                shadow=android.graphics.Bitmap.createBitmap(w,h,android.graphics.Bitmap.Config.ARGB_8888);
                android.graphics.Canvas software=new android.graphics.Canvas(shadow);
                software.scale(scale,scale);software.translate(-shadowBounds.left,-shadowBounds.top);
                android.graphics.Paint p=new android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG);
                p.setColor(android.graphics.Color.BLACK);
                p.setShadowLayer(Math.max(0.001f,node.shadowBlur),node.shadowX,node.shadowY,node.shadowColor);
                software.drawPath(shape.outer,p);
                p.clearShadowLayer();p.setXfermode(new android.graphics.PorterDuffXfermode(android.graphics.PorterDuff.Mode.CLEAR));
                software.drawPath(shape.outer,p);
            }
            canvas.drawBitmap(shadow,null,shadowBounds,null);
        }
        @Override public void draw(android.graphics.Canvas canvas){
            boolean fill=(node.boxColor>>>24)!=0 || paint.getColorFilter()!=null;
            boolean castsShadow=!node.clip && (node.shadowColor>>>24)!=0;
            if(!fill && !castsShadow && node.gradientKind==0 && node.backgroundBitmap==null)return;
            BoxShape shape=shape();
            android.graphics.RectF r=shape.bounds;
            if(castsShadow)drawShadow(canvas,shape);
            paint.setStyle(android.graphics.Paint.Style.FILL);
            if(fill){
                paint.setColor(node.boxColor);
                canvas.drawPath(shape.outer,paint);
            }
            if(node.gradientKind!=0 && r.width()>0 && r.height()>0){
                float sx=r.left+node.gradientSx*r.width(),sy=r.top+node.gradientSy*r.height();
                android.graphics.Shader shader;
                if(node.gradientKind==2)shader=new android.graphics.RadialGradient(sx,sy,Math.max(0.001f,node.gradientEx*Math.min(r.width(),r.height())),node.gradientColors,node.gradientOffsets,android.graphics.Shader.TileMode.CLAMP);
                else if(node.gradientKind==3){
                    shader=new android.graphics.SweepGradient(sx,sy,node.gradientColors,node.gradientOffsets);
                    android.graphics.Matrix matrix=new android.graphics.Matrix();matrix.setRotate(-90,sx,sy);shader.setLocalMatrix(matrix);
                }else shader=new android.graphics.LinearGradient(sx,sy,r.left+node.gradientEx*r.width(),r.top+node.gradientEy*r.height(),node.gradientColors,node.gradientOffsets,android.graphics.Shader.TileMode.CLAMP);
                paint.setColor(android.graphics.Color.WHITE);paint.setShader(shader);canvas.drawPath(shape.outer,paint);paint.setShader(null);
            }
            if(node.backgroundBitmap!=null && r.width()>0 && r.height()>0){
                float w=node.backgroundBitmap.getWidth(),h=node.backgroundBitmap.getHeight();
                float contain=Math.min(r.width()/w,r.height()/h),scale=contain;
                if(node.backgroundFit==1)scale=Math.max(r.width()/w,r.height()/h);
                else if(node.backgroundFit==3)scale=1;else if(node.backgroundFit==4)scale=Math.min(1,contain);
                float dw=node.backgroundFit==2?r.width():w*scale,dh=node.backgroundFit==2?r.height():h*scale;
                android.graphics.RectF dst=new android.graphics.RectF(r.centerX()-dw/2,r.centerY()-dh/2,r.centerX()+dw/2,r.centerY()+dh/2);
                android.graphics.Path clip=shape.outer;
                int save=canvas.save();canvas.clipPath(clip);paint.setColor(android.graphics.Color.WHITE);paint.setFilterBitmap(true);
                canvas.drawBitmap(node.backgroundBitmap,null,dst,paint);canvas.restoreToCount(save);
            }

        }
        private BoxShape shape(){
            android.graphics.Rect b=getBounds();
            return node.shape(b.left,b.top,b.right,b.bottom);
        }
        @Override public void getOutline(android.graphics.Outline outline){if(getBounds().width()>0&&getBounds().height()>0)outline.setConvexPath(shape().outer);else outline.setEmpty();}
        @Override public void setAlpha(int alpha){paint.setAlpha(alpha);}
        @Override public void setColorFilter(android.graphics.ColorFilter filter){paint.setColorFilter(filter);}
        @Override public int getOpacity(){return android.graphics.PixelFormat.TRANSLUCENT;}
    }

    private static void configureInput(EditText field,int keyboard,int action,int capitalization,int autofill,int flags){
        int start=field.getSelectionStart(),end=field.getSelectionEnd();
        boolean password=(flags&1)!=0,multiline=(flags&2)!=0,correct=(flags&4)!=0 && !password;
        int type=android.text.InputType.TYPE_CLASS_TEXT;
        if(password)type|=android.text.InputType.TYPE_TEXT_VARIATION_PASSWORD;
        else switch(keyboard){
            case 1:type|=android.text.InputType.TYPE_TEXT_VARIATION_EMAIL_ADDRESS;break;
            case 2:type=android.text.InputType.TYPE_CLASS_NUMBER;break;
            case 3:type=android.text.InputType.TYPE_CLASS_NUMBER|android.text.InputType.TYPE_NUMBER_FLAG_DECIMAL;break;
            case 4:type=android.text.InputType.TYPE_CLASS_PHONE;break;
            case 5:type|=android.text.InputType.TYPE_TEXT_VARIATION_URI;break;
        }
        if((type & android.text.InputType.TYPE_MASK_CLASS)==android.text.InputType.TYPE_CLASS_TEXT){
            if(multiline)type|=android.text.InputType.TYPE_TEXT_FLAG_MULTI_LINE;
            if(correct)type|=android.text.InputType.TYPE_TEXT_FLAG_AUTO_CORRECT;
            else type|=android.text.InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS;
            if(!password)type|=new int[]{0,android.text.InputType.TYPE_TEXT_FLAG_CAP_SENTENCES,android.text.InputType.TYPE_TEXT_FLAG_CAP_WORDS,android.text.InputType.TYPE_TEXT_FLAG_CAP_CHARACTERS}[capitalization];
        }
        if(field.getInputType()!=type){
            android.graphics.Typeface font=field.getTypeface();
            field.setInputType(type);field.setTypeface(font);
        }
        field.setSingleLine(!multiline);
        field.setTransformationMethod(password?android.text.method.PasswordTransformationMethod.getInstance():(multiline?null:android.text.method.SingleLineTransformationMethod.getInstance()));
        field.setGravity(multiline?android.view.Gravity.TOP:android.view.Gravity.CENTER_VERTICAL);
        int ime=new int[]{0,6,5,3,4,2}[action];
        field.setImeOptions(ime|android.view.inputmethod.EditorInfo.IME_FLAG_NO_EXTRACT_UI|(multiline&&action==0?android.view.inputmethod.EditorInfo.IME_FLAG_NO_ENTER_ACTION:0));
        field.setAutofillHints(autofill==0?null:new String[]{new String[]{"","username","password","newPassword","emailAddress","smsOTPCode"}[autofill]});
        if(start>=0 && end>=0)field.setSelection(Math.min(start,field.length()),Math.min(end,field.length()));
    }
    public void textInput(View view,int keyboard,int action,int capitalization,int autofill,int flags){
        NodeView n=(NodeView)view;n.updating=true;
        try{configureInput((EditText)n.content,keyboard,action,capitalization,autofill,flags);}
        finally{n.updating=false;}
    }
    public void hintColor(View view,int color){((EditText)((NodeView)view).content).setHintTextColor(color);}
    public void control(View view,float value,float minimum,float maximum,int revision,boolean focus,String placeholder){
        NodeView n=(NodeView)view;n.updating=true;
        try{
            if(n.content instanceof android.widget.RadioButton)((android.widget.RadioButton)n.content).setChecked(value==1);
            if(n.content instanceof android.widget.Switch)((android.widget.Switch)n.content).setChecked(value!=0);
            if(n.content instanceof SeekBar){n.minimum=minimum;n.maximum=maximum;((SeekBar)n.content).setProgress(Math.round((value-minimum)/(maximum-minimum)*10000));}
            if(n.content instanceof EditText){
                EditText field=(EditText)n.content;field.setHint(placeholder);
                if(revision!=0 && revision!=n.focusRevision){n.focusRevision=revision;field.post(()->{
                    android.view.inputmethod.InputMethodManager keyboard=(android.view.inputmethod.InputMethodManager)getSystemService(INPUT_METHOD_SERVICE);
                    if(focus){field.requestFocus();keyboard.showSoftInput(field,android.view.inputmethod.InputMethodManager.SHOW_IMPLICIT);}
                    else{field.clearFocus();keyboard.hideSoftInputFromWindow(field.getWindowToken(),0);}
                });}
            }
        }finally{n.updating=false;}
    }
    private final android.util.LruCache<Long,android.graphics.Bitmap> decodedImages = new android.util.LruCache<Long,android.graphics.Bitmap>(32*1024*1024){
        @Override protected int sizeOf(Long key,android.graphics.Bitmap bitmap){return bitmap.getAllocationByteCount();}
    };
    private static int imageOrientation(byte[] data){
        try{return new android.media.ExifInterface(new java.io.ByteArrayInputStream(data)).getAttributeInt(android.media.ExifInterface.TAG_ORIENTATION,1);}
        catch(java.io.IOException ignored){return 1;}
    }
    /** The decoded bitmap for the core's interned payload id; with only the id given and no cache entry it returns null so the core resends the bytes. */
    private android.graphics.Bitmap decodeImage(long id,byte[] data){
        android.graphics.Bitmap bitmap=id==0?null:decodedImages.get(id);
        if(bitmap==null && data!=null){
            // Decompression-bomb guard: read the header first and refuse oversized images before any pixel allocation.
            android.graphics.BitmapFactory.Options bounds=new android.graphics.BitmapFactory.Options();bounds.inJustDecodeBounds=true;
            android.graphics.BitmapFactory.decodeByteArray(data,0,data.length,bounds);
            if(bounds.outWidth>16384 || bounds.outHeight>16384 || (long)bounds.outWidth*(long)bounds.outHeight>64_000_000L)throw new IllegalArgumentException("Image dimensions exceed limit");
            bitmap=android.graphics.BitmapFactory.decodeByteArray(data,0,data.length);
            if(bitmap==null)throw new IllegalArgumentException("Invalid encoded image");
            int orientation=imageOrientation(data);
            android.graphics.Matrix transform=new android.graphics.Matrix();
            switch(orientation){
                case 2:transform.setScale(-1,1);break;
                case 3:transform.setRotate(180);break;
                case 4:transform.setScale(1,-1);break;
                case 5:transform.setRotate(90);transform.postScale(-1,1);break;
                case 6:transform.setRotate(90);break;
                case 7:transform.setRotate(-90);transform.postScale(-1,1);break;
                case 8:transform.setRotate(-90);break;
            }
            if(!transform.isIdentity()){
                android.graphics.Bitmap upright=android.graphics.Bitmap.createBitmap(bitmap,0,0,bitmap.getWidth(),bitmap.getHeight(),transform,true);
                if(upright!=bitmap)bitmap.recycle();
                bitmap=upright;
            }
            if(id!=0)decodedImages.put(id,bitmap);
        }
        return bitmap;
    }
    public boolean backgroundImage(View view,long id,byte[] data,int fit){
        NodeView node=(NodeView)view;
        if(id==0 && (data==null || data.length==0))node.backgroundBitmap=null;
        else{
            android.graphics.Bitmap bitmap=decodeImage(id,data);
            if(bitmap==null){
                if(data==null)return false;
                throw new IllegalArgumentException("Invalid background image");
            }
            node.backgroundBitmap=bitmap;
        }
        node.backgroundFit=fit;applyBox(node);
        return true;
    }
    public void imageTint(View view,boolean enabled,int color){
        ImageView image=(ImageView)((NodeView)view).content;
        if(enabled)image.setColorFilter(color,android.graphics.PorterDuff.Mode.SRC_IN);else image.clearColorFilter();
    }
    public void imageFit(View view,int fit){
        ImageView image=(ImageView)((NodeView)view).content;
        image.setScaleType(new ImageView.ScaleType[]{ImageView.ScaleType.FIT_CENTER,ImageView.ScaleType.CENTER_CROP,ImageView.ScaleType.FIT_XY,ImageView.ScaleType.CENTER,ImageView.ScaleType.CENTER_INSIDE}[fit]);
    }
    public boolean image(View view,long id,byte[] data){
        android.graphics.Bitmap image=decodeImage(id,data);
        if(image==null){
            if(data==null)return false;
            throw new IllegalArgumentException("Invalid encoded image");
        }
        ((ImageView)((NodeView)view).content).setImageBitmap(image);
        return true;
    }
    public void frame(View view,float x,float y,float w,float h){
        NodeView n=(NodeView)view;n.x=x*density;n.y=y*density;n.w=w*density;n.h=h*density;
        n.requestLayout();if(n.getParent()!=null)((View)n.getParent()).requestLayout();
    }
    private void navigationBack(NodeView page) {
        for (int i = 0; i < page.getChildCount(); i++) {
            View child = page.getChildAt(i);
            if (child instanceof NodeView) {
                NodeView node = (NodeView)child;
                if (node.kind == 13) { updateBack(node.nodeId, node.canPop); return; }
                navigationBack(node);
            }
        }
    }

    public void navigation(View view, View[] pages, int depth, int kind, float seconds, int easing) {
        NodeView nav = (NodeView)view;
        NodeView to = (NodeView)pages[depth - 1];
        if (nav.navigationBusy) return;
        nav.navigationPages = pages;
        nav.navigationKind = kind; nav.navigationSeconds = seconds; nav.navigationEasing = easing;
        backNavigation = nav;
        for (View page : pages) page.setVisibility(page == nav.navigationPage ? View.VISIBLE : View.INVISIBLE);
        if (nav.navigationPage == to) { navigationBack(to); return; }
        NodeView from = nav.navigationPage;
        boolean forward = depth > nav.navigationDepth;
        nav.navigationPage = to;
        nav.navigationDepth = depth;
        nav.setClipChildren(true);
        nav.setClipToPadding(true);
        to.setVisibility(View.VISIBLE);
        navigationBack(to);
        if (from == null || kind == 3 || !android.animation.ValueAnimator.areAnimatorsEnabled()) {
            if (from != null) from.setVisibility(View.INVISIBLE);
            emit(nav.nodeId, 5, depth, "");
            return;
        }
        nav.navigationBusy = true;
        nav.clearFocus();
        nav.setDescendantFocusability(ViewGroup.FOCUS_BLOCK_DESCENDANTS);
        emit(nav.nodeId, 6, 0, "");
        // A hardware layer caches each retained page while RenderThread animates it.
        // Keep the outgoing page opaque during a fade, so the host cannot flash through.
        if (forward || kind == 2) to.bringToFront(); else from.bringToFront();
        // Pushes enter from the trailing edge, which is the left edge in RTL.
        float width = nav.getLayoutDirection() == View.LAYOUT_DIRECTION_RTL ? -nav.w : nav.w;
        float incomingX = kind == 2 ? 0 : forward ? width : -.25f * width;
        float outgoingX = kind == 2 ? 0 : forward ? -.25f * width : width;
        to.setTranslationX(incomingX);
        to.setAlpha(kind == 2 ? 0 : 1);
        from.setLayerType(View.LAYER_TYPE_HARDWARE, null);
        to.setLayerType(View.LAYER_TYPE_HARDWARE, null);
        android.animation.AnimatorSet animation = new android.animation.AnimatorSet();
        animation.playTogether(
            android.animation.ObjectAnimator.ofFloat(from, View.TRANSLATION_X, 0, outgoingX),
            android.animation.ObjectAnimator.ofFloat(to, View.TRANSLATION_X, incomingX, 0),
            android.animation.ObjectAnimator.ofFloat(to, View.ALPHA, kind == 2 ? 0 : 1, 1));
        animation.setDuration(Math.max(1, Math.round(seconds * 1000)));
        animation.setInterpolator(t -> easing == 0 ? t : easing == 2 ? 1-(1-t)*(1-t)*(1-t) : easing == 3 ? t*t*t : t*t*(3-2*t));
        animation.addListener(new android.animation.AnimatorListenerAdapter() {
            @Override public void onAnimationEnd(android.animation.Animator animator) {
                from.setVisibility(View.INVISIBLE);
                from.setTranslationX(0); from.setAlpha(1);
                to.setTranslationX(0); to.setAlpha(1);
                from.setLayerType(View.LAYER_TYPE_NONE, null);
                to.setLayerType(View.LAYER_TYPE_NONE, null);
                nav.navigationBusy = false;
                nav.setDescendantFocusability(ViewGroup.FOCUS_BEFORE_DESCENDANTS);
                nav.navigationAnimation = null;
                // A reactive reparent can detach/re-attach within one native batch.
                // Finish after that batch; a destroyed session stays detached.
                nav.post(() -> { if (nav.isAttachedToWindow()) emit(nav.nodeId, 5, depth, ""); });
            }
        });
        nav.navigationAnimation = animation;
        animation.start();
    }

    private NodeView backNavigation;
    private int backNodeId;
    private boolean backRegistered;
    private Object backCallback;

    private void updateBack(int id, boolean canPop) {
        backNodeId = canPop ? id : 0;
        if (android.os.Build.VERSION.SDK_INT >= 33) BackApi33.update(this, canPop);
    }

    // Keep API 33 types out of fields and initialization on Android 30–32.
    private static final class BackApi33 {
        static void update(NativeHost host, boolean canPop) {
            if (canPop && !host.backRegistered) {
                android.window.OnBackInvokedCallback callback = android.os.Build.VERSION.SDK_INT >= 34
                    ? BackApi34.create(host) : host::requestBack;
                host.getOnBackInvokedDispatcher().registerOnBackInvokedCallback(android.window.OnBackInvokedDispatcher.PRIORITY_DEFAULT, callback);
                host.backCallback = callback;
                host.backRegistered = true;
            } else if (!canPop && host.backRegistered) {
                host.getOnBackInvokedDispatcher().unregisterOnBackInvokedCallback((android.window.OnBackInvokedCallback)host.backCallback);
                host.backCallback = null;
                host.backRegistered = false;
            }
        }
    }

    // Kept in its own class so Android 30–33 never resolve API 34 BackEvent types.
    private static final class BackApi34 {
        static android.window.OnBackInvokedCallback create(NativeHost host) {
            return new android.window.OnBackAnimationCallback() {
                private NodeView nav;
                @Override public void onBackStarted(android.window.BackEvent event) {
                    nav = host.backNavigation;
                    // Guarded screens (opcode 56) get no predictive pop; invoke asks managed code.
                    if (nav == null || nav.navigationBusy || nav.navigationDepth < 2 || nav.backIntercept) { nav = null; return; }
                    nav.predictiveFrom = nav.navigationPage;
                    nav.predictiveTo = (NodeView)nav.navigationPages[nav.navigationDepth - 2];
                    nav.predictiveDirection = event.getSwipeEdge() == android.window.BackEvent.EDGE_RIGHT ? -1 : 1;
                    nav.predictiveProgress = 0;
                    nav.navigationBusy = true;
                    nav.clearFocus();
                    nav.setDescendantFocusability(ViewGroup.FOCUS_BLOCK_DESCENDANTS);
                    nav.predictiveTo.setVisibility(View.VISIBLE);
                    if (nav.navigationKind == 2) nav.predictiveTo.bringToFront(); else nav.predictiveFrom.bringToFront();
                    nav.predictiveFrom.setLayerType(View.LAYER_TYPE_HARDWARE, null);
                    nav.predictiveTo.setLayerType(View.LAYER_TYPE_HARDWARE, null);
                    host.predictiveProgress(nav, 0);
                    NativeHost.emit(nav.nodeId, 6, 0, "");
                }
                @Override public void onBackProgressed(android.window.BackEvent event) {
                    if (nav != null) host.predictiveProgress(nav, event.getProgress());
                }
                @Override public void onBackCancelled() {
                    if (nav != null) host.finishPredictive(nav, false);
                    nav = null;
                }
                @Override public void onBackInvoked() {
                    if (nav != null) host.finishPredictive(nav, true);
                    else host.requestBack();
                    nav = null;
                }
            };
        }
    }

    private void predictiveProgress(NodeView nav, float value) {
        if (nav.predictiveFrom == null) return;
        float p = Math.max(0, Math.min(1, value));
        nav.predictiveProgress = p;
        // The gesture follows the finger linearly; the configured curve is used
        // only for the settle animation after release/cancel.
        if (nav.navigationKind == 3 || !android.animation.ValueAnimator.areAnimatorsEnabled()) {
            nav.predictiveTo.setAlpha(0);
        } else if (nav.navigationKind == 2) {
            nav.predictiveTo.setAlpha(p);
        } else {
            nav.predictiveFrom.setTranslationX(p * nav.w * nav.predictiveDirection);
            nav.predictiveTo.setTranslationX(-.25f * (1-p) * nav.w * nav.predictiveDirection);
        }
    }

    private void finishPredictive(NodeView nav, boolean commit) {
        if (nav.predictiveFrom == null || nav.navigationAnimation != null) return;
        float start = nav.predictiveProgress;
        android.animation.ValueAnimator animation = android.animation.ValueAnimator.ofFloat(start, commit ? 1 : 0);
        animation.setDuration(nav.navigationKind == 3 || !android.animation.ValueAnimator.areAnimatorsEnabled() ? 0
            : Math.max(1, Math.round(nav.navigationSeconds * 1000 * (commit ? 1-start : start))));
        int easing = nav.navigationEasing;
        animation.setInterpolator(t -> easing == 0 ? t : easing == 2 ? 1-(1-t)*(1-t)*(1-t) : easing == 3 ? t*t*t : t*t*(3-2*t));
        animation.addUpdateListener(value -> predictiveProgress(nav, (float)value.getAnimatedValue()));
        animation.addListener(new android.animation.AnimatorListenerAdapter() {
            @Override public void onAnimationEnd(android.animation.Animator animator) {
                NodeView from = nav.predictiveFrom, to = nav.predictiveTo;
                if (commit) { nav.navigationPage = to; nav.navigationDepth--; }
                from.setVisibility(commit ? View.INVISIBLE : View.VISIBLE);
                to.setVisibility(commit ? View.VISIBLE : View.INVISIBLE);
                from.setTranslationX(0); to.setTranslationX(0); from.setAlpha(1); to.setAlpha(1);
                from.setLayerType(View.LAYER_TYPE_NONE, null); to.setLayerType(View.LAYER_TYPE_NONE, null);
                nav.navigationPage.bringToFront();
                navigationBack(nav.navigationPage);
                nav.navigationBusy = false;
                nav.navigationAnimation = null;
                nav.predictiveFrom = null; nav.predictiveTo = null;
                nav.setDescendantFocusability(ViewGroup.FOCUS_BEFORE_DESCENDANTS);
                int depth = nav.navigationDepth;
                nav.post(() -> { if (nav.isAttachedToWindow()) emit(nav.nodeId, 5, depth, ""); });
            }
        });
        nav.navigationAnimation = animation;
        animation.start();
    }

    // Kind 17 modal hosts (opcode 55). A host renders in a full-viewport overlay
    // above the mount: a bottom sheet with detents, or a full-screen cover.
    // Presentation is confirmed with event 38, dismissal with 37 and a detent
    // drag with 39; a guarded dismissal attempt reports 36 and stays presented.
    private final java.util.ArrayList<ModalSheet> modals = new java.util.ArrayList<>();
    private Object modalBackCallback;

    public void modal(View view, int style, int flags, float[] heights, int[] kinds, int selected) {
        NodeView root = (NodeView)view;
        ModalSheet sheet = modalFor(root);
        boolean present = (flags & 16) != 0;
        if (sheet == null) {
            if (!present) return;
            sheet = new ModalSheet(this, root);
            modals.add(sheet);
        }
        sheet.configure(style, flags, heights, kinds, selected);
        // A user dismissal must not re-present before managed code observes 37.
        if (!present) sheet.requested = false;
        if (present && !sheet.requested) { sheet.requested = true; sheet.present((flags & 8) != 0); }
        else if (!present && sheet.presented) sheet.dismiss((flags & 8) != 0, true);
        updateModalBack();
    }
    private ModalSheet modalFor(View root) {
        for (ModalSheet sheet : modals) if (sheet.root == root) return sheet;
        return null;
    }
    private void dropModal(ModalSheet sheet) {
        if (sheet.animation != null) { android.animation.Animator running = sheet.animation; sheet.animation = null; running.cancel(); }
        modals.remove(sheet);
        sheet.panel.removeView(sheet.root);
        if (sheet.getParent() != null) ((ViewGroup)sheet.getParent()).removeView(sheet);
        updateModalBack();
    }
    private ModalSheet topModal() {
        for (int i = modals.size() - 1; i >= 0; i--) if (modals.get(i).presented) return modals.get(i);
        return null;
    }
    /** System back while a modal is up targets the modal and never the page stack. */
    private boolean modalBack() {
        ModalSheet sheet = topModal();
        if (sheet == null) return false;
        sheet.attemptDismiss();
        return true;
    }
    private void updateModalBack() {
        if (android.os.Build.VERSION.SDK_INT >= 33) ModalBackApi33.update(this, topModal() != null);
    }
    private static final class ModalBackApi33 {
        static void update(NativeHost host, boolean active) {
            if (active && host.modalBackCallback == null) {
                android.window.OnBackInvokedCallback callback = () -> host.modalBack();
                host.getOnBackInvokedDispatcher().registerOnBackInvokedCallback(android.window.OnBackInvokedDispatcher.PRIORITY_OVERLAY, callback);
                host.modalBackCallback = callback;
            } else if (!active && host.modalBackCallback != null) {
                host.getOnBackInvokedDispatcher().unregisterOnBackInvokedCallback((android.window.OnBackInvokedCallback)host.modalBackCallback);
                host.modalBackCallback = null;
            }
        }
    }
    /** Back on a navigation whose top screen guards popping (opcode 56) asks managed code. */
    private void requestBack() {
        NodeView nav = backNavigation;
        if (nav != null && nav.backIntercept) {
            if (!nav.navigationBusy && nav.navigationDepth > 1) emit(nav.nodeId, 35, nav.navigationDepth, "");
        } else if (backNodeId != 0 && (nav == null || !nav.navigationBusy)) emit(backNodeId, 3, -1, "");
    }
    public void backInterception(View view, boolean intercept) { ((NodeView)view).backIntercept = intercept; }

    private static final class ModalSheet extends FrameLayout {
        final NativeHost activity; final NodeView root;
        final View scrim, grabber; final FrameLayout panel;
        int style, flags, selected; float[] heights = new float[0]; int[] kinds = new int[0];
        boolean presented, requested, dragging; float downY, startTranslation, lastY, velocity; long lastTime;
        android.animation.Animator animation;
        ModalSheet(NativeHost activity, NodeView root) {
            super(activity);
            this.activity = activity; this.root = root;
            float d = activity.density;
            scrim = new View(activity);
            scrim.setBackgroundColor(0x52000000);
            scrim.setAlpha(0);
            scrim.setOnClickListener(v -> { if (style == 1) attemptDismiss(); });
            addView(scrim, new FrameLayout.LayoutParams(-1, -1));
            panel = new FrameLayout(activity);
            panel.setClickable(true);
            addView(panel, new FrameLayout.LayoutParams(-1, -1));
            activity.remove(root);
            panel.addView(root, new FrameLayout.LayoutParams(-1, -1));
            grabber = new View(activity);
            GradientDrawable pill = new GradientDrawable();
            pill.setCornerRadius(2 * d);
            pill.setColor(0x66808080);
            grabber.setBackground(pill);
            FrameLayout.LayoutParams at = new FrameLayout.LayoutParams(Math.round(36 * d), Math.round(5 * d), Gravity.CENTER_HORIZONTAL | Gravity.TOP);
            at.topMargin = Math.round(6 * d);
            panel.addView(grabber, at);
        }
        void configure(int style, int flags, float[] heights, int[] kinds, int selected) {
            boolean moved = presented && (selected != this.selected || !java.util.Arrays.equals(heights, this.heights) || !java.util.Arrays.equals(kinds, this.kinds));
            this.style = style; this.flags = flags; this.heights = heights; this.kinds = kinds; this.selected = selected;
            float d = activity.density;
            GradientDrawable background = new GradientDrawable();
            background.setColor(activity.chromeBackground == 0 ? 0xffffffff : activity.chromeBackground);
            if (style == 1) background.setCornerRadii(new float[]{12*d,12*d,12*d,12*d,0,0,0,0});
            panel.setBackground(background);
            panel.setClipToOutline(true);
            grabber.setVisibility(style == 1 && (flags & 1) != 0 ? View.VISIBLE : View.GONE);
            grabber.bringToFront();
            if (moved && animation == null && !dragging) settle(target(selected), (flags & 8) != 0, null);
        }
        float extent() { return getHeight() > 0 ? getHeight() : activity.mount.getHeight(); }
        float visible(int index) {
            float height = extent();
            if (style == 0 || index < 0 || index >= kinds.length) return height;
            if (kinds[index] == 0) return height / 2;
            if (kinds[index] == 2) return Math.min(height, heights[index] * activity.density);
            return height;
        }
        float target(int index) { return extent() - visible(index); }
        void present(boolean animated) {
            presented = true;
            if (getParent() == null) activity.safeArea.addView(this, new FrameLayout.LayoutParams(-1, -1));
            setVisibility(View.VISIBLE);
            bringToFront();
            int id = root.nodeId;
            Runnable done = () -> { if (isAttachedToWindow()) emit(id, 38, 0, ""); };
            if (!animated || !android.animation.ValueAnimator.areAnimatorsEnabled()) {
                // Size is known only after layout; post so the target uses it.
                post(() -> { panel.setTranslationY(target(selected)); scrim.setAlpha(style == 1 ? 1 : 0); done.run(); });
                return;
            }
            panel.setTranslationY(extent());
            post(() -> settle(target(selected), true, done));
        }
        void settle(float translation, boolean animated, Runnable done) {
            if (animation != null) { android.animation.Animator running = animation; animation = null; running.cancel(); }
            float alpha = style == 1 && translation < extent() ? 1 : 0;
            if (!animated || !android.animation.ValueAnimator.areAnimatorsEnabled()) {
                panel.setTranslationY(translation); scrim.setAlpha(alpha);
                if (done != null) done.run();
                return;
            }
            android.animation.AnimatorSet set = new android.animation.AnimatorSet();
            set.playTogether(
                android.animation.ObjectAnimator.ofFloat(panel, View.TRANSLATION_Y, panel.getTranslationY(), translation),
                android.animation.ObjectAnimator.ofFloat(scrim, View.ALPHA, scrim.getAlpha(), alpha));
            set.setDuration(280);
            set.setInterpolator(t -> 1-(1-t)*(1-t)*(1-t));
            set.addListener(new android.animation.AnimatorListenerAdapter() {
                @Override public void onAnimationEnd(android.animation.Animator animator) {
                    if (animation != animator) return;
                    animation = null;
                    if (done != null) done.run();
                }
            });
            animation = set;
            set.start();
        }
        void dismiss(boolean animated, boolean report) {
            presented = false;
            dragging = false;
            int id = root.nodeId;
            settle(extent(), animated, () -> {
                setVisibility(View.INVISIBLE);
                // Managed code removes the host after 37; keep it parented until then.
                if (report) emit(id, 37, 0, "");
            });
            activity.updateModalBack();
        }
        void attemptDismiss() {
            if (!presented || (flags & 2) == 0) return;
            if ((flags & 4) != 0) emit(root.nodeId, 36, 0, "");
            else dismiss(true, true);
        }
        boolean draggable() { return style == 1 && ((flags & 2) != 0 || kinds.length > 1); }
        @Override public boolean onInterceptTouchEvent(MotionEvent event) {
            if (!draggable() || !presented || animation != null) return false;
            float grip = 56 * activity.density;
            switch (event.getActionMasked()) {
                case MotionEvent.ACTION_DOWN:
                    downY = lastY = event.getY(); lastTime = event.getEventTime(); velocity = 0;
                    startTranslation = panel.getTranslationY();
                    dragging = false;
                    return false;
                case MotionEvent.ACTION_MOVE:
                    // Only the top grip area drags, so sheet content keeps its own scrolling.
                    if (downY - panel.getTranslationY() > grip || downY < panel.getTranslationY()) return false;
                    if (Math.abs(event.getY() - downY) > ViewConfiguration.get(getContext()).getScaledTouchSlop()) {
                        dragging = true;
                        return true;
                    }
                    return false;
                default:
                    return false;
            }
        }
        @Override public boolean onTouchEvent(MotionEvent event) {
            if (!dragging) return super.onTouchEvent(event);
            switch (event.getActionMasked()) {
                case MotionEvent.ACTION_MOVE: {
                    long dt = Math.max(1, event.getEventTime() - lastTime);
                    velocity = (event.getY() - lastY) / dt;
                    lastY = event.getY(); lastTime = event.getEventTime();
                    float min = extent();
                    for (int i = 0; i < kinds.length; i++) min = Math.min(min, target(i));
                    float translation = Math.max(min, Math.min(extent(), startTranslation + event.getY() - downY));
                    panel.setTranslationY(translation);
                    return true;
                }
                case MotionEvent.ACTION_UP:
                case MotionEvent.ACTION_CANCEL: {
                    dragging = false;
                    float shown = extent() - panel.getTranslationY();
                    float smallest = extent();
                    int nearest = selected; float distance = Float.MAX_VALUE;
                    for (int i = 0; i < kinds.length; i++) {
                        smallest = Math.min(smallest, visible(i));
                        float gap = Math.abs(visible(i) - shown);
                        if (gap < distance) { distance = gap; nearest = i; }
                    }
                    boolean fling = velocity > 1.2f && event.getActionMasked() == MotionEvent.ACTION_UP;
                    if ((flags & 2) != 0 && (shown < smallest * .6f || (fling && shown <= smallest + 1))) {
                        if ((flags & 4) != 0) {
                            emit(root.nodeId, 36, 0, "");
                            settle(target(selected), true, null);
                        } else dismiss(true, true);
                        return true;
                    }
                    if (nearest != selected) {
                        selected = nearest;
                        emit(root.nodeId, 39, nearest, "");
                    }
                    settle(target(selected), true, null);
                    return true;
                }
                default:
                    return true;
            }
        }
    }

    @Override public void onBackPressed() {
        if (modalBack()) return;
        if (backNodeId != 0) requestBack();
        else super.onBackPressed();
    }

    public void header(View view, String title, boolean back, boolean canPop, int leading, String[] labels, int foreground) {
        NodeView node = (NodeView)view;
        node.canPop = canPop;
        if (node.isShown()) updateBack(node.nodeId, canPop);
        android.widget.Toolbar toolbar = (android.widget.Toolbar)node.content;
        toolbar.setTitle(title);
        toolbar.setTitleTextColor(foreground);
        toolbar.setNavigationIcon(null);
        if (back) {
            android.util.TypedValue icon = new android.util.TypedValue();
            if (getTheme().resolveAttribute(android.R.attr.homeAsUpIndicator, icon, true) && icon.resourceId != 0) {
                android.graphics.drawable.Drawable drawable = getDrawable(icon.resourceId).mutate();
                drawable.setTint(foreground);
                toolbar.setNavigationIcon(drawable);
            }
        }
        toolbar.setNavigationContentDescription("Back");
        toolbar.setNavigationOnClickListener(v -> emit(node.nodeId, 3, -1, ""));
        toolbar.getMenu().clear();
        for (int i = toolbar.getChildCount() - 1; i >= 0; i--) {
            View child = toolbar.getChildAt(i);
            if ("DotNativeLeading".equals(child.getTag())) toolbar.removeViewAt(i);
        }
        android.widget.LinearLayout start = new android.widget.LinearLayout(this);
        start.setTag("DotNativeLeading");
        for (int i = 0; i < labels.length; i++) {
            final int index = i;
            if (i < leading) {
                Button button = new Button(this);
                button.setText(labels[i]); button.setTextColor(foreground); button.setAllCaps(false);
                android.util.TypedValue ripple = new android.util.TypedValue();
                if(getTheme().resolveAttribute(android.R.attr.selectableItemBackgroundBorderless, ripple, true)) button.setBackgroundResource(ripple.resourceId);
                button.setMinimumWidth(0); button.setMinWidth(0);
                button.setPadding(Math.round(12*density),0,Math.round(12*density),0);
                button.setOnClickListener(v -> emit(node.nodeId, 3, index, ""));
                start.addView(button);
            } else {
                android.text.SpannableString label = new android.text.SpannableString(labels[i]);
                label.setSpan(new android.text.style.ForegroundColorSpan(foreground), 0, label.length(), 0);
                toolbar.getMenu().add(0, i + 1, i, label).setShowAsAction(android.view.MenuItem.SHOW_AS_ACTION_IF_ROOM);
            }
        }
        if (leading > 0) toolbar.addView(start, new android.widget.Toolbar.LayoutParams(-2, -1, android.view.Gravity.START));
        toolbar.setOnMenuItemClickListener(item -> { emit(node.nodeId, 3, item.getItemId() - 1, ""); return true; });
    }

    // --- Picker, DatePicker, WebView and dialogs (docs/native-controls.md) ---
    private static Spinner newSpinner(NativeHost host,NodeView node,int mode){
        Spinner spinner=new Spinner(host,mode);
        spinner.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener(){
            // Programmatic setSelection reports asynchronously during layout; only
            // positions that differ from the committed selection are user choices.
            @Override public void onItemSelected(AdapterView<?> parent,View view,int position,long row){
                int index=position-node.pickerOffset;
                if(node.updating || index<0 || index==node.pickerSelected)return;
                emit(node.nodeId,3,index,"");
            }
            @Override public void onNothingSelected(AdapterView<?> parent){}
        });
        return spinner;
    }
    /** Shows the placeholder as the closed value while hiding it from the option list. */
    private static final class PickerAdapter extends ArrayAdapter<String> {
        private final boolean placeholder;
        PickerAdapter(android.content.Context context,String[] values,boolean placeholder){
            super(context,android.R.layout.simple_spinner_item,values);
            this.placeholder=placeholder;
            setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);
        }
        @Override public View getView(int position,View convert,ViewGroup parent){
            View view=super.getView(position,convert,parent);
            view.setAlpha(placeholder&&position==0?0.6f:1f);
            return view;
        }
        @Override public View getDropDownView(int position,View convert,ViewGroup parent){
            if(placeholder&&position==0){View empty=new View(getContext());empty.setLayoutParams(new AbsListView.LayoutParams(-1,0));return empty;}
            return super.getDropDownView(position,convert instanceof TextView?convert:null,parent);
        }
        @Override public int getViewTypeCount(){return 2;}
        @Override public int getItemViewType(int position){return placeholder&&position==0?1:0;}
        @Override public boolean areAllItemsEnabled(){return !placeholder;}
        @Override public boolean isEnabled(int position){return !(placeholder&&position==0);}
    }
    private static void replaceContent(NodeView node,View next){
        boolean enabled=node.content==null||node.content.isEnabled();
        int index=Math.max(0,node.indexOfChild(node.content));
        if(node.content!=null)node.removeView(node.content);
        node.content=next;next.setEnabled(enabled);node.addView(next,index);
    }
    public void picker(View view,int selected,int style,String placeholder,String[] items){
        NodeView n=(NodeView)view;n.updating=true;
        try{
            if(n.pickerStyle!=style){replaceContent(n,newSpinner(this,n,style==1?Spinner.MODE_DIALOG:Spinner.MODE_DROPDOWN));n.pickerStyle=style;}
            Spinner spinner=(Spinner)n.content;
            boolean hint=selected<0;
            String[] values=items;
            if(hint){values=new String[items.length+1];values[0]=placeholder;System.arraycopy(items,0,values,1,items.length);}
            n.pickerOffset=hint?1:0;n.pickerSelected=selected;
            spinner.setAdapter(new PickerAdapter(this,values,hint));
            spinner.setSelection(hint?0:selected,false);
            spinner.setPrompt(placeholder.isEmpty()?null:placeholder);
        }finally{n.updating=false;}
        n.requestLayout();
    }
    private static java.util.TimeZone dateZone(int mode){return mode==2?java.util.TimeZone.getDefault():java.util.TimeZone.getTimeZone("UTC");}
    private static String formatDate(int mode,long millis){
        java.text.DateFormat format=mode==0?java.text.DateFormat.getDateInstance(java.text.DateFormat.MEDIUM)
            :mode==1?java.text.DateFormat.getTimeInstance(java.text.DateFormat.SHORT)
            :java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.MEDIUM,java.text.DateFormat.SHORT);
        format.setTimeZone(dateZone(mode));
        return format.format(new java.util.Date(millis));
    }
    public void datePicker(View view,int mode,int style,long value,boolean hasMin,long min,boolean hasMax,long max){
        NodeView n=(NodeView)view;
        n.dateMode=mode;n.dateValue=value;n.dateHasMin=hasMin;n.dateMin=min;n.dateHasMax=hasMax;n.dateMax=max;
        n.dateLabel=formatDate(mode,value);
        ((TextView)n.content).setText(n.dateLabel);
        n.requestLayout();
    }
    /** The calendar day of millis in zone, as a local-time instant for DatePicker bounds. */
    private static long localDay(long millis,java.util.TimeZone zone,boolean end){
        java.util.Calendar source=java.util.Calendar.getInstance(zone);source.setTimeInMillis(millis);
        java.util.Calendar local=java.util.Calendar.getInstance();local.clear();
        local.set(source.get(java.util.Calendar.YEAR),source.get(java.util.Calendar.MONTH),source.get(java.util.Calendar.DAY_OF_MONTH),end?23:0,end?59:0,end?59:0);
        return local.getTimeInMillis()+(end?999:0);
    }
    void openDate(NodeView n){
        if(!n.isEnabled() || isFinishing())return;
        int id=n.nodeId,mode=n.dateMode;
        java.util.TimeZone zone=dateZone(mode);
        java.util.Calendar current=java.util.Calendar.getInstance(zone);current.setTimeInMillis(n.dateValue);
        if(mode==1){openTime(id,mode,current);return;}
        android.app.DatePickerDialog dialog=new android.app.DatePickerDialog(this,(picker,year,month,day)->{
            java.util.Calendar chosen=(java.util.Calendar)current.clone();
            chosen.set(year,month,day);
            if(mode==2){openTime(id,mode,chosen);return;}
            chosen.set(java.util.Calendar.HOUR_OF_DAY,0);chosen.set(java.util.Calendar.MINUTE,0);chosen.set(java.util.Calendar.SECOND,0);chosen.set(java.util.Calendar.MILLISECOND,0);
            dateSelected(id,chosen.getTimeInMillis());
        },current.get(java.util.Calendar.YEAR),current.get(java.util.Calendar.MONTH),current.get(java.util.Calendar.DAY_OF_MONTH));
        if(n.dateHasMin)dialog.getDatePicker().setMinDate(localDay(n.dateMin,zone,false));
        if(n.dateHasMax)dialog.getDatePicker().setMaxDate(localDay(n.dateMax,zone,true));
        dialog.show();
    }
    private void openTime(int id,int mode,java.util.Calendar base){
        new android.app.TimePickerDialog(this,(picker,hour,minute)->{
            if(mode==1){dateSelected(id,(hour*60+minute)*60000.0);return;}
            java.util.Calendar chosen=(java.util.Calendar)base.clone();
            chosen.set(java.util.Calendar.HOUR_OF_DAY,hour);chosen.set(java.util.Calendar.MINUTE,minute);chosen.set(java.util.Calendar.SECOND,0);chosen.set(java.util.Calendar.MILLISECOND,0);
            // Rust clamps the result to the node's minimum/maximum.
            dateSelected(id,chosen.getTimeInMillis());
        },base.get(java.util.Calendar.HOUR_OF_DAY),base.get(java.util.Calendar.MINUTE),android.text.format.DateFormat.is24HourFormat(this)).show();
    }
    private static final java.security.SecureRandom secureRandom=new java.security.SecureRandom();
    private static String randomHex(){byte[] b=new byte[16];secureRandom.nextBytes(b);StringBuilder h=new StringBuilder(32);for(byte x:b)h.append(Character.forDigit((x>>4)&15,16)).append(Character.forDigit(x&15,16));return h.toString();}
    private static String jsString(String s){
        StringBuilder o=new StringBuilder("\"");
        for(int i=0;i<s.length();i++){char c=s.charAt(i);if(c=='"'||c=='\\'){o.append('\\').append(c);}else if(c<0x20||c==0x2028||c==0x2029||c=='<'||c=='>'){o.append(String.format("\\u%04x",(int)c));}else o.append(c);}
        return o.append('"').toString();
    }
    /**
     * The only object exposed to page JavaScript: one method, main-thread delivery, policy-checked.
     * addJavascriptInterface publishes the object to EVERY frame, including cross-origin iframes, and androidx.webkit
     * (addWebMessageListener, which can restrict frames) is not a dependency of the template. So the raw interface is
     * registered under an unguessable name and its only method needs a per-page token. The token is generated in
     * onPageStarted (main frame only) and handed solely to a main-frame script (see installScript) that keeps it in a
     * closure and exposes window.<bridgeName>. Limitation: a subframe can still enumerate its window and find the raw
     * interface name, but without the token every call is rejected; the token never leaves the main-frame closure.
     */
    private static final class WebMessageBridge {
        private final java.lang.ref.WeakReference<android.webkit.WebView> view;private final int id;
        final String rawName="dn_"+randomHex();final String appName;volatile String token;
        WebMessageBridge(android.webkit.WebView view,int id,String appName){this.view=new java.lang.ref.WeakReference<>(view);this.id=id;this.appName=appName;}
        /** Rotates the token; called at the start of every main-frame load. */
        String newToken(){String t=randomHex();token=t;return t;}
        /** Runs in the main frame only (evaluateJavascript). The script is idempotent for one token. */
        String installScript(String t){
            return "(function(){try{var r=window["+jsString(rawName)+"];if(!r)return;var t="+jsString(t)+";window["+jsString(appName)+"]=Object.freeze({postMessage:function(m){r.postMessage(t,String(m));}});}catch(e){}})();";
        }
        void revoke(){token=null;}
        @android.webkit.JavascriptInterface public void postMessage(String presented,String message){
            String current=token;
            if(current==null || presented==null || !java.security.MessageDigest.isEqual(current.getBytes(java.nio.charset.StandardCharsets.UTF_8),presented.getBytes(java.nio.charset.StandardCharsets.UTF_8)))return;
            if(message==null || message.length()>512*1024)return;
            mainHandler.post(()->{
                android.webkit.WebView web=view.get();
                String url=web==null?null:web.getUrl();
                if(url!=null && webBridgeAllows(id,url))event(id,54,0,message);
            });
        }
    }
    private static android.webkit.WebView newWebView(NativeHost host,NodeView node){
        android.webkit.WebView web=new android.webkit.WebView(host);
        android.webkit.WebSettings settings=web.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setAllowFileAccess(false);
        settings.setAllowContentAccess(false);
        settings.setAllowFileAccessFromFileURLs(false);
        settings.setAllowUniversalAccessFromFileURLs(false);
        settings.setGeolocationEnabled(false);
        settings.setMixedContentMode(android.webkit.WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        int id=node.nodeId;
        web.setWebViewClient(new android.webkit.WebViewClient(){
            @Override public boolean shouldOverrideUrlLoading(android.webkit.WebView view,android.webkit.WebResourceRequest request){
                if(!request.isForMainFrame())return false;
                return !webNavigation(id,request.getUrl().toString());
            }
            @Override public void onPageStarted(android.webkit.WebView view,String url,android.graphics.Bitmap icon){
                WebMessageBridge bridge=node.bridge;
                // onPageStarted is main-frame only; the new token belongs to this document. Injected again in onPageFinished in case this ran before the new document existed.
                if(bridge!=null)view.evaluateJavascript(bridge.installScript(bridge.newToken()),null);
                emit(id,48,0,url==null?"":url);
            }
            @Override public void onPageFinished(android.webkit.WebView view,String url){
                WebMessageBridge bridge=node.bridge;String token=bridge==null?null:bridge.token;
                if(token!=null)view.evaluateJavascript(bridge.installScript(token),null);
                emit(id,49,0,url==null?"":url);
            }
            @Override public void onReceivedError(android.webkit.WebView view,android.webkit.WebResourceRequest request,android.webkit.WebResourceError error){
                if(request.isForMainFrame())emit(id,50,error.getErrorCode(),request.getUrl()+"\n"+error.getDescription());
            }
            @Override public void doUpdateVisitedHistory(android.webkit.WebView view,String url,boolean reload){if(!reload && url!=null)emit(id,51,0,url);}
        });
        return web;
    }
    private static android.webkit.WebView web(View view){return (android.webkit.WebView)((NodeView)view).content;}
    public void webSource(View view,int kind,String content,String base){
        android.webkit.WebView web=web(view);
        if(kind==1)web.loadUrl(content);
        else if(kind==2)web.loadDataWithBaseURL(base.isEmpty()?null:base,content,"text/html","utf-8",null);
        else web.loadUrl("about:blank");
    }
    public void webPolicy(View view,boolean javascript){web(view).getSettings().setJavaScriptEnabled(javascript);}
    // A changed interface becomes visible to pages after their next load.
    public void webBridge(View view,String name){
        NodeView n=(NodeView)view;android.webkit.WebView web=web(view);
        if(name.equals(n.bridgeName))return;
        if(n.bridge!=null){web.removeJavascriptInterface(n.bridge.rawName);n.bridge.revoke();n.bridge=null;}
        n.bridgeName=name;
        if(!name.isEmpty()){n.bridge=new WebMessageBridge(web,n.nodeId,name);web.addJavascriptInterface(n.bridge,n.bridge.rawName);}
    }
    public void webEvaluate(View view,int request,String script){
        int id=((NodeView)view).nodeId;
        web(view).evaluateJavascript(script,value->emit(id,53,0,Integer.toUnsignedString(request)+":"+(value==null?"null":value)));
    }
    public void webCommand(View view,int command,String argument){
        android.webkit.WebView web=web(view);
        switch(command){
            case 0:if(web.canGoBack())web.goBack();break;
            case 1:if(web.canGoForward())web.goForward();break;
            case 2:web.reload();break;
            case 3:web.stopLoading();break;
            case 4:web.loadUrl(argument);break;
        }
    }
    /** Called before a deleted node's view is removed: WebViews must be destroyed explicitly. */
    public void releaseNode(View view){
        NodeView n=(NodeView)view;
        if(n.content instanceof android.webkit.WebView web){
            remove(n);n.removeView(web);
            if(n.bridge!=null){web.removeJavascriptInterface(n.bridge.rawName);n.bridge.revoke();n.bridge=null;}
            web.stopLoading();web.setWebViewClient(new android.webkit.WebViewClient());web.destroy();
        }
    }
    private static final class DialogState {android.app.AlertDialog dialog;boolean done;}
    private final android.util.SparseArray<DialogState> dialogs=new android.util.SparseArray<>();
    private static void dialogButton(android.app.AlertDialog.Builder builder,int slot,String label,android.content.DialogInterface.OnClickListener listener){
        if(slot==android.content.DialogInterface.BUTTON_POSITIVE)builder.setPositiveButton(label,listener);
        else if(slot==android.content.DialogInterface.BUTTON_NEUTRAL)builder.setNeutralButton(label,listener);
        else builder.setNegativeButton(label,listener);
    }
    public void presentDialog(int request,int style,boolean input,boolean secure,String title,String message,String placeholder,String initial,int[] roles,String[] labels){
        if(isFinishing() || isDestroyed()){emit(request,55,-1,"");return;}
        int cancelIndex=-1;
        for(int i=0;i<roles.length;i++)if(roles[i]==1)cancelIndex=i;
        final int cancel=cancelIndex;
        final EditText field=input?new EditText(this):null;
        if(field!=null){
            field.setSingleLine(true);field.setHint(placeholder);field.setText(initial);field.setSelection(field.length());
            field.setInputType(android.text.InputType.TYPE_CLASS_TEXT|(secure?android.text.InputType.TYPE_TEXT_VARIATION_PASSWORD:0));
        }
        DialogState state=new DialogState();
        java.util.function.IntConsumer finish=index->{
            if(state.done)return;
            state.done=true;dialogs.remove(request);
            emit(request,55,index,field==null?"":field.getText().toString());
        };
        android.app.AlertDialog.Builder builder=new android.app.AlertDialog.Builder(this);
        boolean list=style==1 || roles.length>3;
        int[] slotRoles={-1,-1,-1};
        int[] slots={android.content.DialogInterface.BUTTON_POSITIVE,android.content.DialogInterface.BUTTON_NEUTRAL,android.content.DialogInterface.BUTTON_NEGATIVE};
        if(list){
            // AlertDialog hides list items when a message is set; fold it into the title.
            String heading=title.isEmpty()?message:message.isEmpty()?title:title+"\n\n"+message;
            if(!heading.isEmpty())builder.setTitle(heading);
            String[] items=new String[cancel>=0?labels.length-1:labels.length];int[] map=new int[items.length];
            for(int i=0,k=0;i<labels.length;i++)if(i!=cancel){items[k]=labels[i];map[k++]=i;}
            builder.setItems(items,(dialog,which)->finish.accept(map[which]));
            if(cancel>=0)builder.setNegativeButton(labels[cancel],(dialog,which)->finish.accept(cancel));
        }else{
            if(!title.isEmpty())builder.setTitle(title);
            if(!message.isEmpty())builder.setMessage(message);
            // Rightmost (positive) is the last non-cancel button; cancel is negative.
            int next=0;
            for(int i=roles.length-1;i>=0;i--){
                if(i==cancel)continue;
                final int index=i;slotRoles[next]=roles[i];
                dialogButton(builder,slots[next++],labels[i],(dialog,which)->finish.accept(index));
            }
            if(cancel>=0)dialogButton(builder,android.content.DialogInterface.BUTTON_NEGATIVE,labels[cancel],(dialog,which)->finish.accept(cancel));
        }
        if(field!=null){
            FrameLayout box=new FrameLayout(this);int pad=Math.round(20*density);box.setPadding(pad,0,pad,0);box.addView(field);builder.setView(box);
        }
        builder.setOnCancelListener(dialog->finish.accept(cancel));
        builder.setOnDismissListener(dialog->finish.accept(cancel));
        android.app.AlertDialog dialog=builder.create();
        state.dialog=dialog;
        dialog.setOnShowListener(shown->{
            emit(request,55,-2,"");
            for(int i=0;i<3;i++)if(slotRoles[i]==2){Button button=dialog.getButton(slots[i]);if(button!=null)button.setTextColor(0xffd32f2f);}
        });
        dialogs.put(request,state);
        dialog.show();
    }
    public void closeDialog(int request){
        DialogState state=dialogs.get(request);
        if(state==null)return;
        state.done=true;dialogs.remove(request);state.dialog.dismiss();
    }
    public float[] measure(int kind,String text,float font,float width,byte[] data,String family,int weight,boolean italic,int alignment,int maxLines,int overflow,float letterSpacing,float lineHeight,int decoration,byte[] runs,String axes,int keyboard,int action,int capitalization,int autofill,int flags){
        View v=measureControls.get(kind);
        if(v==null) switch(kind){
            case 2:v=measureText;break;case 3:v=measureButton;break;
            case 5:v=new EditText(this);break;case 6:v=new android.widget.Switch(this);break;
            case 7:v=new SeekBar(this);break;
            case 12:v=new android.widget.RadioButton(this);break;
            case 13:return new float[]{Math.max(0,width),headerHeight};
            case 14:v=newBottomNavigation(this);break;
            case 8:{if(data==null)throw new IllegalArgumentException("Missing encoded image");android.graphics.BitmapFactory.Options bounds=new android.graphics.BitmapFactory.Options();bounds.inJustDecodeBounds=true;android.graphics.BitmapFactory.decodeByteArray(data,0,data.length,bounds);if(bounds.outWidth<=0||bounds.outHeight<=0)throw new IllegalArgumentException("Invalid encoded image");int orientation=imageOrientation(data);return orientation>=5&&orientation<=8?new float[]{bounds.outHeight/density,bounds.outWidth/density}:new float[]{bounds.outWidth/density,bounds.outHeight/density};}
            case 9:{android.graphics.drawable.Drawable icon=getDrawable(icon(text));return new float[]{icon.getIntrinsicWidth()/density,icon.getIntrinsicHeight()/density};}
            case 16:case 20:return new float[]{0,0};
            case 18:v=new Spinner(this,Spinner.MODE_DROPDOWN);break;
            case 19:{Button field=new Button(this);field.setAllCaps(false);v=field;break;}
            default:throw new IllegalArgumentException("Container requested leaf measure");
        }
        // Pickers measure their longest label; date fields a wide sample in their mode.
        if(kind==18)((Spinner)v).setAdapter(new ArrayAdapter<>(this,android.R.layout.simple_spinner_item,new String[]{text}));
        if(kind==19){int mode=0;try{mode=Integer.parseInt(text);}catch(NumberFormatException ignored){}text=formatDate(mode,1727564280000L);}
        if(kind==18||kind==19)v.setMinimumWidth(Math.round(96*density));
        if(measureControls.get(kind)==null){
            measureControls.put(kind,v);
            v.setLayoutParams(new ViewGroup.LayoutParams(-2,-2));
            v.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        }
        if(v instanceof TextView){textStyle((TextView)v,text,font,0xff000000);applyTypography((TextView)v,kind,family,weight,italic,alignment,maxLines,overflow,letterSpacing,lineHeight,decoration);}
        if(v instanceof TextView)((TextView)v).setFontVariationSettings(axes==null||axes.isEmpty()?null:axes);
        if(kind==2)applyRuns((TextView)v,runs,axes);
        if(kind==5)configureInput((EditText)v,keyboard,action,capitalization,autofill,flags);
        if(kind==5 || kind==7)v.setMinimumWidth(Math.round(120*density));
        int spec=width<0?View.MeasureSpec.makeMeasureSpec(0,View.MeasureSpec.UNSPECIFIED):View.MeasureSpec.makeMeasureSpec(Math.max(0,Math.round(width*density)),View.MeasureSpec.AT_MOST);
        v.forceLayout();
        v.measure(spec,View.MeasureSpec.makeMeasureSpec(0,View.MeasureSpec.UNSPECIFIED));
        return new float[]{v.getMeasuredWidth()/density,v.getMeasuredHeight()/density};
    }
    public void scrollPosition(View view,int revision,float offset,boolean observe){
        NodeView node=(NodeView)view;
        boolean changed=node.scrollRevision!=revision;
        node.scrollRevision=revision;node.observeScroll=observe;
        if(changed){node.requestedScroll=Math.round(offset*density);node.pendingScroll=true;}
        node.requestLayout();
    }
    private void observeScroll(NodeView node){
        if(!node.touchObserved){
            node.touchObserved=true;
            android.view.GestureDetector tap=new android.view.GestureDetector(this,new android.view.GestureDetector.SimpleOnGestureListener(){
                @Override public boolean onSingleTapUp(MotionEvent event){NativeHost.emit(node.nodeId,12,event.getY()/density,"");return false;}
            });
            node.content.setOnTouchListener((view,event)->{tap.onTouchEvent(event);return false;});
        }
        node.content.setOnScrollChangeListener((v,x,y,oldX,oldY)->node.reportScroll());
    }
    public void scrollPolicy(View view, boolean contain, int axis) {
        NodeView node = (NodeView)view;
        if(node.content instanceof NativeCollection){((NativeCollection)node.content).setContain(contain);return;}
        boolean horizontal = axis == 1;
        if ((node.content instanceof NativeHorizontalScroll) != horizontal) {
            ((ViewGroup)node.content).removeView(node.document);
            node.removeView(node.content);
            node.content = horizontal ? new NativeHorizontalScroll(this) : new NativeScroll(this);
            ((ViewGroup)node.content).addView(node.document);
            node.addView(node.content);
            observeScroll(node);
            node.requestLayout();
        }
        if (horizontal) ((NativeHorizontalScroll)node.content).setContain(contain);
        else ((NativeScroll)node.content).setContain(contain);
    }

    private static final class NativeHorizontalScroll extends android.widget.HorizontalScrollView {
        private boolean contain;
        private boolean touching;
        NativeHorizontalScroll(android.content.Context context) { super(context); }

        void setContain(boolean value) {
            contain = value;
            if (touching && getParent() != null) getParent().requestDisallowInterceptTouchEvent(value);
        }

        @Override public boolean dispatchTouchEvent(MotionEvent event) {
            int action = event.getActionMasked();
            if (action == MotionEvent.ACTION_DOWN) {
                touching = true;
                if (contain && getParent() != null) getParent().requestDisallowInterceptTouchEvent(true);
            }
            try { return super.dispatchTouchEvent(event); }
            finally {
                if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) {
                    touching = false;
                    if (contain && getParent() != null) getParent().requestDisallowInterceptTouchEvent(false);
                }
            }
        }
    }

    private static final class NativeScroll extends androidx.core.widget.NestedScrollView {
        private boolean contain;
        private boolean touching;
        NativeScroll(android.content.Context context) { super(context); }

        void setContain(boolean value) {
            contain = value;
            if (value) {
                stopNestedScroll(androidx.core.view.ViewCompat.TYPE_TOUCH);
                stopNestedScroll(androidx.core.view.ViewCompat.TYPE_NON_TOUCH);
            }
            setNestedScrollingEnabled(!value);
            if (touching && getParent() != null) getParent().requestDisallowInterceptTouchEvent(value);
        }

        @Override public boolean dispatchTouchEvent(MotionEvent event) {
            int action = event.getActionMasked();
            if (action == MotionEvent.ACTION_DOWN) {
                touching = true;
                if (contain && getParent() != null) getParent().requestDisallowInterceptTouchEvent(true);
            }
            try { return super.dispatchTouchEvent(event); }
            finally {
                if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) {
                    touching = false;
                    if (contain && getParent() != null) getParent().requestDisallowInterceptTouchEvent(false);
                }
            }
        }
    }

    // RecyclerView owns cell lifetimes; managed row subtrees remain keyed by node ID.
    private static final class NativeCollection extends RecyclerView {
        final NodeView owner;
        final LinearLayoutManager manager;
        final Rows adapter;
        View[] rows=new View[0];
        int[] offsets=new int[]{0};
        boolean applying=false,contain=true;
        int pendingOffset=-1;
        NativeCollection(NativeHost host,NodeView owner){
            super(host);this.owner=owner;
            manager=new LinearLayoutManager(host);
            manager.setItemPrefetchEnabled(false);
            setLayoutManager(manager);setItemAnimator(null);setItemViewCacheSize(0);
            getRecycledViewPool().setMaxRecycledViews(0,32);
            adapter=new Rows();adapter.setHasStableIds(true);setAdapter(adapter);
            setClipChildren(true);setClipToPadding(true);
            addOnScrollListener(new OnScrollListener(){@Override public void onScrolled(RecyclerView view,int dx,int dy){report();}});
        }
        void setContain(boolean value){
            contain=value;
            if(value){stopNestedScroll(androidx.core.view.ViewCompat.TYPE_TOUCH);stopNestedScroll(androidx.core.view.ViewCompat.TYPE_NON_TOUCH);}
            setNestedScrollingEnabled(!value);
        }
        int offset(){
            if(pendingOffset>=0)return pendingOffset;
            int first=manager.findFirstVisibleItemPosition();
            View view=first==NO_POSITION?null:manager.findViewByPosition(first);
            return view==null?0:Math.max(0,offsets[Math.min(first,rows.length)]-manager.getDecoratedTop(view));
        }
        void update(View[] next,float[] logical){
            float density=getResources().getDisplayMetrics().density;
            int[] nextOffsets=new int[logical.length];
            for(int i=0;i<logical.length;i++)nextOffsets[i]=Math.round(logical[i]*density);
            boolean changed=!java.util.Arrays.equals(rows,next)||!java.util.Arrays.equals(offsets,nextOffsets);
            if(!changed && !owner.pendingScroll)return;
            int target=owner.pendingScroll?owner.requestedScroll:offset();
            View[] oldRows=rows;int[] oldOffsets=offsets;
            applying=true;
            DiffUtil.DiffResult diff=DiffUtil.calculateDiff(new DiffUtil.Callback(){
                public int getOldListSize(){return oldRows.length;}
                public int getNewListSize(){return next.length;}
                public boolean areItemsTheSame(int a,int b){return ((NodeView)oldRows[a]).nodeId==((NodeView)next[b]).nodeId;}
                public boolean areContentsTheSame(int a,int b){return oldRows[a]==next[b] && oldOffsets[a+1]-oldOffsets[a]==nextOffsets[b+1]-nextOffsets[b];}
            },false);
            rows=next;offsets=nextOffsets;
            diff.dispatchUpdatesTo(adapter);
            target=Math.min(target,Math.max(0,offsets[offsets.length-1]-getHeight()));
            int position=0;while(position+1<rows.length && offsets[position+1]<=target)position++;
            if(rows.length>0)manager.scrollToPositionWithOffset(position,offsets[position]-target);
            pendingOffset=target;owner.pendingScroll=false;
            requestLayout();
        }
        @Override protected void onLayout(boolean changed,int l,int t,int r,int b){
            super.onLayout(changed,l,t,r,b);
            applying=false;pendingOffset=-1;report();
        }
        void report(){
            if(applying||!owner.observeScroll||owner.pendingScroll||getHeight()==0)return;
            float density=getResources().getDisplayMetrics().density;
            float position=offset()/density,viewport=getHeight()/density;
            if(position==owner.lastOffset && viewport==owner.lastViewport && owner.lastScrollRevision==owner.scrollRevision)return;
            owner.lastOffset=position;owner.lastViewport=viewport;owner.lastScrollRevision=owner.scrollRevision;
            emit(owner.nodeId,10,position,owner.scrollRevision+":"+viewport);
        }
        @Override public boolean dispatchTouchEvent(MotionEvent event){
            if(event.getActionMasked()==MotionEvent.ACTION_DOWN && contain && getParent()!=null)getParent().requestDisallowInterceptTouchEvent(true);
            try{return super.dispatchTouchEvent(event);}finally{
                if((event.getActionMasked()==MotionEvent.ACTION_UP||event.getActionMasked()==MotionEvent.ACTION_CANCEL)&&getParent()!=null)getParent().requestDisallowInterceptTouchEvent(false);
            }
        }
        final class Rows extends RecyclerView.Adapter<Cell> {
            @Override public int getItemCount(){return rows.length;}
            @Override public long getItemId(int position){return Integer.toUnsignedLong(((NodeView)rows[position]).nodeId);}
            @Override public Cell onCreateViewHolder(ViewGroup parent,int type){return new Cell(new FrameLayout(getContext()));}
            @Override public void onBindViewHolder(Cell cell,int position){
                FrameLayout box=(FrameLayout)cell.itemView;
                box.removeAllViews();
                View row=rows[position];if(row.getParent()!=null)((ViewGroup)row.getParent()).removeView(row);
                box.setLayoutParams(new RecyclerView.LayoutParams(LayoutParams.MATCH_PARENT,Math.max(0,offsets[position+1]-offsets[position])));
                box.addView(row,new FrameLayout.LayoutParams(LayoutParams.MATCH_PARENT,LayoutParams.MATCH_PARENT));
            }
            @Override public void onViewRecycled(Cell cell){((FrameLayout)cell.itemView).removeAllViews();super.onViewRecycled(cell);}
        }
        static final class Cell extends RecyclerView.ViewHolder {Cell(FrameLayout box){super(box);}}
    }

    // Gesture recognizers (opcode 60), pull-to-refresh (61) and row swipe actions (62).
    public void gestures(View view,int mask,int taps,float longPress,int axis,int swipe,int flags){
        NodeView node=(NodeView)view;
        if(node.gestures!=null)node.gestures.cancel(node);
        node.gestures=mask==0?null:new Gestures(this,mask,taps,longPress,axis,swipe,flags);
    }
    public void refreshControl(View view,boolean enabled,boolean refreshing){
        NodeView node=(NodeView)view;
        if(!enabled){if(node.refresher!=null){node.refresher.detach(node);node.refresher=null;}return;}
        if(node.refresher==null)node.refresher=new Refresher(this);
        node.refresher.setRefreshing(node,refreshing);
    }
    public void swipeActions(View view,String[] titles,int[] backgrounds,int[] foregrounds,int[] destructive,int leading){
        NodeView node=(NodeView)view;
        if(node.swipe!=null){node.swipe.detach(node);node.swipe=null;}
        if(titles.length>0)node.swipe=new SwipeRow(this,node,titles,backgrounds,foregrounds,destructive,leading);
    }
    private static String points(float... values){
        StringBuilder out=new StringBuilder();
        for(int i=0;i<values.length;i++){if(i>0)out.append(',');float v=values[i];out.append(Float.isFinite(v)&&v!=0?Float.toString(v):"0");}
        return out.toString();
    }
    /** Marks views a NodeView owns besides its managed children. */
    private static final String DECOR="DotNativeDecor";

    /**
     * Touch-stream gesture recognition for one node. Coordinates are reported in
     * logical units relative to the node. A recognizer that wins (pan, long press,
     * pinch) claims the stream: children receive CANCEL and ancestors may no longer
     * intercept, so an axis-constrained pan leaves the other axis to scroll views.
     */
    static final class Gestures {
        static final int TAP=1,LONG=2,PAN=4,PINCH=8,ROTATION=16,SWIPE=32;
        final int mask,taps,axis,swipe;final boolean simultaneous;final long pressMillis;
        final float density;final int slop,doubleTap;
        float downX,downY,lastX,lastY;long downTime,lastTapTime;float tapX,tapY;int tapCount;
        boolean moved,panning,pressing,claimed,selfTarget,twoFinger,transformed;
        float startSpan,startAngle,scale=1,angle;long transformTime;float scaleVelocity,angleVelocity;
        VelocityTracker velocity;Runnable press;
        Gestures(NativeHost host,int mask,int taps,float longPress,int axis,int swipe,int flags){
            this.mask=mask;this.taps=taps;this.axis=axis;this.swipe=swipe;this.simultaneous=(flags&1)!=0;
            pressMillis=Math.round(longPress*1000);density=host.density;
            ViewConfiguration config=ViewConfiguration.get(host);slop=config.getScaledTouchSlop();doubleTap=ViewConfiguration.getDoubleTapTimeout();
        }
        boolean has(int bit){return (mask&bit)!=0;}
        void emit(NodeView node,int kind,float value,float... values){NativeHost.emit(node.nodeId,kind,value,points(values));}
        void claim(NodeView node){
            claimed=true;
            if(!simultaneous && node.getParent()!=null)node.getParent().requestDisallowInterceptTouchEvent(true);
        }
        void cancel(NodeView node){
            if(press!=null){node.removeCallbacks(press);press=null;}
            if(pressing)emit(node,41,4,lastX/density,lastY/density);
            if(panning)emit(node,42,4,(lastX-downX)/density,(lastY-downY)/density,0,0,lastX/density,lastY/density);
            if(twoFinger)endTransform(node,4);
            reset();
        }
        void reset(){
            moved=panning=pressing=claimed=selfTarget=twoFinger=transformed=false;
            if(velocity!=null){velocity.recycle();velocity=null;}
        }
        private float span(MotionEvent e){return (float)Math.hypot(e.getX(0)-e.getX(1),e.getY(0)-e.getY(1));}
        private float angle(MotionEvent e){return (float)Math.atan2(e.getY(1)-e.getY(0),e.getX(1)-e.getX(0));}
        private void endTransform(NodeView node,int phase){
            float cx=lastX/density,cy=lastY/density;
            if(has(PINCH))emit(node,43,phase,scale,phase==3?scaleVelocity:0,cx,cy);
            if(has(ROTATION))emit(node,44,phase,angle,phase==3?angleVelocity:0,cx,cy);
            twoFinger=false;
        }
        void feed(NodeView node,MotionEvent e){
            int action=e.getActionMasked();
            if(velocity==null)velocity=VelocityTracker.obtain();
            velocity.addMovement(e);
            float x=e.getX(),y=e.getY();
            switch(action){
                case MotionEvent.ACTION_DOWN:{
                    reset();velocity=VelocityTracker.obtain();velocity.addMovement(e);
                    downX=lastX=x;downY=lastY=y;downTime=e.getEventTime();
                    if(has(LONG)){
                        press=()->{press=null;if(!moved&&!twoFinger){pressing=true;claim(node);emit(node,41,1,downX/density,downY/density);}};
                        node.postDelayed(press,pressMillis);
                    }
                    break;
                }
                case MotionEvent.ACTION_POINTER_DOWN:
                    if(e.getPointerCount()==2&&(has(PINCH)||has(ROTATION))&&!pressing){
                        if(press!=null){node.removeCallbacks(press);press=null;}
                        if(panning){emit(node,42,4,(lastX-downX)/density,(lastY-downY)/density,0,0,x/density,y/density);panning=false;}
                        twoFinger=true;transformed=true;moved=true;startSpan=Math.max(1,span(e));startAngle=angle(e);scale=1;angle=0;
                        scaleVelocity=angleVelocity=0;transformTime=e.getEventTime();
                        lastX=(e.getX(0)+e.getX(1))/2;lastY=(e.getY(0)+e.getY(1))/2;
                        claim(node);
                        if(has(PINCH))emit(node,43,1,1,0,lastX/density,lastY/density);
                        if(has(ROTATION))emit(node,44,1,0,0,lastX/density,lastY/density);
                    }
                    break;
                case MotionEvent.ACTION_MOVE:{
                    if(twoFinger&&e.getPointerCount()>=2){
                        float nextScale=span(e)/startSpan;
                        float nextAngle=angle(e)-startAngle;
                        if(nextAngle>Math.PI)nextAngle-=2*Math.PI;else if(nextAngle<-Math.PI)nextAngle+=2*Math.PI;
                        float dt=Math.max(1,e.getEventTime()-transformTime)/1000f;
                        scaleVelocity=(nextScale-scale)/dt;angleVelocity=(nextAngle-angle)/dt;
                        scale=nextScale;angle=nextAngle;transformTime=e.getEventTime();
                        lastX=(e.getX(0)+e.getX(1))/2;lastY=(e.getY(0)+e.getY(1))/2;
                        if(has(PINCH))emit(node,43,2,scale,scaleVelocity,lastX/density,lastY/density);
                        if(has(ROTATION))emit(node,44,2,angle,angleVelocity,lastX/density,lastY/density);
                        break;
                    }
                    lastX=x;lastY=y;
                    float dx=x-downX,dy=y-downY;
                    if(!moved&&Math.hypot(dx,dy)>slop){moved=true;if(press!=null){node.removeCallbacks(press);press=null;}}
                    if(has(PAN)&&!panning&&moved&&!pressing){
                        boolean dominant=axis==1?Math.abs(dx)>Math.abs(dy):axis==2?Math.abs(dy)>Math.abs(dx):true;
                        if(dominant){panning=true;claim(node);emit(node,42,1,0,0,0,0,downX/density,downY/density);}
                    }
                    if(panning){
                        velocity.computeCurrentVelocity(1000);
                        float tx=axis==2?0:dx,ty=axis==1?0:dy,vx=axis==2?0:velocity.getXVelocity(),vy=axis==1?0:velocity.getYVelocity();
                        emit(node,42,2,tx/density,ty/density,vx/density,vy/density,x/density,y/density);
                    }
                    break;
                }
                case MotionEvent.ACTION_POINTER_UP:
                    if(twoFinger&&e.getPointerCount()<=2)endTransform(node,3);
                    break;
                case MotionEvent.ACTION_UP:{
                    if(press!=null){node.removeCallbacks(press);press=null;}
                    velocity.computeCurrentVelocity(1000);
                    float vx=velocity.getXVelocity(),vy=velocity.getYVelocity(),dx=x-downX,dy=y-downY;
                    if(twoFinger)endTransform(node,3);
                    if(pressing)emit(node,41,3,x/density,y/density);
                    if(panning){
                        float tx=axis==2?0:dx,ty=axis==1?0:dy;
                        emit(node,42,3,tx/density,ty/density,(axis==2?0:vx)/density,(axis==1?0:vy)/density,x/density,y/density);
                    }
                    if(has(SWIPE)&&!pressing&&!transformed){
                        int direction=swipeDirection(dx/density,dy/density,vx/density,vy/density)&swipe;
                        if(direction!=0)emit(node,45,direction,downX/density,downY/density);
                    }
                    if(has(TAP)&&!moved&&!pressing&&!panning&&(selfTarget||claimed)&&e.getEventTime()-downTime<ViewConfiguration.getLongPressTimeout()){
                        boolean chained=e.getEventTime()-lastTapTime<=doubleTap&&Math.hypot(x-tapX,y-tapY)<=slop*4;
                        tapCount=chained?tapCount+1:1;lastTapTime=e.getEventTime();tapX=x;tapY=y;
                        if(tapCount>=taps){tapCount=0;emit(node,40,taps,x/density,y/density);}
                    }
                    reset();
                    break;
                }
                case MotionEvent.ACTION_CANCEL:
                    cancel(node);
                    break;
            }
        }
        static int swipeDirection(float dx,float dy,float vx,float vy){
            if(Math.abs(dx)>=Math.abs(dy)){
                if(Math.abs(dx)<24||Math.abs(vx)<300||Math.signum(dx)!=Math.signum(vx))return 0;
                return dx>0?1:2;
            }
            if(Math.abs(dy)<24||Math.abs(vy)<300||Math.signum(dy)!=Math.signum(vy))return 0;
            return dy<0?4:8;
        }
    }

    /** Lightweight pull-to-refresh: an indeterminate spinner pulled down from the top edge. */
    static final class Refresher {
        final ProgressBar spinner;final float density;final int slop,size;
        float downX,downY,pull;boolean pulling,refreshing,tracking;
        Refresher(NativeHost host){
            density=host.density;slop=ViewConfiguration.get(host).getScaledTouchSlop();size=Math.round(40*density);
            spinner=new ProgressBar(host,null,android.R.attr.progressBarStyleSmall);
            spinner.setIndeterminate(true);spinner.setTag(DECOR);
            GradientDrawable circle=new GradientDrawable();circle.setShape(GradientDrawable.OVAL);circle.setColor(0xfffafafa);
            spinner.setBackground(circle);spinner.setElevation(6*density);
            int inset=Math.round(8*density);spinner.setPadding(inset,inset,inset,inset);
            spinner.setVisibility(View.GONE);
        }
        float threshold(){return 72*density;}
        void attach(NodeView node){
            if(spinner.getParent()!=node){if(spinner.getParent()!=null)((ViewGroup)spinner.getParent()).removeView(spinner);node.addView(spinner);}
            spinner.bringToFront();
            spinner.measure(View.MeasureSpec.makeMeasureSpec(size,View.MeasureSpec.EXACTLY),View.MeasureSpec.makeMeasureSpec(size,View.MeasureSpec.EXACTLY));
            int left=(node.getWidth()-size)/2;
            spinner.layout(left,-size,left+size,0);
        }
        void detach(NodeView node){spinner.animate().cancel();if(spinner.getParent()!=null)((ViewGroup)spinner.getParent()).removeView(spinner);}
        void show(NodeView node,float offset,boolean animate){
            attach(node);spinner.setVisibility(View.VISIBLE);
            spinner.setRotation(refreshing?0:offset/threshold()*270);
            if(animate)spinner.animate().translationY(offset).setDuration(180).start();
            else{spinner.animate().cancel();spinner.setTranslationY(offset);}
        }
        void hide(NodeView node){
            spinner.animate().translationY(0).setDuration(180).withEndAction(()->{if(!refreshing&&!pulling)spinner.setVisibility(View.GONE);}).start();
        }
        void setRefreshing(NodeView node,boolean value){
            if(value==refreshing)return;
            refreshing=value;
            if(value)show(node,size+16*density,true);else hide(node);
        }
        boolean claimed(){return pulling;}
        boolean atTop(NodeView node){
            View content=node.content;
            return content!=null&&!(content instanceof android.widget.HorizontalScrollView)&&!content.canScrollVertically(-1);
        }
        void feed(NodeView node,MotionEvent e){
            switch(e.getActionMasked()){
                case MotionEvent.ACTION_DOWN:downX=e.getX();downY=e.getY();pull=0;pulling=false;tracking=!refreshing&&atTop(node);break;
                case MotionEvent.ACTION_MOVE:{
                    float dx=e.getX()-downX,dy=e.getY()-downY;
                    if(tracking&&!pulling&&dy>slop&&dy>Math.abs(dx)&&atTop(node)){
                        pulling=true;downY+=slop;
                        if(node.getParent()!=null)node.getParent().requestDisallowInterceptTouchEvent(true);
                    }
                    if(pulling){pull=Math.max(0,(e.getY()-downY)*0.5f);show(node,Math.min(pull,threshold()*1.5f),false);}
                    break;
                }
                case MotionEvent.ACTION_UP:case MotionEvent.ACTION_CANCEL:
                    if(pulling){
                        if(e.getActionMasked()==MotionEvent.ACTION_UP&&pull>=threshold()){
                            refreshing=true;show(node,size+16*density,true);NativeHost.emit(node.nodeId,46,-1,"");
                        }else hide(node);
                    }
                    pulling=tracking=false;
                    break;
            }
        }
    }

    /** Leading/trailing buttons revealed by dragging a row horizontally. */
    static final class SwipeRow {
        final ViewGroup panel;final float density;final int slop,leading;final float[] widths;final int[] destructive;
        float downX,downY,start,offset;boolean dragging,tracking,closing;VelocityTracker velocity;
        SwipeRow(NativeHost host,NodeView node,String[] titles,int[] backgrounds,int[] foregrounds,int[] destructive,int leading){
            density=host.density;slop=ViewConfiguration.get(host).getScaledTouchSlop();this.leading=leading;this.destructive=destructive;
            widths=new float[titles.length];
            panel=new ViewGroup(host){
                @Override protected void onLayout(boolean changed,int l,int t,int r,int b){layoutButtons(r-l,b-t);}
            };
            panel.setTag(DECOR);panel.setClipChildren(true);panel.setVisibility(View.GONE);
            for(int i=0;i<titles.length;i++){
                final int value=i<leading?i:16+i-leading;
                Button button=new Button(host);button.setText(titles[i]);button.setAllCaps(false);
                button.setTextColor(foregrounds[i]);button.setBackgroundColor(backgrounds[i]);
                button.setMinWidth(0);button.setMinimumWidth(0);button.setPadding(0,0,0,0);
                button.setOnClickListener(v->{NativeHost.emit(node.nodeId,46,value,"");settle(node,0);});
                widths[i]=Math.max(72,Math.min(160,titles[i].codePointCount(0,titles[i].length())*8+32))*density;
                panel.addView(button);
            }
        }
        float extent(boolean trailing){float total=0;for(int i=trailing?leading:0;i<(trailing?widths.length:leading);i++)total+=widths[i];return total;}
        void layoutButtons(int width,int height){
            boolean trailing=offset<0;float natural=Math.max(1,extent(trailing)),cursor=0;
            for(int i=0;i<panel.getChildCount();i++){
                View button=panel.getChildAt(i);boolean visible=trailing?i>=leading:i<leading;
                button.setVisibility(visible?View.VISIBLE:View.GONE);if(!visible)continue;
                int w=Math.round(widths[i]/natural*width);
                button.measure(View.MeasureSpec.makeMeasureSpec(w,View.MeasureSpec.EXACTLY),View.MeasureSpec.makeMeasureSpec(height,View.MeasureSpec.EXACTLY));
                button.layout(Math.round(cursor),0,Math.round(cursor)+w,height);cursor+=w;
            }
        }
        void apply(NodeView node,float value){
            offset=value;
            for(int i=0;i<node.getChildCount();i++){View child=node.getChildAt(i);if(child!=panel)child.setTranslationX(value);}
            if(value==0){panel.setVisibility(View.GONE);return;}
            if(panel.getParent()!=node){if(panel.getParent()!=null)((ViewGroup)panel.getParent()).removeView(panel);node.addView(panel);}
            panel.setVisibility(View.VISIBLE);panel.bringToFront();
            int width=node.getWidth(),height=node.getHeight(),strip=Math.round(Math.abs(value));
            int left=value<0?width-strip:0;
            panel.measure(View.MeasureSpec.makeMeasureSpec(strip,View.MeasureSpec.EXACTLY),View.MeasureSpec.makeMeasureSpec(height,View.MeasureSpec.EXACTLY));
            panel.layout(left,0,left+strip,height);
        }
        void settle(NodeView node,float target){
            android.animation.ValueAnimator animator=android.animation.ValueAnimator.ofFloat(offset,target);
            animator.setDuration(180);animator.addUpdateListener(a->apply(node,(float)a.getAnimatedValue()));animator.start();
        }
        void detach(NodeView node){apply(node,0);if(panel.getParent()!=null)((ViewGroup)panel.getParent()).removeView(panel);}
        boolean claimed(){return dragging||closing;}
        float clamp(float value,float width){
            float lead=extent(false),trail=extent(true);
            if(value>0){if(lead<=0)return 0;if(value>lead){float over=value-lead;return lead+over/(1+over/Math.max(1,width))*0.5f;}return value;}
            if(trail<=0)return 0;if(-value>trail){float over=-value-trail;return -(trail+over/(1+over/Math.max(1,width))*0.5f);}return value;
        }
        void feed(NodeView node,MotionEvent e){
            int action=e.getActionMasked();
            if(action==MotionEvent.ACTION_DOWN){
                if(velocity!=null)velocity.recycle();velocity=VelocityTracker.obtain();
                downX=e.getX();downY=e.getY();start=offset;dragging=false;closing=false;tracking=true;
                // A touch outside the revealed buttons closes an open row.
                if(offset!=0){boolean onPanel=offset<0?downX>=node.getWidth()+offset:downX<=offset;if(!onPanel){closing=true;settle(node,0);}}
            }
            if(velocity!=null)velocity.addMovement(e);
            if(!tracking)return;
            float dx=e.getX()-downX,dy=e.getY()-downY;
            switch(action){
                case MotionEvent.ACTION_MOVE:
                    if(!dragging&&!closing&&Math.abs(dx)>slop&&Math.abs(dx)>Math.abs(dy)&&(start!=0||(dx>0?extent(false):extent(true))>0)){
                        dragging=true;downX+=dx>0?slop:-slop;
                        if(node.getParent()!=null)node.getParent().requestDisallowInterceptTouchEvent(true);
                    }
                    if(dragging)apply(node,clamp(start+e.getX()-downX,node.getWidth()));
                    break;
                case MotionEvent.ACTION_UP:case MotionEvent.ACTION_CANCEL:
                    if(dragging){
                        velocity.computeCurrentVelocity(1000);
                        float v=action==MotionEvent.ACTION_UP?velocity.getXVelocity():0,width=node.getWidth();
                        float lead=extent(false),trail=extent(true),target=0;int invoke=-1;
                        if(offset>0&&lead>0){
                            if(leading>0&&destructive[0]!=0&&offset>width*0.6f)invoke=0;
                            else if((offset>lead/2||v>500*density)&&v>-500*density)target=lead;
                        }else if(offset<0&&trail>0){
                            if(leading<destructive.length&&destructive[leading]!=0&&-offset>width*0.6f)invoke=16;
                            else if((-offset>trail/2||v<-500*density)&&v<500*density)target=-trail;
                        }
                        if(action==MotionEvent.ACTION_CANCEL){target=0;invoke=-1;}
                        settle(node,target);
                        if(invoke>=0)NativeHost.emit(node.nodeId,46,invoke,"");
                    }
                    tracking=false;
                    if(velocity!=null){velocity.recycle();velocity=null;}
                    break;
            }
        }
    }

    private static final class NodeView extends ViewGroup {
        android.graphics.Matrix projection;
        android.graphics.Bitmap backgroundBitmap;int backgroundFit=1;
        int gradientKind;float[] gradientOffsets;int[] gradientColors;float gradientSx,gradientSy,gradientEx,gradientEy;
        float[] cornerRadii=new float[4],borderWidths=new float[4];int[] borderColors=new int[4],borderStyles=new int[4];
        int boxColor,borderColor,shadowColor;float boxRadius,borderWidth,shadowBlur,shadowX,shadowY;boolean clip=true;
        final int kind;final int nodeId;float x,y,w,h,paddingLeft,paddingTop,paddingRight,paddingBottom,minimum,maximum=1;View content;View platformChild;String mountedType="";PlatformViewFactory mountedFactory;NodeView document;
        NodeView navigationPage, predictiveFrom, predictiveTo;
        View[] navigationPages;
        int navigationKind, navigationEasing, predictiveDirection;
        float navigationSeconds, predictiveProgress;
        int navigationDepth;
        boolean navigationBusy, canPop, backIntercept;
        android.animation.Animator navigationAnimation;
        Gestures gestures;Refresher refresher;SwipeRow swipe;boolean childrenCancelled;
        boolean observing(){return gestures!=null||refresher!=null||swipe!=null;}
        boolean claimed(){return (gestures!=null&&gestures.claimed)||(refresher!=null&&refresher.claimed())||(swipe!=null&&swipe.claimed());}
        @Override public boolean dispatchTouchEvent(MotionEvent event) {
            if(navigationBusy)return true;
            if(!observing())return super.dispatchTouchEvent(event);
            int action=event.getActionMasked();
            if(action==MotionEvent.ACTION_DOWN)childrenCancelled=false;
            boolean before=claimed();
            if(swipe!=null)swipe.feed(this,event);
            if(refresher!=null)refresher.feed(this,event);
            if(gestures!=null)gestures.feed(this,event);
            if(childrenCancelled)return true;
            if(before||claimed()){
                // A recognizer won the stream: children see CANCEL exactly once.
                MotionEvent cancel=MotionEvent.obtain(event);cancel.setAction(MotionEvent.ACTION_CANCEL);
                super.dispatchTouchEvent(cancel);cancel.recycle();childrenCancelled=true;return true;
            }
            return super.dispatchTouchEvent(event)||action==MotionEvent.ACTION_DOWN;
        }
        @Override public boolean onTouchEvent(MotionEvent event) {
            if(!observing())return super.onTouchEvent(event);
            if(gestures!=null&&event.getActionMasked()==MotionEvent.ACTION_DOWN)gestures.selfTarget=true;
            return true;
        }
        @Override protected void onDetachedFromWindow() {
            NativeHost host = (NativeHost)getContext();
            if (predictiveFrom != null && navigationAnimation == null) host.finishPredictive(this, false);
            if (navigationAnimation != null) navigationAnimation.end();
            if (host.backNavigation == this) { host.backNavigation = null; host.updateBack(0, false); }
            super.onDetachedFromWindow();
        }
        String fontAxes="";
        A11y a11y;boolean mergedAway;
        String[] tabLabels; int[] tabIcons;
        // Picker: placeholder row offset, committed selection and Spinner mode.
        int pickerOffset, pickerSelected=-1, pickerStyle=-1;
        // DatePicker: mode, values in Unix milliseconds (minutes*60000 for time) and label.
        int dateMode;long dateValue,dateMin,dateMax;boolean dateHasMin,dateHasMax;String dateLabel="";
        // WebView: current JavaScript interface name ("" = none).
        String bridgeName="";WebMessageBridge bridge;
        boolean updating;int focusRevision;
        private android.graphics.Rect scrollClip;
        int scrollRevision=0,requestedScroll=0;
        boolean observeScroll=false,pendingScroll=false,touchObserved=false;
        float lastOffset=-1,lastViewport=-1;
        int lastScrollRevision=-1;
        void reportScroll(){
            if(content instanceof NativeCollection){((NativeCollection)content).report();return;}
            if(!observeScroll || pendingScroll || getHeight()==0)return;
            boolean horizontal=content instanceof NativeHorizontalScroll;
            float viewport=(horizontal?content.getWidth():content.getHeight())/getResources().getDisplayMetrics().density;
            float offset=(horizontal?content.getScrollX():content.getScrollY())/getResources().getDisplayMetrics().density;
            offset=Math.max(0,offset);
            if(offset==lastOffset && viewport==lastViewport && lastScrollRevision==scrollRevision)return;
            lastOffset=offset;lastViewport=viewport;lastScrollRevision=scrollRevision;
            emit(nodeId,10,offset,Integer.toUnsignedString(scrollRevision)+":"+Float.toString(viewport));
        }
        NodeView(NativeHost host,int id,int kind){this(host,id,kind,false);}
        NodeView(NativeHost host,int id,int kind,boolean virtualized){
            super(host);this.kind=kind;this.nodeId=id;setAddStatesFromChildren(kind==3);setClipChildren(kind==4);setClipToPadding(kind==4);
            switch(kind){
                case 14:{com.google.android.material.bottomnavigation.BottomNavigationView bar=newBottomNavigation(host);content=bar;
                    bar.setOnItemSelectedListener(item->{if(!updating && isEnabled())emit(id,3,item.getItemId()-1, "");return true;});break;}
                case 13:content=new android.widget.Toolbar(host);break;
                case 2:content=new TextView(host);break;
                case 3:content=new Button(host){@Override public void setPressed(boolean pressed){boolean changed=isPressed()!=pressed;super.setPressed(pressed);if(changed)emit(id,7,pressed?1:0,"");}};content.setOnClickListener(v->emitClick(id));break;
                case 4:{if(virtualized){content=new NativeCollection(host,this);break;}NativeScroll scroll=new NativeScroll(host);scroll.setNestedScrollingEnabled(true);scroll.setClipChildren(true);scroll.setClipToPadding(true);document=new NodeView(host,0,1);scroll.addView(document);content=scroll;break;}
                case 5:{EditText field=new EditText(host);content=field;field.setSingleLine(true);
                    field.addTextChangedListener(new android.text.TextWatcher(){
                        public void beforeTextChanged(CharSequence s,int start,int count,int after){}
                        public void onTextChanged(CharSequence s,int start,int before,int count){if(!updating){String value=s.toString();echoed(field,value);emit(id,2,0,value);}}
                        public void afterTextChanged(android.text.Editable text){}
                    });
                    field.setOnEditorActionListener((v,action,key)->{
                        boolean enter=key!=null && key.getKeyCode()==android.view.KeyEvent.KEYCODE_ENTER;
                        boolean multiline=(field.getInputType()&android.text.InputType.TYPE_TEXT_FLAG_MULTI_LINE)!=0;
                        if(action==android.view.inputmethod.EditorInfo.IME_NULL && (!enter || multiline))return false;
                        if(enter && key.getAction()!=android.view.KeyEvent.ACTION_DOWN)return true;
                        if(!updating)emit(id,9,0,field.getText().toString());
                        return true;
                    });
                    field.setOnFocusChangeListener((v,focused)->{if(!updating)emit(id,4,focused?1:0,"");});break;}
                case 12:{android.widget.RadioButton radio=new android.widget.RadioButton(host){@Override public void setPressed(boolean pressed){boolean changed=isPressed()!=pressed;super.setPressed(pressed);if(changed)emit(id,7,pressed?1:0,"");}};content=radio;radio.setOnClickListener(v->{if(!updating)emit(id,3,1,"");});break;}
                case 6:{android.widget.Switch toggle=new android.widget.Switch(host);content=toggle;toggle.setOnCheckedChangeListener((v,checked)->{if(!updating)emit(id,3,checked?1:0,"");});break;}
                case 7:{SeekBar slider=new SeekBar(host);content=slider;slider.setMax(10000);slider.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener(){
                    public void onProgressChanged(SeekBar bar,int progress,boolean user){if(user&&!updating)emit(id,3,minimum+(maximum-minimum)*progress/10000f,"");}
                    public void onStartTrackingTouch(SeekBar bar){} public void onStopTrackingTouch(SeekBar bar){}
                });break;}
                case 8:case 9:{ImageView image=new ImageView(host);image.setScaleType(ImageView.ScaleType.FIT_CENTER);content=image;break;}
                case 16:{FrameLayout slot=new FrameLayout(host);slot.setClipChildren(true);content=slot;break;}
                case 18:content=newSpinner(host,this,Spinner.MODE_DROPDOWN);pickerStyle=0;break;
                case 19:{Button field=new Button(host);field.setAllCaps(false);field.setOnClickListener(v->host.openDate(this));content=field;break;}
                case 20:content=newWebView(host,this);break;
            }
            if(content!=null){
                addView(content);
                if(kind==4 && !(content instanceof NativeCollection))host.observeScroll(this);
                if(kind==3 || kind==5 || kind==6 || kind==7 || kind==12 || kind==18 || kind==19){
                    content.setOnHoverListener((v,e)->{if(e.getAction()==android.view.MotionEvent.ACTION_HOVER_ENTER)emit(id,8,1,"");else if(e.getAction()==android.view.MotionEvent.ACTION_HOVER_EXIT)emit(id,8,0,"");return false;});
                    if(kind!=5)content.setOnFocusChangeListener((v,focused)->emit(id,4,focused?1:0,""));
                }
            }
        }
        @Override public void draw(android.graphics.Canvas canvas) {
            if(projection==null){super.draw(canvas);return;}
            int saved=canvas.save();
            canvas.translate(getWidth()/2f,getHeight()/2f);canvas.concat(projection);canvas.translate(-getWidth()/2f,-getHeight()/2f);
            super.draw(canvas);canvas.restoreToCount(saved);
        }
        private BoxDrawable box;
        // One geometry per view. Decoration changes clear it and bounds changes
        // replace it. Never retain paths from previous sizes or other views.
        private BoxShape boxShape;
        private boolean hasBorder;
        private BoxShape shape(int left,int top,int right,int bottom){
            if(boxShape!=null){
                android.graphics.RectF b=boxShape.bounds;
                if(b.left==left && b.top==top && b.right==right && b.bottom==bottom)return boxShape;
            }
            return boxShape=new BoxShape(this,new android.graphics.RectF(left,top,right,bottom));
        }
        @Override protected void dispatchDraw(android.graphics.Canvas canvas){
            if(!clip && !hasBorder){
                super.dispatchDraw(canvas);
                return;
            }
            BoxShape shape=shape(0,0,getWidth(),getHeight());
            int save=canvas.save();
            if(clip)canvas.clipPath(shape.outer);
            super.dispatchDraw(canvas);
            canvas.restoreToCount(save);
            if(hasBorder)drawBorders(canvas,this,shape);
        }
        public void mountPlatformView(int nodeId, String type) {
            if (kind != 16 || !(content instanceof FrameLayout slot) || type == null) return;
            if (type.equals(mountedType) && platformChild != null) {
                if (mountedFactory != null) mountedFactory.rebind(platformChild, nodeId);
                return;
            }
            detachPlatformView();
            mountedType = type;
            mountedFactory = platformViewFactories.get(type);
            if (mountedFactory == null) return;
            View child = mountedFactory.create(nodeId);
            if (child == null) return;
            platformChild = child;
            slot.addView(child, new FrameLayout.LayoutParams(-1, -1));
        }
        public void detachPlatformView() {
            if (platformChild != null && mountedFactory != null) mountedFactory.detach(platformChild, nodeId);
            if (content instanceof ViewGroup slot) slot.removeAllViews();
            platformChild = null;
            mountedType = "";
            mountedFactory = null;
        }
        NodeView childrenHost(){return document==null?this:document;}
        @Override protected ViewGroup.LayoutParams generateDefaultLayoutParams(){return new ViewGroup.LayoutParams(-2,-2);}
        @Override protected void onMeasure(int width,int height){
            int measuredW=MeasureSpec.getSize(width),measuredH=MeasureSpec.getSize(height);
            if(MeasureSpec.getMode(width)==MeasureSpec.UNSPECIFIED){for(int i=0;i<getChildCount();i++){View child=getChildAt(i);if(child instanceof NodeView){NodeView n=(NodeView)child;measuredW=Math.max(measuredW,Math.round(n.x+n.w));}}}
            if(MeasureSpec.getMode(height)==MeasureSpec.UNSPECIFIED){for(int i=0;i<getChildCount();i++){View child=getChildAt(i);if(child instanceof NodeView){NodeView n=(NodeView)child;measuredH=Math.max(measuredH,Math.round(n.y+n.h));}}}
            setMeasuredDimension(measuredW,measuredH);
            for(int i=0;i<getChildCount();i++){
                View v=getChildAt(i);int cw,ch;
                if(DECOR.equals(v.getTag()))continue;
                if(v==content){cw=Math.max(0,Math.round(measuredW-(kind==4?0:paddingLeft+paddingRight)));ch=Math.max(0,Math.round(measuredH-(kind==4?0:paddingTop+paddingBottom)));}
                else{NodeView n=(NodeView)v;cw=Math.max(0,Math.round(n.w));ch=Math.max(0,Math.round(n.h));}
                v.measure(MeasureSpec.makeMeasureSpec(cw,MeasureSpec.EXACTLY),MeasureSpec.makeMeasureSpec(ch,MeasureSpec.EXACTLY));
            }
        }
        @Override protected void onLayout(boolean changed,int l,int t,int r,int b){
            for(int i=0;i<getChildCount();i++){
                View v=getChildAt(i);int x,y;
                if(DECOR.equals(v.getTag()))continue;
                if(v==content){x=kind==4?0:Math.round(paddingLeft);y=kind==4?0:Math.round(paddingTop);}else{NodeView n=(NodeView)v;x=Math.round(n.x);y=Math.round(n.y);}
                v.layout(x,y,x+v.getMeasuredWidth(),y+v.getMeasuredHeight());
                if(kind==4 && v==content && !(content instanceof NativeCollection)){
                    // Ancestor layout nodes allow overflow. The scroll viewport
                    // still needs its own explicit clip, including during flings.
                    if(scrollClip==null)scrollClip=new android.graphics.Rect();
                    scrollClip.set(0,0,v.getMeasuredWidth(),v.getMeasuredHeight());
                    v.setClipBounds(scrollClip);
                    if(pendingScroll){
                        pendingScroll=false;
                        if(content instanceof NativeHorizontalScroll)content.scrollTo(requestedScroll,0);
                        else content.scrollTo(0,requestedScroll);
                    }
                    reportScroll();
                }
            }
        }
    }
}
