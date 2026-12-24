package com.knossosnet.knossosnet;

import android.content.Intent;
import android.graphics.Insets;
import android.os.Build;
import android.os.Bundle;
import android.view.DisplayCutout;
import android.view.KeyEvent;
import android.view.View;
import android.view.Window;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.widget.FrameLayout;

import com.knossosnet.knossosnet.overlay.HudStyle;
import com.knossosnet.knossosnet.overlay.NativeBridge;
import com.knossosnet.knossosnet.overlay.TouchInputState;
import com.knossosnet.knossosnet.overlay.TouchLayout;
import com.knossosnet.knossosnet.overlay.TouchOverlay;
import com.knossosnet.knossosnet.tts.TTSManager;

import java.io.File;
import java.lang.ref.WeakReference;
import java.util.ArrayList;
import java.util.List;

public class GameActivity extends org.libsdl.app.SDLActivity {

    private static String _workingFolder = "";
    private static WeakReference<View> _overlayRef = null;
    private static WeakReference<GameActivity> _activityRef = null;
    private static Boolean _pendingVisibility = null;
    private static Boolean _forceOverlayOn = false;

    private static final int[] ESCAPE = {NativeBridge.CODE_ESC};
    private final TouchInputState touchInput = new TouchInputState(NativeBridge::onButton);
    private TouchOverlay touchOverlay;

    /* FSO API */

    public static String getWorkingFolder() {
        return _workingFolder;
    }

    public static void setOverlayOpacity(float opacity) {
        HudStyle.setBackgroundOpacity(opacity);
        GameActivity activity = _activityRef != null ? _activityRef.get() : null;
        View overlay = _overlayRef != null ? _overlayRef.get() : null;
        if (activity != null && overlay != null) {
            overlay.post(activity::refreshHudAppearance);
        }
    }

    public static void enableOverlay() {
        if (_forceOverlayOn) return;
        View overlay = _overlayRef != null ? _overlayRef.get() : null;
        if (overlay != null) {
            overlay.post(() -> overlay.setVisibility(View.VISIBLE));
        } else {
            _pendingVisibility = true;
        }
    }

    public static void disableOverlay() {
        if (_forceOverlayOn) return;
        View overlay = _overlayRef != null ? _overlayRef.get() : null;
        if (overlay != null) {
            GameActivity activity = _activityRef != null ? _activityRef.get() : null;
            overlay.post(() -> {
                if (activity != null) activity.releaseOverlayInputs();
                overlay.setVisibility(View.GONE);
            });
        } else {
            _pendingVisibility = false;
        }
    }

    // TTS wrappers ----------------------------------------------------------
    public static boolean tts_speak(String text) { return TTSManager.speak(text); }
    public static boolean tts_stop() { return TTSManager.stop(); }
    public static boolean tts_pause() { return TTSManager.pause(); }
    public static boolean tts_resume() { return TTSManager.resume(); }
    public static boolean tts_isSpeaking() { return TTSManager.isSpeaking(); }
    public static void tts_shutdown() { TTSManager.shutdown(); }
    public static void tts_setRate(float rate) { TTSManager.setRate(rate); }
    public static void tts_setLanguageTag(String tag) { TTSManager.setLanguageTag(tag); }
    public static String[] tts_getAvailableLanguageTags() {
        return TTSManager.getAvailableLanguageTags();
    }
    // ----------------------------------------------------------------------

    @Override
    protected String[] getArguments() {
        Intent intent = getIntent();
        VulkanDriverLoader.prepare(this, intent, new File(getFilesDir(), "natives/libSDL3.so"));
        ArrayList<String> args = intent != null
                ? intent.getStringArrayListExtra("fsoArgs")
                : null;

        if (args == null || args.isEmpty()) {
            return new String[0];
        }
        return args.toArray(new String[0]);
    }

    @Override
    protected String[] getLibraries() {
        return new String[] { };
    }

    @Override
    protected String getMainSharedObject() {
        String path = getIntent().getStringExtra("engineLibName");
        return path == null || path.isEmpty() ? null : path;
    }

    @Override
    protected String getMainFunction() {
        return "android_main";
    }

