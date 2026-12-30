using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows.Forms;

/// <summary>Runs from startup. Keeps the screen helper and the tray icon running for whoever is at the PC's own screen.</summary>
sealed class Service : ServiceBase {
    public const string Id = "MyPCsUser";
    // Tests point these somewhere harmless.
    public static string SasName = @"Global\MyPCsUserSas"; public static int SasRetry = 60000; public static Func<string, uint, bool, Process> Start = Launch;
    public static Action<string> Log = s => { try { EventLog.WriteEntry(Id, s, EventLogEntryType.Warning); } catch (Exception) { } };
    readonly ManualResetEvent stop = new ManualResetEvent(false); Thread loop, sas; Process helper, tray; uint helperSession, traySession;
    public Service() { ServiceName = Id; }
    protected override void OnStart(string[] args) { loop = new Thread(Loop) { IsBackground = true }; loop.Start(); sas = new Thread(Sas) { IsBackground = true }; sas.Start(); }
    protected override void OnStop() { stop.Set(); loop.Join(5000); Kill(ref helper); Kill(ref tray); StatusFile.Want("offline"); StatusFile.Sure(2000); }

    void Loop() {
        string helperSaid = null, traySaid = null;
        do {
            var s = Native.WTSGetActiveConsoleSessionId(); if (s == uint.MaxValue) continue;
            Keep(ref helper, ref helperSession, s, "--helper", true, ref helperSaid); Keep(ref tray, ref traySession, s, "--tray", false, ref traySaid);
        } while (!stop.WaitOne(1000));
    }
    /// <summary>Starts it again if it stopped. Each on its own, so one that will not start never holds up the other. A session does not depend on the tray: the helper shows its own banner.</summary>
    static void Keep(ref Process p, ref uint at, uint s, string arg, bool asSystem, ref string said) {
        try { if (Gone(p) || at != s) { Kill(ref p); p = Start(arg, s, asSystem); at = s; if (p != null) said = null; } }
        catch (Exception e) { if (said != e.Message) Log("Could not start " + arg + ": " + e.Message); said = e.Message; }
    }
    static bool Gone(Process p) { return p == null || p.HasExited; }
    static void Kill(ref Process p) { if (p != null) { try { if (!p.HasExited) p.Kill(); } catch { } p.Dispose(); p = null; } }

    /// <summary>Starts this program on the PC's screen: as Windows itself (needed for the lock screen), or as the signed-in person. Returns null if nobody is signed in.</summary>
    static Process Launch(string arg, uint session, bool asSystem) {
        IntPtr token, env = IntPtr.Zero; Native.ProcessInfo pi;
        if (asSystem) {
            IntPtr mine; Native.Check(Native.OpenProcessToken(Process.GetCurrentProcess().Handle, 0xF01FF, out mine));
            try { Native.Check(Native.DuplicateTokenEx(mine, 0x2000000, IntPtr.Zero, 2, 1, out token)); } finally { Native.CloseHandle(mine); }
            Native.Check(Native.SetTokenInformation(token, 12, ref session, 4));
        } else if (!Native.WTSQueryUserToken(session, out token)) return null;
        try {
            Native.CreateEnvironmentBlock(out env, token, false);
            var exe = Application.ExecutablePath; var si = new Native.StartupInfo { Desktop = @"winsta0\default" }; si.Size = Marshal.SizeOf(si);
            Native.Check(Native.CreateProcessAsUser(token, exe, new StringBuilder("\"" + exe + "\" " + arg + " " + Process.GetCurrentProcess().Id), IntPtr.Zero, IntPtr.Zero, false, 0x08000400, env, Path.GetDirectoryName(exe), ref si, out pi));
            Native.CloseHandle(pi.Thread); try { return Process.GetProcessById(pi.Pid); } finally { Native.CloseHandle(pi.Process); }
        } finally { if (env != IntPtr.Zero) Native.DestroyEnvironmentBlock(env); Native.CloseHandle(token); }
    }
    /// <summary>Only a Windows service may press Ctrl+Alt+Del, so the helper asks here. Only Windows itself can signal this.</summary>
    void Sas() {
        var acl = new EventWaitHandleSecurity(); acl.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), EventWaitHandleRights.FullControl, AccessControlType.Allow));
        bool said = false;
        do {
            try {
                bool made; using (var e = new EventWaitHandle(false, EventResetMode.AutoReset, SasName, out made, acl)) {
                    if (!made) throw new IOException("another program is using its name");
                    said = false; while (WaitHandle.WaitAny(new WaitHandle[] { stop, e }) == 1) try { Native.SendSAS(false); } catch (Exception x) { Log(x.Message); }
                }
            } catch (Exception x) { if (!said) Log("Ctrl+Alt+Del is not available for now: " + x.Message); said = true; } // everything else carries on
        } while (!stop.WaitOne(SasRetry));
    }
}

