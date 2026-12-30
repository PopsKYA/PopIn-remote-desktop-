using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

// Shared by the admin PC's window, the user PC's tray icon and the Online Access tool.

/// <summary>Not connected, something is wrong, or connected. Each has its own icon.</summary>
enum Light { Off, Bad, On }

static class Ui {
    /// <summary>The screen's scaling: 96 is 100%. Tests set it to see other sizes.</summary>
    public static float Dpi;
    static Ui() { using (var g = Graphics.FromHwnd(IntPtr.Zero)) Dpi = g.DpiX; }
    public static int Px(int n) { return (int)Math.Round(n * Dpi / 96); }
    public static Font Font(float points, bool strong = false) { return new Font(strong ? "Segoe UI Semibold" : "Segoe UI", points * Dpi / 72, GraphicsUnit.Pixel); }
    public static readonly Color Text = Color.FromArgb(24, 32, 30), Quiet = Color.FromArgb(70, 80, 78), Bad = Color.FromArgb(176, 42, 24), Note = Color.FromArgb(255, 241, 214);
    /// <summary>Names come from other PCs, so keep them to one line of a sensible length.</summary>
    public static string Line(string s, int max) { s = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim(); return s.Length > max ? s.Substring(0, max - 3) + "..." : s; }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int PrivateExtractIcons(string file, int index, int w, int h, IntPtr[] icons, int[] ids, int n, int flags);
    [DllImport("user32")] static extern bool DestroyIcon(IntPtr i);
    /// <summary>The house at one size: plugged in and smiling (this program's own icon), grey and unplugged, or bright red when something is wrong.</summary>
    public static Icon Picture(int size, Light light = Light.On, bool white = false) {
        if (light != Light.On || white) using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream((light == Light.Off ? "off" : light == Light.Bad ? "bad" : "on") + (white ? "-white.ico" : ".ico"))) if (s != null) return new Icon(s, size, size);
        var h = new IntPtr[1]; PrivateExtractIcons(Application.ExecutablePath, 0, size, size, h, new int[1], 1, 0);
        if (h[0] == IntPtr.Zero) return (Icon)SystemIcons.Application.Clone();
        try { using (var i = Icon.FromHandle(h[0])) return (Icon)i.Clone(); } finally { DestroyIcon(h[0]); }
    }
}

/// <summary>The icon by the clock: a white square on a dark taskbar and a black one on a light taskbar, so it stands out on both. Changes by itself when Windows does. Its pictures are made once and kept.</summary>
sealed class TrayIcon : IDisposable {
    readonly NotifyIcon icon = new NotifyIcon(); readonly Dictionary<Light, Icon> black = new Dictionary<Light, Icon>(), white = new Dictionary<Light, Icon>(); readonly System.Windows.Forms.Timer look = new System.Windows.Forms.Timer { Interval = 2000 }; Light now; bool dark;
    // Windows' own setting for the taskbar, which can differ from the one for apps. Missing on older Windows 10, where the taskbar is dark. Tests replace it.
    public static Func<bool> IsDark = () => { try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")) { var v = k == null ? null : k.GetValue("SystemUsesLightTheme"); return !(v is int) || (int)v == 0; } } catch (Exception) { return true; } };
    public TrayIcon(Action open, ContextMenuStrip menu) {
        foreach (Light l in Enum.GetValues(typeof(Light))) { black[l] = Ui.Picture(SystemInformation.SmallIconSize.Width, l); white[l] = Ui.Picture(SystemInformation.SmallIconSize.Width, l, true); }
        dark = IsDark(); look.Tick += (s, e) => { var d = IsDark(); if (d != dark) { dark = d; Draw(); } }; look.Start();
        icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) open(); }; icon.ContextMenuStrip = menu;
    }
    /// <summary>Windows allows 63 characters.</summary>
    public void Show(Light light, string tip) { now = light; Draw(); icon.Text = Ui.Line(tip, 63); icon.Visible = true; }
    void Draw() { icon.Icon = Current; }
    public Icon Current { get { return (dark ? white : black)[now]; } }
    public void Dispose() { look.Dispose(); icon.Visible = false; icon.Dispose(); foreach (var p in black.Values.Concat(white.Values)) p.Dispose(); }
}

