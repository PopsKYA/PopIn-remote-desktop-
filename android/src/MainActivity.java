package com.popskya.popin;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ActivityNotFoundException;
import android.content.ClipData;
import android.content.ContentValues;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.ActivityInfo;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageManager;
import android.database.Cursor;
import android.graphics.Color;
import android.graphics.Insets;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.net.http.SslError;
import android.os.Build;
import android.os.Bundle;
import android.os.ParcelFileDescriptor;
import android.os.PowerManager;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.text.InputType;
import android.util.Base64;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputMethodManager;
import android.webkit.CookieManager;
import android.webkit.JavascriptInterface;
import android.webkit.MimeTypeMap;
import android.webkit.RenderProcessGoneDetail;
import android.webkit.SslErrorHandler;
import android.webkit.ValueCallback;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.window.OnBackInvokedDispatcher;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.Collections;
import java.util.HashSet;
import java.util.Locale;
import java.util.Set;
import org.json.JSONArray;
import org.json.JSONObject;

/** PopIn for the admin's phone. It shows the PopIn page and adds what a browser cannot: the whole screen, staying awake while connected, and a Back button that asks first. */
public final class MainActivity extends Activity {
    private static final int PICK = 1;
    private static final int TEXT = 0xFFEAF1EE, DIM = 0xFF9DB3AC, ACCENT = 0xFFF2B84B, LINE = 0xFF58756D, FIELD = 0xFF0B1512, BAD = 0xFFFF8F7D;
    private FrameLayout root;
    private WebView web;
    private View cover;
    private SharedPreferences kept;
    private ValueCallback<Uri[]> picked;
    private boolean live, failed, testing;
    private volatile boolean typing;
    private volatile String chosen = "[]";
    private PowerManager.WakeLock awake;
    private static MainActivity shown;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        shown = this;
        testing = (getApplicationInfo().flags & ApplicationInfo.FLAG_DEBUGGABLE) != 0; // never in the version people install
        kept = getSharedPreferences("popin", MODE_PRIVATE);
        awake = getSystemService(PowerManager.class).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "PopIn:files");
        awake.setReferenceCounted(false);
        root = new FrameLayout(this);
        setContentView(root);
        getWindow().setDecorFitsSystemWindows(false);
        WindowManager.LayoutParams p = getWindow().getAttributes();
        p.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS;
        getWindow().setAttributes(p);
        // Keeps the page clear of the bars, the camera hole and the keyboard. The bars take no room while they are hidden.
        root.setOnApplyWindowInsetsListener((v, i) -> {
            Insets s = i.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
            v.setPadding(s.left, s.top, s.right, s.bottom);
            typing = i.isVisible(WindowInsets.Type.ime());
            return WindowInsets.CONSUMED;
        });
        if (Build.VERSION.SDK_INT >= 33) getOnBackInvokedDispatcher().registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT, this::back);
        String address = kept.getString("address", null);
        if (address == null) ask("", ""); else open(address);
    }
    @SuppressWarnings("deprecation") @Override public void onBackPressed() { back(); } // Android 12 and older

    /** The first screen: where the admin PC is. */
    private void ask(String typed, String problem) {
        LinearLayout page = page("PopIn", "Type the address from your admin PC. You only do this once.");
        EditText field = new EditText(this);
        field.setText(typed);
        field.setHint("https://my-pc.example.ts.net");
        field.setContentDescription("Address from your admin PC");
        field.setHintTextColor(DIM);
        field.setTextColor(TEXT);
        field.setSingleLine();
        field.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        field.setImeOptions(EditorInfo.IME_ACTION_GO);
        field.setBackground(box(FIELD, LINE));
        field.setPadding(px(14), px(12), px(14), px(12));
        TextView bad = words(problem, 15, BAD);
        bad.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        Button go = button("Continue");
        Runnable next = () -> {
            String address = clean(field.getText().toString(), testing);
            if (address == null) { bad.setText("That is not a PopIn address. It starts with https:// and is on the admin page, under Users."); return; }
            getSystemService(InputMethodManager.class).hideSoftInputFromWindow(field.getWindowToken(), 0);
            bad.setText("");
            go.setEnabled(false);
            go.setText("Checking...");
            new Thread(() -> {
                String wrong = check(address);
                runOnUiThread(() -> {
                    if (isDestroyed()) return;
                    if (wrong == null) { kept.edit().putString("address", address).apply(); open(address); return; }
                    bad.setText(wrong);
                    go.setEnabled(true);
                    go.setText("Continue");
                });
            }).start();
        };
        go.setOnClickListener(v -> next.run());
        field.setOnEditorActionListener((v, action, e) -> { if (go.isEnabled()) next.run(); return true; });
        page.addView(field, wide(18));
        page.addView(go, wide(14));
        page.addView(bad, wide(12));
        cover(page);
    }

    /** Tidies an address, or null when it cannot be one. Only https, because everything typed here is private. */
    static String clean(String s, boolean plainToo) {
        s = s.trim();
        if (!s.contains("://")) s = "https://" + s;
        Uri u = Uri.parse(s);
        String scheme = u.getScheme() == null ? "" : u.getScheme().toLowerCase(Locale.ROOT), host = u.getHost(), path = u.getPath();
        if (!scheme.equals("https") && !(plainToo && scheme.equals("http"))) return null;
        if (host == null || !host.matches("[A-Za-z0-9-]+(\\.[A-Za-z0-9-]+)*") || u.getUserInfo() != null || (path != null && !path.isEmpty() && !path.equals("/")) || u.getPort() == 0 || u.getPort() > 65535) return null;
        return scheme + "://" + host.toLowerCase(Locale.ROOT) + (u.getPort() < 0 ? "" : ":" + u.getPort());
    }
    /** Null when PopIn answers there. Only then is the address kept, so no other page is ever opened in here. */
    private static String check(String address) {
        try {
            HttpURLConnection c = (HttpURLConnection) new URL(address + "/").openConnection();
            c.setConnectTimeout(12000);
            c.setReadTimeout(12000);
            c.setInstanceFollowRedirects(false);
            try {
                if (c.getResponseCode() == 200) try (InputStream in = c.getInputStream()) {
                    byte[] b = new byte[16384];
                    int n = 0, r;
                    while (n < b.length && (r = in.read(b, n, b.length - n)) > 0) n += r;
                    if (new String(b, 0, n, StandardCharsets.UTF_8).contains("<title>PopIn</title>")) return null;
                }
            } finally { c.disconnect(); }
            return "PopIn did not answer there. Check the address, and that PopIn is on at your admin PC.";
        } catch (Exception e) { return "Cannot reach that address. Check it, your internet, and that your admin PC is on."; }
    }

    private void open(String address) {
        if (web != null) root.removeView(web);
        if (web != null) web.destroy();
        failed = false;
        Uri home = Uri.parse(address);
        web = new WebView(this);
        web.setBackgroundColor(Color.TRANSPARENT);
        web.setRendererPriorityPolicy(WebView.RENDERER_PRIORITY_IMPORTANT, false); // also while another app is in front
        WebSettings s = web.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setAllowFileAccess(false);
        s.setAllowContentAccess(false);
        s.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        s.setTextZoom(100); // the page has its own sizes, and a pinch zooms the PC's screen
        s.setUserAgentString(s.getUserAgentString() + " PopInApp");
        WebView.setWebContentsDebuggingEnabled(testing);
        web.addJavascriptInterface(new Bridge(), "PopInApp");
        web.setWebViewClient(new WebViewClient() {
            @Override public boolean shouldOverrideUrlLoading(WebView v, WebResourceRequest r) {
                Uri u = r.getUrl();
                if (home.getScheme().equals(u.getScheme()) && home.getAuthority().equals(u.getAuthority())) return false;
                // Anything else, such as the link for the authenticator app, opens outside, and only when it was tapped.
                if (r.isForMainFrame() && r.hasGesture() && ("otpauth".equals(u.getScheme()) || "https".equals(u.getScheme()))) try { startActivity(new Intent(Intent.ACTION_VIEW, u)); } catch (ActivityNotFoundException e) { say("No app on this phone can open that."); }
                return true;
            }
            @Override public void onReceivedError(WebView v, WebResourceRequest r, WebResourceError e) { if (r.isForMainFrame()) lost(address); }
            @Override public void onReceivedHttpError(WebView v, WebResourceRequest r, WebResourceResponse a) { if (r.isForMainFrame()) lost(address); }
            @Override public void onReceivedSslError(WebView v, SslErrorHandler h, SslError e) { h.cancel(); lost(address); }
            @Override public void onPageFinished(WebView v, String url) { if (!failed) uncover(); }
            @Override public boolean onRenderProcessGone(WebView v, RenderProcessGoneDetail d) { open(address); return true; } // Android took its memory back: the page gets back to the PC by itself, or says that nothing is on
        });
        web.setWebChromeClient(new WebChromeClient() {
            @Override public boolean onShowFileChooser(WebView v, ValueCallback<Uri[]> into, FileChooserParams f) {
                if (picked != null) picked.onReceiveValue(null);
                picked = into;
                try { startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true), PICK); }
                catch (ActivityNotFoundException e) { picked = null; into.onReceiveValue(null); say("This phone has no app to choose files with."); }
                return true;
            }
        });
        root.addView(web, 0, new FrameLayout.LayoutParams(-1, -1));
        LinearLayout wait = page("PopIn", "Connecting to your admin PC...");
        cover(wait);
        web.loadUrl(address + "/");
    }
    private void lost(String address) {
        failed = true;
        live(false);
        LinearLayout page = page("Cannot reach PopIn", "Check that your phone has internet, that your admin PC is on, and that PopIn and Tailscale are on there.");
        Button again = button("Try again"), change = button("Change the address");
        again.setOnClickListener(v -> open(address));
        change.setOnClickListener(v -> ask(address, ""));
        change.setBackground(box(0xFF172A26, LINE));
        change.setTextColor(TEXT);
        page.addView(again, wide(18));
        page.addView(change, wide(10));
        cover(page);
    }

    @Override protected void onActivityResult(int what, int result, Intent data) {
        if (what != PICK || picked == null) return;
        Uri[] files = null;
        if (result == RESULT_OK && data != null) {
            ClipData many = data.getClipData();
            if (many != null) { files = new Uri[many.getItemCount()]; for (int i = 0; i < files.length; i++) files[i] = many.getItemAt(i).getUri(); }
            else if (data.getData() != null) files = new Uri[] { data.getData() };
        }
        chosen = describe(files);
        picked.onReceiveValue(files);
        picked = null;
    }
    /** How the page can find each chosen file again through the app, in the same order. Then sending can start again by itself after Android closed the page. A file of unknown size gets nothing, and is only sent the plain way. */
    private String describe(Uri[] files) {
        JSONArray list = new JSONArray();
        Set<String> all = new HashSet<>(kept.getStringSet("files", Collections.<String>emptySet()));
        if (files != null) for (Uri u : files) {
            JSONObject o = new JSONObject();
            try (Cursor c = getContentResolver().query(u, new String[] { OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE }, null, null, null)) {
                if (c != null && c.moveToFirst() && !c.isNull(0) && !c.isNull(1)) { o.put("key", u.toString()).put("name", c.getString(0)).put("size", c.getLong(1)); all.add(u.toString()); }
            } catch (Exception e) { o = new JSONObject(); }
            list.put(o);
        }
        kept.edit().putStringSet("files", all).apply();
        return list.toString();
    }
    @Override protected void onPause() { super.onPause(); CookieManager.getInstance().flush(); }
    @Override protected void onDestroy() { if (awake.isHeld()) awake.release(); if (shown == this) { shown = null; stopService(new Intent(this, StayOn.class)); } if (web != null) { root.removeView(web); web.destroy(); web = null; } super.onDestroy(); }

    /** Closes a window on the page first. While connected it asks, so a stray swipe never cuts you off. */
    private void back() {
        if (web == null || cover != null) { moveTaskToBack(true); return; }
        web.evaluateJavascript("(d => d ? (d.close(), 1) : 0)(document.querySelector('dialog[open]'))", closed -> {
            if ("1".equals(closed)) return;
            if (!live) { moveTaskToBack(true); return; }
            new AlertDialog.Builder(this).setMessage("Disconnect from this PC?").setNegativeButton("Stay connected", null)
                .setPositiveButton("Disconnect", (d, w) -> disconnect()).show();
        });
    }
    /** Tells the page to end the session. Also used by the notification. */
    static void disconnect() { if (shown != null && shown.web != null) shown.web.evaluateJavascript("document.dispatchEvent(new Event('popin-leave'))", null); }
    /** The whole screen, awake and free to turn while a PC is on it, and connected while another app is in front. */
    private void live(boolean on) {
        if (!on && awake.isHeld()) awake.release();
        if (live == on) return;
        live = on;
        WindowInsetsController bars = getWindow().getInsetsController();
        if (on) getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON); else getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        setRequestedOrientation(on ? ActivityInfo.SCREEN_ORIENTATION_SENSOR : ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED);
        Intent stay = new Intent(this, StayOn.class);
        if (on) {
            if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission("android.permission.POST_NOTIFICATIONS") != PackageManager.PERMISSION_GRANTED && !kept.getBoolean("asked", false)) {
                kept.edit().putBoolean("asked", true).apply(); // once; without it everything works, only the notification is not shown
                requestPermissions(new String[] { "android.permission.POST_NOTIFICATIONS" }, 2);
            }
            try { startService(stay); } catch (IllegalStateException e) { /* the app is not in front: the page gets back by itself after a drop */ }
        } else stopService(stay);
        if (bars == null) return;
        bars.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
        if (on) bars.hide(WindowInsets.Type.systemBars()); else bars.show(WindowInsets.Type.systemBars());
    }

    /** All the page can ask of the app. Only PopIn's own page is ever opened in here. */
    private final class Bridge {
        private Uri file;
        private OutputStream out;
        private String reading;
        private FileInputStream from;
        private long at;
        @JavascriptInterface public void live(boolean on) { runOnUiThread(() -> { if (!on) kept.edit().remove("files").apply(); MainActivity.this.live(on); }); }
        /** Keeps the phone awake while a file is moving, also with the screen off. The page says so again and again; when it stops, this lets go by itself. */
        @JavascriptInterface public void busy(boolean on) { runOnUiThread(() -> { if (on) awake.acquire(3 * 60 * 1000L); else if (awake.isHeld()) awake.release(); }); }
        @JavascriptInterface public String chosen() { return chosen; }
        /** A piece of a file that was chosen during this session, or null. Only those: the page cannot ask for anything else on the phone. */
        @JavascriptInterface public synchronized String read(String key, double start, int length) {
            if (key == null || length <= 0 || length > 1 << 20 || !kept.getStringSet("files", Collections.<String>emptySet()).contains(key)) return null;
            try {
                if (!key.equals(reading) || at != (long) start) {
                    shut();
                    ParcelFileDescriptor f = getContentResolver().openFileDescriptor(Uri.parse(key), "r");
                    if (f == null) return null;
                    from = new ParcelFileDescriptor.AutoCloseInputStream(f);
                    reading = key;
                    for (at = 0; at < (long) start; ) { long n = from.skip((long) start - at); if (n <= 0) throw new IOException("short file"); at += n; }
                }
                byte[] b = new byte[length];
                int got = 0, n;
                while (got < length && (n = from.read(b, got, length - got)) > 0) got += n;
                at += got;
                return Base64.encodeToString(b, 0, got, Base64.NO_WRAP);
            } catch (Exception e) { shut(); return null; }
        }
        private void shut() { if (from != null) try { from.close(); } catch (IOException e) { /* nothing was written */ } from = null; reading = null; }
        @JavascriptInterface public boolean typing() { return typing; }
        /** Saves a file from the PC in this phone's Downloads, a piece at a time. False when that did not work; what was written is then removed. */
        @JavascriptInterface public synchronized boolean open(String name) {
            drop();
            name = name.replaceAll(".*[/\\\\]", "");
            String type = MimeTypeMap.getSingleton().getMimeTypeFromExtension(name.substring(name.lastIndexOf('.') + 1).toLowerCase(Locale.ROOT));
            ContentValues v = new ContentValues();
            v.put(MediaStore.MediaColumns.DISPLAY_NAME, name.isEmpty() ? "file" : name);
            v.put(MediaStore.MediaColumns.MIME_TYPE, type == null ? "application/octet-stream" : type);
            v.put(MediaStore.MediaColumns.IS_PENDING, 1);
            try { file = getContentResolver().insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, v); out = file == null ? null : getContentResolver().openOutputStream(file); } catch (Exception e) { out = null; }
            if (out == null) drop();
            return out != null;
        }
        @JavascriptInterface public synchronized boolean write(String piece) {
            if (out == null) return false;
            try { out.write(Base64.decode(piece, Base64.DEFAULT)); return true; } catch (Exception e) { drop(); return false; }
        }
        @JavascriptInterface public synchronized boolean close() {
            if (out == null) return false;
            try {
                out.close();
                ContentValues v = new ContentValues();
                v.put(MediaStore.MediaColumns.IS_PENDING, 0);
                getContentResolver().update(file, v, null, null);
                out = null;
                file = null;
                return true;
            } catch (Exception e) { drop(); return false; }
        }
        private void drop() {
            if (out != null) try { out.close(); } catch (Exception e) { /* it is removed next */ }
            if (file != null) try { getContentResolver().delete(file, null, null); } catch (Exception e) { /* Android clears unfinished ones itself */ }
            out = null;
            file = null;
        }
    }

    private void cover(View v) {
        uncover();
        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setBackgroundColor(getColor(R.color.back));
        scroll.addView(v);
        root.addView(cover = scroll, new FrameLayout.LayoutParams(-1, -1));
    }
    private void uncover() { if (cover != null) root.removeView(cover); cover = null; }
    private LinearLayout page(String title, String text) {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setGravity(Gravity.CENTER_VERTICAL);
        l.setPadding(px(24), px(24), px(24), px(24));
        TextView big = words(title, 28, TEXT);
        big.setTypeface(null, android.graphics.Typeface.BOLD);
        if (Build.VERSION.SDK_INT >= 28) big.setAccessibilityHeading(true);
        l.addView(big);
        l.addView(words(text, 16, DIM), wide(8));
        return l;
    }
    private TextView words(String s, int size, int color) { TextView t = new TextView(this); t.setText(s); t.setTextSize(size); t.setTextColor(color); return t; }
    private Button button(String s) { Button b = new Button(this); b.setText(s); b.setAllCaps(false); b.setTextSize(17); b.setTextColor(0xFF221703); b.setBackground(box(ACCENT, ACCENT)); b.setMinHeight(px(50)); return b; }
    private GradientDrawable box(int fill, int line) { GradientDrawable g = new GradientDrawable(); g.setColor(fill); g.setStroke(px(1), line); g.setCornerRadius(px(8)); return g; }
    private LinearLayout.LayoutParams wide(int above) { LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(-1, -2); p.topMargin = px(above); return p; }
    private int px(int n) { return Math.round(n * getResources().getDisplayMetrics().density); }
    private void say(String s) { new AlertDialog.Builder(this).setMessage(s).setPositiveButton("OK", null).show(); }
}