    protected boolean usesTouchOverlay() {
        return true;
    }

    private void hideSystemUI() {
        Window window = getWindow();
        View decorView = window.getDecorView();

        if (Build.VERSION.SDK_INT >= 30) {
            window.setDecorFitsSystemWindows(false);
            WindowInsetsController controller = window.getInsetsController();
            if (controller != null) {
                controller.hide(WindowInsets.Type.systemBars());
                controller.setSystemBarsBehavior(
                        WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
            }
        } else {
            decorView.setSystemUiVisibility(
                    View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                            | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                            | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                            | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                            | View.SYSTEM_UI_FLAG_FULLSCREEN
                            | View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY);
        }
    }

    @Override
    public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (hasFocus) hideSystemUI();
    }

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        // Load .so files from internal private storage in order (FSO last).
        File dir = new File(getFilesDir(), "natives/");
        List<File> loadList = orderForLoad(dir);

        List<File> failed = new ArrayList<>();
        for (File so : loadList) {
            if (!tryLoad(so)) failed.add(so);
        }

        if (!failed.isEmpty()) {
            List<File> still = new ArrayList<>();
            for (File so : failed) {
                if (!tryLoad(so)) still.add(so);
            }
            for (File so : still) {
                System.err.println("STILL failing: " + so.getName());
            }
        }