/// <summary>What the status file says. It is written by StatusFile; older versions wrote only the first one or two lines.</summary>
sealed class PcStatus {
    public string State = "", Admin = "", Name = "", Server = ""; public bool Active { get { return State == "active"; } } public bool Connected { get { return Active || State == "online"; } }
    /// <summary>Null when it cannot be read or is half written.</summary>
    public static PcStatus Read() {
        try { var s = (Text() + "\n\n\n").Split('\n'); return s[0].Trim() == "" ? null : new PcStatus { State = s[0].Trim(), Admin = s[1].Trim(), Name = s[2].Trim(), Server = s[3].Trim() }; }
        catch { return null; }
    }
    public static string Text() {
        using (var f = new FileStream(Config.StatusPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var r = new StreamReader(f, Encoding.UTF8)) return r.ReadToEnd();
    }
}

/// <summary>Keeps the status file saying what is true: checked every second and put right. On its own thread, because another program on this PC can make the file refuse or wait for ever.</summary>
static class StatusFile {
    static readonly object gate = new object(); static string want, about; static bool right; static Thread keeper;
    /// <summary>One per line: offline, refused, online or active; who is controlling this PC, if anyone; this PC's name; the server's address.</summary>
    public static void Want(string state, string admin = "") {
        if (about == null) try { var c = Config.Load(); about = Ui.Line(c.Name, 200) + "\n" + Ui.Line(c.Server, 200); } catch { }
        lock (gate) {
            want = state + "\n" + Ui.Line(admin, 32) + "\n" + (about ?? "\n"); right = false; Monitor.PulseAll(gate);
            if (keeper == null) { keeper = new Thread(Keep) { IsBackground = true, Name = "status" }; keeper.Start(); }
        }
    }
    /// <summary>Waits until the file is known to say it. False if that takes too long.</summary>
    public static bool Sure(int wait) {
        var w = Stopwatch.StartNew(); lock (gate) { while (!right) { var left = wait - (int)w.ElapsedMilliseconds; if (left <= 0) return false; Monitor.Wait(gate, left); } return true; }
    }
    /// <summary>True if the file was seen to be right since the last time this was asked.</summary>
    public static bool Checked() { lock (gate) { var r = right; right = false; return r; } }
    static void Keep() {
        for (int misses = 0; ;) {
            string w; lock (gate) w = want; bool ok = Says(w) || (Write(w) && Says(w));
            if (ok) misses = 0; else if (++misses == 40) Service.Log("Another program is blocking " + Config.StatusPath + ", so remote sessions are not allowed.");
            lock (gate) { if (w != want) continue; if (ok) { right = true; Monitor.PulseAll(gate); } Monitor.Wait(gate, ok || misses > 100 ? 1000 : 50); }
        }
    }
    static bool Says(string w) { try { return PcStatus.Text() == w; } catch { return false; } }
    static bool Write(string w) { try { File.WriteAllText(Config.StatusPath, w); return true; } catch { return false; } }
}

/// <summary>Opens from the tray icon: whether this PC is connected, and who is controlling it.</summary>
sealed class PcWindow : StatusWindow {
    readonly Label use, name, server; string now;
    public PcWindow() : base("PopIn on this PC") {
        use = Fact("In use now"); name = Fact("This PC"); server = Fact("Server"); var only = Text_(Wide); only.Text = "This PC cannot see or control anyone."; only.ForeColor = Ui.Quiet; only.Margin = new Padding(Ui.Px(3), Ui.Px(12), Ui.Px(3), Ui.Px(4)); Across(only);
    }
    public void Show(PcStatus s) {
        var key = s.State + "\n" + s.Admin + "\n" + s.Name + "\n" + s.Server; if (key == now) return; now = key; SuspendLayout();
        if (s.Connected) Head(Light.On, "This PC is connected", "Your admin can reach it.");
        else if (s.State == "refused") Head(Light.Bad, "This PC is not connected", "The admin removed this PC, or it must be installed again.");
        else if (s.State == "unknown") Head(Light.Bad, "This PC may be in use", "Another program is blocking the status of PopIn. Restart this PC.");
        else Head(Light.Off, "This PC is not connected", "It keeps trying by itself. Check that this PC is online and that the admin's PC is on.");
        Say(use, s.State == "unknown" ? "Not known" : s.Active ? (s.Admin == "" ? "An admin" : Ui.Line(s.Admin, 32)) + " is controlling this PC now" : "Nobody is controlling this PC"); Say(name, Ui.Line(s.Name, 40)); Say(server, Ui.Line(s.Server, 200)); ResumeLayout(true);
    }
}

/// <summary>The always-visible part: a tray icon, and a banner while an admin is connected.</summary>
sealed class Tray : ApplicationContext {
    readonly TrayIcon icon; readonly PcWindow window = new PcWindow(); readonly Banner banner = new Banner(); readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 500 };
    PcStatus got; bool known; int missed; volatile bool over;
    public Tray() {
        // Exit stops the service too, and that closes this icon. So the icon is never gone while this PC can still be controlled.
        var menu = new ContextMenuStrip(); menu.Items.Add("Open", null, (s, e) => window.Open()); menu.Items.Add(new ToolStripSeparator()); menu.Items.Add("Exit (turns PopIn off)", null, (s, e) => Exit()); icon = new TrayIcon(window.Open, menu); icon.Show(Light.Off, "PopIn User: checking..."); window.Show(new PcStatus());
        // Read on its own thread, because another program can make the file wait for ever.
        new Thread(() => { while (!over) { var s = PcStatus.Read(); if (s != null) Interlocked.Exchange(ref got, s); Thread.Sleep(400); } }) { IsBackground = true }.Start();
        timer.Tick += (s, e) => Update(); timer.Start();
    }
    public static Func<ProcessStartInfo, Process> Run = Process.Start; // Tests replace it.
    static void Exit() {
        var t = new Thread(() => {
            try { using (var p = Run(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), "stop " + Service.Id) { Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden })) { p.WaitForExit(); if (p.ExitCode == 0) Thread.Sleep(20000); } } // the service closes this program long before that
            catch (System.ComponentModel.Win32Exception x) { if (x.NativeErrorCode == 1223) return; } // the person chose No
            MessageBox.Show("PopIn could not be turned off, so it is still running. Restart this PC and try again.", "PopIn User", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }) { IsBackground = true }; t.SetApartmentState(ApartmentState.STA); t.Start();
    }
    void Update() {
        var s = Interlocked.Exchange(ref got, null);
        if (s == null) {
            // Unreadable for about 2 seconds: say so rather than hide a session. The first read may take longer while Windows is starting.
            if (++missed < (known ? 4 : 20)) return;
            window.Show(new PcStatus { State = "unknown" }); icon.Show(Light.Bad, "PopIn User: a remote session may be active"); banner.Announce("Remote session may be active"); return;
        }
        known = true; missed = 0; window.Show(s);
        icon.Show(s.Connected ? Light.On : s.State == "refused" ? Light.Bad : Light.Off, s.Active ? "PopIn User: remote session active" : s.Connected ? "PopIn User: this PC can be reached remotely" : "PopIn User: not connected to the server");
        if (s.Active) banner.Announce("Remote session active: " + s.Admin); else banner.Hide();
    }
    protected override void Dispose(bool d) { if (d) { over = true; timer.Dispose(); icon.Dispose(); window.Dispose(); banner.Dispose(); } base.Dispose(d); }
}