/// <summary>A small window: the house with one big line, then a few plain facts. Closing it only hides it.</summary>
class StatusWindow : Form {
    sealed class Dot : Panel {
        readonly Dictionary<Light, Bitmap> pictures = new Dictionary<Light, Bitmap>(); Light light; public Light Light { get { return light; } set { if (light != value) { light = value; Invalidate(); } } }
        protected override void OnPaint(PaintEventArgs e) { Bitmap b; if (!pictures.TryGetValue(light, out b)) using (var i = Ui.Picture(Width, light)) pictures[light] = b = i.ToBitmap(); e.Graphics.DrawImage(b, 0, 0, Width, Height); }
        protected override void Dispose(bool d) { if (d) foreach (var b in pictures.Values) b.Dispose(); base.Dispose(d); }
    }
    protected const int Wide = 430; const int Names = 120;
    readonly TableLayoutPanel grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(Ui.Px(22), Ui.Px(18), Ui.Px(22), Ui.Px(18)) };
    readonly Dot dot = new Dot { Size = new Size(Ui.Px(40), Ui.Px(40)), Anchor = AnchorStyles.None, Margin = new Padding(Ui.Px(3), Ui.Px(5), Ui.Px(8), 0) };
    readonly Label title = Text_(Wide - 60), detail = Text_(Wide); readonly Font big = Ui.Font(17, true), strong = Ui.Font(10, true);

    protected StatusWindow(string name) {
        Text = name; Font = Ui.Font(10); AutoScaleMode = AutoScaleMode.None; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; BackColor = Color.White; ForeColor = Ui.Text;
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen; Icon = Ui.Picture(SystemInformation.IconSize.Width);
        var head = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
        title.Font = big; detail.ForeColor = Ui.Quiet; detail.Margin = new Padding(Ui.Px(3), Ui.Px(4), Ui.Px(3), Ui.Px(10));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.Px(Names))); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.Px(Wide + 6 - Names))); // the same width whatever it says
        head.Controls.Add(dot); head.Controls.Add(title); Controls.Add(grid); Across(head); Across(detail);
        Across(new Panel { Size = new Size(Ui.Px(Wide), 1), BackColor = Color.FromArgb(222, 226, 225), Margin = new Padding(Ui.Px(3), 0, Ui.Px(3), Ui.Px(6)) });
    }
    /// <summary>A line of text that wraps, and shows an &amp; in a name as it is.</summary>
    protected static Label Text_(int width) { return new Label { AutoSize = true, UseMnemonic = false, MaximumSize = new Size(Ui.Px(width), 0), Margin = new Padding(Ui.Px(3), Ui.Px(4), Ui.Px(3), Ui.Px(4)) }; }
    protected void Across(System.Windows.Forms.Control c) { grid.Controls.Add(c); grid.SetColumnSpan(c, 2); }
    /// <summary>One fact, with its name on the left. Empty text hides the whole line.</summary>
    protected Label Fact(string name) {
        var n = Text_(Names); n.Text = name; n.Font = strong; var v = Text_(Wide - Names - 6); v.Tag = n; grid.Controls.Add(n); grid.Controls.Add(v); return v;
    }
    protected static void Say(Label l, string s) { l.Text = s; l.Visible = s != ""; var n = l.Tag as Label; if (n != null) n.Visible = s != ""; }
    protected void Head(Light light, string big, string small) { dot.Light = light; title.Text = big; Say(detail, small); }

    /// <summary>Shows the window, or brings it back to the front.</summary>
    public virtual void Open() { if (!Visible) Show(); if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal; Activate(); }
    protected override void OnFormClosing(FormClosingEventArgs e) { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } base.OnFormClosing(e); }
    protected override void Dispose(bool d) { base.Dispose(d); if (d) { big.Dispose(); strong.Dispose(); } }
}

/// <summary>One copy of a program per signed-in person. Starting it again asks the first copy to come to the front.</summary>
sealed class OneCopy : IDisposable {
    [DllImport("user32")] static extern bool AllowSetForegroundWindow(int process);
    readonly EventWaitHandle ask; RegisteredWaitHandle waiting;
    OneCopy(EventWaitHandle e) { ask = e; }

    /// <summary>Null when another copy is already running. The signed-in person may only ask it to show, even when it runs as administrator.</summary>
    public static OneCopy Start(string name) {
        if (IsRunning(name)) return null;
        var acl = new EventWaitHandleSecurity(); acl.AddAccessRule(new EventWaitHandleAccessRule(WindowsIdentity.GetCurrent().User, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, AccessControlType.Allow));
        try { bool made; var e = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + name, out made, acl); if (made) return new OneCopy(e); e.Dispose(); } catch (UnauthorizedAccessException) { }
        return null;
    }
    static EventWaitHandle Find(string name) {
        EventWaitHandle e; try { return EventWaitHandle.TryOpenExisting(@"Local\" + name, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, out e) ? e : null; } catch (UnauthorizedAccessException) { return null; }
    }
    public static bool IsRunning(string name) { using (var e = Find(name)) return e != null; }
    /// <summary>Asks the running copy to come to the front. False when there is none.</summary>
    public static bool Wake(string name) { using (var e = Find(name)) { if (e == null) return false; AllowSetForegroundWindow(-1); return e.Set(); } }
    /// <summary>What to do when asked, on the window's own thread.</summary>
    public void OnAsked(Form window, Action show) {
        waiting = ThreadPool.RegisterWaitForSingleObject(ask, (s, late) => { try { window.BeginInvoke(show); } catch (InvalidOperationException) { } }, null, -1, false);
    }
    public void Dispose() { if (waiting != null) waiting.Unregister(null); ask.Dispose(); }
}