        try {
            getWindow().setSustainedPerformanceMode(true);
            getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        } catch (Throwable ignored) {
        }

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            getWindow().getAttributes().layoutInDisplayCutoutMode =
                    WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES;
        }

        hideSystemUI();
        TTSManager.init(this);

        Intent intent = getIntent();
        if (intent != null) {
            _workingFolder = intent.getStringExtra("workingFolder");
            _forceOverlayOn = intent.getBooleanExtra("forceTouchOverlay", false);
        }

        super.onCreate(savedInstanceState);

        if (usesTouchOverlay()) {
            _activityRef = new WeakReference<>(this);
            if (_forceOverlayOn) HudStyle.ensureVisible();

            // SDL's content view is created by super.onCreate().
            getWindow().getDecorView().post(this::setupTouchOverlay);
        }
    }

    private static final String[] PREFERRED_ORDER = new String[] {
            "libSDL3.so",
            "libshaderc_shared.so",
            "libopenal.so",
            "libavutil.so",
            "libswresample.so",
            "libswscale.so",
            "libavcodec.so",
            "libavformat.so",
            "libavfilter.so"
    };

    private static List<File> orderForLoad(File dir) {
        ArrayList<File> ordered = new ArrayList<>();
        if (dir == null || !dir.isDirectory()) return ordered;

        for (String name : PREFERRED_ORDER) {
            File file = new File(dir, name);
            if (file.isFile()) ordered.add(file);
        }

        File[] files = dir.listFiles((directory, name) ->
                name != null && name.endsWith(".so"));
        if (files != null) {
            for (File file : files) {
                if (!containsName(ordered, file.getName()) && !isEngineName(file.getName())) {
                    ordered.add(file);
                }
            }
        }
        return ordered;
    }

    private boolean tryLoad(File so) {
        try {
            String name = so.getName();
            if (name.equals("libSDL2.so")) return true;
            if (so.isFile()) {
                System.load(so.getAbsolutePath());
                return true;
            }
        } catch (UnsatisfiedLinkError error) {
            error.printStackTrace();
        }
        return false;
    }

    private static boolean containsName(List<File> list, String name) {
        for (File file : list) {
            if (file.getName().equals(name)) return true;
        }
        return false;
    }

    private static boolean isEngineName(String name) {
        return name != null && (name.startsWith("libfso") || name.contains("libfs2"));
    }

    @Override
    public boolean dispatchKeyEvent(KeyEvent event) {
        int keyCode = event.getKeyCode();
        if (keyCode == KeyEvent.KEYCODE_ESCAPE || keyCode == KeyEvent.KEYCODE_BACK) {
            switch (event.getAction()) {
                case KeyEvent.ACTION_DOWN:
                    if (event.getRepeatCount() == 0) {
                        touchInput.press(ESCAPE);
                    }
                    return true;
                case KeyEvent.ACTION_UP:
                    touchInput.release(ESCAPE);
                    return true;
            }
            return true;
        }
        return super.dispatchKeyEvent(event);
    }

    @Override
    protected void onPause() {
        releaseOverlayInputs();
        TTSManager.stop();
        super.onPause();
    }

    @Override
    protected void onResume() {
        super.onResume();
        hideSystemUI();
    }

    @Override
    protected void onDestroy() {
        releaseOverlayInputs();
        _workingFolder = "";
        _overlayRef = null;
        _activityRef = null;
        _pendingVisibility = null;
        TTSManager.shutdown();
        super.onDestroy();
        try {
            if (isChangingConfigurations()) return;
            // Kill the isolated game process if it is still running.
            // Note: this may break pilot files.
            String process = android.app.Application.getProcessName();
            if (process != null && (process.endsWith(":game") || process.endsWith(":gamevr"))) {
                android.os.Process.killProcess(android.os.Process.myPid());
            }
        } catch (Throwable ignored) {
        }
    }

    private void toggleSdlKeyboard(View overlayRoot) {
        boolean imeVisible = false;

        if (Build.VERSION.SDK_INT >= 30) {
            WindowInsets insets = overlayRoot.getRootWindowInsets();
            if (insets != null) {
                imeVisible = insets.isVisible(WindowInsets.Type.ime());
            }
        }

        NativeBridge.setTextInputEnabled(!imeVisible);
    }

    private void releaseOverlayInputs() {
        if (touchOverlay != null) touchOverlay.releaseInputs();
        else touchInput.releaseAll();
    }

    private void refreshHudAppearance() {
        if (touchOverlay != null) touchOverlay.refreshAppearance();
    }

    private void updateOverlayInsets(View overlay, WindowInsets insets) {
        int top = 0;
        int left = 0;
        int right = 0;
        int bottom = 0;

        if (Build.VERSION.SDK_INT >= 29) {
            Insets gestures = insets.getSystemGestureInsets();
            left = Math.max(left, gestures.left);
            right = Math.max(right, gestures.right);
            bottom = Math.max(bottom, gestures.bottom);
        } else {
            left = Math.max(left, insets.getSystemWindowInsetLeft());
            right = Math.max(right, insets.getSystemWindowInsetRight());
            bottom = Math.max(bottom, insets.getSystemWindowInsetBottom());
        }

        if (Build.VERSION.SDK_INT >= 28) {
            DisplayCutout cutout = insets.getDisplayCutout();
            if (cutout != null) {
                top = cutout.getSafeInsetTop();
                left = Math.max(left, cutout.getSafeInsetLeft());
                right = Math.max(right, cutout.getSafeInsetRight());
                bottom = Math.max(bottom, cutout.getSafeInsetBottom());
            }
        }

        if (overlay.getPaddingTop() != top || overlay.getPaddingLeft() != left
                || overlay.getPaddingRight() != right
                || overlay.getPaddingBottom() != bottom) {
            overlay.setPadding(left, top, right, bottom);
        }
    }

    private void setupTouchOverlay() {
        if (isFinishing() || isDestroyed()) return;
        Intent intent = getIntent();
        TouchLayout layout = TouchLayout.load(this, intent == null ? null : intent.getStringExtra("touchLayout"));
        touchOverlay = new TouchOverlay(this, layout, touchInput, () -> toggleSdlKeyboard(touchOverlay));
        touchOverlay.setOnApplyWindowInsetsListener((view, insets) -> {
            updateOverlayInsets(view, insets);
            return insets;
        });
        addContentView(touchOverlay, new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT));
        touchOverlay.requestApplyInsets();
        touchOverlay.bringToFront();
        touchOverlay.setElevation(10000f);
        hideSystemUI();

        _overlayRef = new WeakReference<>(touchOverlay);
        touchOverlay.setVisibility(_forceOverlayOn || Boolean.TRUE.equals(_pendingVisibility)
                ? View.VISIBLE : View.GONE);
        _pendingVisibility = null;
    }
}