sealed class Banner : Form {
    readonly Label text = new Label { AutoSize = true, ForeColor = Color.FromArgb(34, 23, 3), Font = Ui.Font(10, true), Padding = new Padding(Ui.Px(12), Ui.Px(6), Ui.Px(12), Ui.Px(6)) };
    public Banner() { FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual; BackColor = Color.FromArgb(242, 184, 75); AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; Controls.Add(text); }
    protected override bool ShowWithoutActivation { get { return true; } }
    // Never takes focus or clicks, so it does not get in the way of whoever is using the PC.
    protected override CreateParams CreateParams { get { var c = base.CreateParams; c.ExStyle |= 0x08000000 | 0x80 | 0x20 | 0x80000; return c; } }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SetLayeredWindowAttributes(Handle, 0, 240, 2); }
    [DllImport("user32")] static extern bool SetLayeredWindowAttributes(IntPtr h, int key, byte alpha, int flags);
    public void Announce(string s) {
        if (text.Text != s) text.Text = s; if (!Visible) Show();
        Location = new Point((Native.GetSystemMetrics(0) - Width) / 2, 0); TopMost = true; // asked afresh: .NET's own list of screens can be out of date here
    }
}

/// <summary>The same banner in the same place, shown by the program that does the remote control. That one runs as Windows itself, so nobody using this PC can close or hide it, even by stopping the tray icon.</summary>
sealed class OwnBanner : IDisposable {
    readonly object gate = new object(); bool shown; volatile bool over;
    public OwnBanner(string text) { var t = new Thread(() => { try { Run(text); } catch (Exception e) { Service.Log("The banner could not be shown: " + e.Message); } }) { IsBackground = true, Name = "banner" }; t.SetApartmentState(ApartmentState.STA); t.Start(); }
    void Run(string text) {
        using (var b = new Banner()) using (var t = new System.Windows.Forms.Timer { Interval = 500 }) {
            Action show = () => { if (over) { Application.ExitThread(); return; } b.Announce(text); lock (gate) { shown = b.Visible; Monitor.PulseAll(gate); } };
            t.Tick += (s, e) => show(); show(); t.Start(); Application.Run();
        }
    }
    /// <summary>Waits until it is on the screen. False if that takes too long.</summary>
    public bool Up(int wait) { lock (gate) { if (!shown) Monitor.Wait(gate, wait); return shown; } }
    /// <summary>True if it was seen to be up since the last time this was asked.</summary>
    public bool Checked() { lock (gate) { var r = shown; shown = false; return r; } }
    public void Dispose() { over = true; }
}

static class Program {
    [STAThread] static void Main(string[] args) {
        var mode = args.Length > 0 ? args[0] : "";
        if (mode == "--service") { ServiceBase.Run(new Service()); return; }
        if (mode != "--helper" && mode != "--tray") { MessageBox.Show("PopIn User runs by itself. Remove it from Windows Settings, Apps.", "PopIn"); return; }
        int parent; if (args.Length > 1 && int.TryParse(args[1], out parent)) FollowParent(parent);
        if (mode == "--tray") { Native.SetProcessDpiAwarenessContext((IntPtr)(-2)); Application.EnableVisualStyles(); Application.Run(new Tray()); return; }
        Native.SetProcessDpiAwarenessContext((IntPtr)(-4));
        new Agent(Config.Load()).Run();
    }
    static void FollowParent(int pid) {
        new Thread(() => { try { using (var p = Process.GetProcessById(pid)) while (!p.HasExited) Thread.Sleep(1000); } catch (ArgumentException) { } catch (System.ComponentModel.Win32Exception) {
            while (true) { try { Process.GetProcessById(pid).Dispose(); } catch (ArgumentException) { break; } Thread.Sleep(1000); } }
            Environment.Exit(0); }) { IsBackground = true }.Start();
    }
}
