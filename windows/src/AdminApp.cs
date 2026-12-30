using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Versioning;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyProduct("PopIn")]
[assembly: AssemblyTitle("PopIn")]

/// <summary>What the server last wrote about itself in status.json.</summary>
sealed class Facts {
    public int Pcs, Online, Waiting; public string Address = ""; public readonly List<string> Sessions = new List<string>();
    /// <summary>Null when the file is missing, unreadable or half written.</summary>
    public static Facts Read(string path) {
        try {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var r = new StreamReader(f, Encoding.UTF8)) {
                var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(r.ReadToEnd());
                var a = new Facts { Pcs = (int)d["pcs"], Online = (int)d["online"], Waiting = (int)d["waiting"], Address = (string)d["address"] }; Uri u;
                if (a.Address != "" && (!Uri.TryCreate(a.Address, UriKind.Absolute, out u) || u.Scheme != "https")) return null;
                foreach (Dictionary<string, object> s in (object[])d["sessions"]) a.Sessions.Add(Ui.Line((string)s["admin"], 32) + " is controlling " + Ui.Line((string)s["pc"], 40));
                return a;
            }
        } catch (Exception) { return null; }
    }
}

/// <summary>Everything the window and the tray icon say, worked out from what was found.</summary>
sealed class View {
    public Light Light; public string Title, Detail, Online = "", Address = "", Pcs = "", Using = "", Waiting = "", Access; public bool CanStart, CanOpen;
    public string Tip { get { return (Title.StartsWith("PopIn ") ? "PopIn Admin" + Title.Substring(5) : "PopIn Admin: " + Title) + (Waiting != "" ? ". A new device is waiting" : Pcs != "" && Light == Light.On ? ". " + Pcs : ""); } }
    public bool Same(View v) { return v != null && Light == v.Light && CanStart == v.CanStart && CanOpen == v.CanOpen && new[] { Title, Detail, Online, Address, Pcs, Using, Waiting, Access }.SequenceEqual(new[] { v.Title, v.Detail, v.Online, v.Address, v.Pcs, v.Using, v.Waiting, v.Access }); }

    /// <summary>service is null when it is not installed; quiet is how many seconds the server has not answered (0 when it does); reached is null until the address was tried; old is set when a running server has written no status for a while.</summary>
    public static View Of(ServiceControllerStatus? service, double quiet, Facts f, bool? reached, bool toolOpen, bool old = false) {
        var v = new View { Access = toolOpen ? "Back to online setup" : f == null ? "Online access..." : f.Address == "" ? "Turn online access on" : "Turn online access off" };
        if (service == null) return v.Say(Light.Off, "PopIn is off", "The PopIn server is not installed on this PC. Run PopIn Admin Setup again.");
        if (service == ServiceControllerStatus.Stopped) { v.CanStart = true; return v.Say(Light.Off, "PopIn is off", "None of your PCs can be reached. Press Start it."); }
        if (service == ServiceControllerStatus.StopPending) return v.Say(Light.Off, "PopIn is stopping", "This takes a few seconds.");
        if (service != ServiceControllerStatus.Running || (quiet > 0 && quiet < 20)) return v.Say(Light.Off, "PopIn is starting", "This takes a few seconds.");
        if (quiet > 0) return v.Say(Light.Bad, "There is a problem", "The server is not answering. If this does not clear in a minute, restart this PC.");
        v.CanOpen = true; v.Say(Light.On, "PopIn is on", "The server is running on this PC.");
        if (f == null && old) { v.Detail = "The server on this PC is an older version, so this window cannot show more. Run PopIn Admin Setup again to update it."; return v; }
        if (f == null) { v.Online = v.Pcs = "Not known yet"; return v; }
        v.Pcs = f.Pcs == 0 ? "No PCs added yet" : f.Online + " of " + f.Pcs + (f.Pcs == 1 ? " PC connected" : " PCs connected");
        v.Using = f.Sessions.Count == 0 ? "Nobody is controlling a PC" : string.Join("\n", f.Sessions);
        v.Waiting = f.Waiting == 0 ? "" : (f.Waiting == 1 ? "A new device is waiting for approval." : f.Waiting + " new devices are waiting for approval.") + " Open the admin page to allow it or remove it.";
        v.Address = f.Address; v.Online = f.Address == "" ? "Off" : reached == null ? "On, checking..." : reached == true ? "On" : "On, but not answering";
        if (f.Address == "") v.Detail = "Online access is off, so your PCs can only be reached from inside this house.";
        else if (reached == true) v.Detail = "You can reach your PCs from anywhere.";
        else if (reached == false) v.Say(Light.Bad, "There is a problem", "Your online address is not answering. Click the Tailscale icon by the clock and check it says connected. A new address can take about 10 minutes to work.");
        return v;
    }
    View Say(Light l, string title, string detail) { Light = l; Title = title; Detail = detail; return this; }
}

/// <summary>The window. It only shows a View and passes button presses on.</summary>
sealed class AdminWindow : StatusWindow {
    readonly Label online, pcs, use, waiting = Text_(Wide - 16), problem = Text_(Wide);
    readonly TextBox address = new TextBox { ReadOnly = true, Multiline = true, BorderStyle = BorderStyle.None, BackColor = Color.White, AccessibleName = "Online address", Margin = new Padding(Ui.Px(5), Ui.Px(2), Ui.Px(3), Ui.Px(2)) };
    readonly Button copy, open, access, start; View now;
    public event Action PagePressed, AccessPressed, StartPressed;

    public AdminWindow() : base("PopIn") {
        online = Fact("Online address"); Across(address); copy = Press("Copy address", Copy); Across(copy); pcs = Fact("Your PCs"); use = Fact("In use now");
        waiting.BackColor = Ui.Note; waiting.Padding = new Padding(Ui.Px(8), Ui.Px(6), Ui.Px(8), Ui.Px(6)); waiting.MaximumSize = new Size(Ui.Px(Wide), 0); waiting.Margin = new Padding(Ui.Px(3), Ui.Px(8), Ui.Px(3), Ui.Px(4)); Across(waiting);
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MaximumSize = new Size(Ui.Px(Wide + 6), 0), Margin = new Padding(0, Ui.Px(10), 0, 0) };
        start = Press("Start it", () => StartPressed()); open = Press("Open admin page", () => PagePressed()); access = Press("", () => AccessPressed()); row.Controls.AddRange(new System.Windows.Forms.Control[] { start, open, access }); Across(row);
        problem.ForeColor = Ui.Bad; problem.AccessibleRole = AccessibleRole.Alert; Across(problem); Problem("");
    }
    static Button Press(string label, Action act) {
        var b = new Button { Text = label, AutoSize = true, Padding = new Padding(Ui.Px(8), Ui.Px(3), Ui.Px(8), Ui.Px(3)), Margin = new Padding(Ui.Px(3)), UseVisualStyleBackColor = true }; b.Click += (s, e) => act(); return b;
    }
    async void Copy() {
        try { Clipboard.SetText(address.Text); } catch (System.Runtime.InteropServices.ExternalException) { Problem("Another program is using the clipboard. Try again."); return; }
        copy.Text = "Copied"; await Task.Delay(1500); copy.Text = "Copy address";
    }
    public void Problem(string s) { Say(problem, s); }
    /// <summary>Stops a second press while Windows is still asking for permission.</summary>
    public void Busy(bool busy) { start.Enabled = access.Enabled = !busy; }
    public void Show(View v) {
        if (v.Same(now)) return; now = v; SuspendLayout();
        Head(v.Light, v.Title, v.Detail); Say(online, v.Online); Say(pcs, v.Pcs); Say(use, v.Using); Say(waiting, v.Waiting);
        address.Visible = copy.Visible = v.Address != ""; address.Text = v.Address;
        int w = Ui.Px(Wide - 4); address.Size = new Size(w, (1 + TextRenderer.MeasureText(v.Address, Font).Width / (w - Ui.Px(16))) * Font.Height + Ui.Px(2)); // a long one wraps
        start.Visible = v.CanStart; open.Enabled = v.CanOpen; access.Text = v.Access; if (v.CanStart) start.Select(); ResumeLayout(true);
    }
}

/// <summary>PopIn on the admin PC: a tray icon and a window that show whether it is on. Runs as the signed-in person.</summary>
sealed class AdminApp : ApplicationContext {
    // Where to look. Tests point these somewhere harmless.
    public static string Service = "MyPCsAdmin", Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "My PCs Admin"), Page = "http://localhost:8420", Name = "MyPCsApp", ToolName = "MyPCsOnlineAccess",
        Tool = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "PopIn Online Access.exe"),
        Tailscale = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale"), TailscaleService = "Tailscale", TailscaleIcon = "tailscale-ipn";
    public static int Port = 8420; public static Func<ServiceControllerStatus?> ServiceState = AskService; public static Func<ProcessStartInfo, Process> Run = Process.Start;

    public readonly AdminWindow Window = new AdminWindow(); readonly TrayIcon tray; readonly AutoResetEvent look = new AutoResetEvent(false), visit = new AutoResetEvent(false); readonly OneCopy one;
    volatile bool ended, shown, toolOpen; volatile Facts facts; volatile string tried = ""; volatile bool answered; readonly Stopwatch quiet = new Stopwatch(), silent = new Stopwatch();

    public AdminApp(OneCopy copy, bool hidden) {
        one = copy; var handle = Window.Handle; // made now, so the other threads can reach the window while it is hidden
        var menu = new ContextMenuStrip(); menu.Items.Add("Open", null, (s, e) => Open()); menu.Items.Add("Open admin page", null, (s, e) => OpenPage()); menu.Items.Add(new ToolStripSeparator()); menu.Items.Add("Exit (turns PopIn off)", null, (s, e) => Exit());
        tray = new TrayIcon(Open, menu); tray.Show(Light.Off, "PopIn Admin: checking..."); Window.Show(View.Of(ServiceControllerStatus.StartPending, 0, null, null, false));
        Window.PagePressed += OpenPage; Window.AccessPressed += Access; Window.StartPressed += StartIt; Window.VisibleChanged += (s, e) => { shown = Window.Visible; look.Set(); };
        one.OnAsked(Window, Open); new Thread(() => Look(hidden)) { IsBackground = true }.Start(); new Thread(Visit) { IsBackground = true }.Start();
        if (!hidden) Open();
    }
    void Open() { Window.Open(); look.Set(); visit.Set(); }
    void On(Action a) { try { if (!ended) Window.BeginInvoke(a); } catch (InvalidOperationException) { } }

    /// <summary>Looks at this PC every 2 seconds while the window is open, and every 5 while it is not.</summary>
    void Look(bool hidden) {
        View last = null; bool up = false;
        while (!ended) {
            var service = ServiceState(); bool ok = service == ServiceControllerStatus.Running && Answers();
            if (ok || service != ServiceControllerStatus.Running) quiet.Reset(); else quiet.Start();
            var f = ok ? Facts.Read(Path.Combine(Data, "status.json")) : null; var old = facts;
            if (ok && facts == null && f == null) silent.Start(); else silent.Reset(); // a current server writes its status as soon as it starts
            if (f != null) { facts = f; if (old == null || old.Address != f.Address) visit.Set(); }
            if (!ok) up = false; else if (!up && f != null) { up = true; if (f.Address != "") { bool icon = shown || !hidden; new Thread(() => StartTailscale(icon)) { IsBackground = true }.Start(); } } // PopIn just came on
            toolOpen = OneCopy.IsRunning(ToolName);
            var v = View.Of(service, ok || service != ServiceControllerStatus.Running ? 0 : quiet.Elapsed.TotalSeconds + 0.1, facts, facts != null && facts.Address != "" && tried == facts.Address ? answered : (bool?)null, toolOpen, silent.Elapsed.TotalSeconds > 20);
            if (!v.Same(last)) { last = v; On(() => { Window.Show(v); tray.Show(v.Light, v.Tip); }); }
            look.WaitOne(shown ? 2000 : 5000);
        }
    }
    static ServiceControllerStatus? AskService() { try { using (var s = new ServiceController(Service)) return s.Status; } catch (InvalidOperationException) { return null; } }
    static bool Answers() {
        using (var c = new TcpClient()) try { var t = c.BeginConnect(IPAddress.Loopback, Port, null, null); if (!t.AsyncWaitHandle.WaitOne(1500)) return false; c.EndConnect(t); return true; } catch (SocketException) { return false; }
    }

    /// <summary>Connects Tailscale, which carries the online address. Changes nothing when it is already connected. Its icon is left to Windows at sign-in, which starts it by itself.</summary>
    void StartTailscale(bool icon) {
        try {
            if (icon && Process.GetProcessesByName(TailscaleIcon).Length == 0) using (Run(new ProcessStartInfo(Path.Combine(Tailscale, TailscaleIcon + ".exe")))) { }
            for (int i = 0; i < 5 && !ended; i++) { // its service may still be starting
                using (var p = Run(new ProcessStartInfo(Path.Combine(Tailscale, "tailscale.exe"), "up") { UseShellExecute = false, CreateNoWindow = true })) { if (!p.WaitForExit(30000)) { p.Kill(); break; } if (p.ExitCode == 0) break; } // it waits for ever when nobody has signed in to Tailscale
                Thread.Sleep(3000);
            }
        } catch (Exception) { } // the window says so when the online address does not answer
        try { visit.Set(); } catch (ObjectDisposedException) { }
    }
    static bool IsStopped(string service) { try { using (var s = new ServiceController(service)) return s.Status == ServiceControllerStatus.Stopped; } catch (InvalidOperationException) { return false; } }

    /// <summary>Opens the online address about once a minute, the way a phone would. One miss is tried again before saying so.</summary>
    void Visit() {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
        while (!ended) {
            var f = facts; var a = f == null ? "" : f.Address;
            if (a != "") { bool ok = Reach(a); if (!ok) { Thread.Sleep(3000); ok = Reach(a); } answered = ok; tried = a; look.Set(); }
            visit.WaitOne(60000);
        }
    }
    static bool Reach(string address) {
        try {
            var r = (HttpWebRequest)WebRequest.Create(address + "/"); r.Timeout = r.ReadWriteTimeout = 10000; r.KeepAlive = false; r.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            using (var a = r.GetResponse()) using (var s = new StreamReader(a.GetResponseStream(), Encoding.UTF8)) { var b = new char[16384]; return new string(b, 0, s.ReadBlock(b, 0, b.Length)).Contains("<title>PopIn</title>"); }
        } catch (Exception) { return false; }
    }

    void OpenPage() { Go(new ProcessStartInfo(Page), null); }
    void Access() {
        if (OneCopy.Wake(ToolName)) return;
        var f = facts; Go(new ProcessStartInfo(Tool, f == null ? "" : f.Address == "" ? "/on" : "/off"), null);
    }
    void StartIt() {
        var sc = Path.Combine(Environment.SystemDirectory, "sc.exe"); // both in one go when Tailscale's service is off too, so Windows asks only once
        bool both = IsStopped(TailscaleService); Go(new ProcessStartInfo(both ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : sc, (both ? "/c " + sc + " start " + TailscaleService + " & " + sc + " " : "") + "start " + Service) { Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }, p => p.WaitForExit(30000) && (p.ExitCode == 0 || p.ExitCode == 1056)); // 1056: already running
    }
    /// <summary>Stops the server too, then closes. It stays open when the person says No to Windows, or when the server did not stop.</summary>
    void Exit() {
        var now = ServiceState(); if (now == null || now == ServiceControllerStatus.Stopped) { ExitThread(); return; }
        Go(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), "stop " + Service) { Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }, p => p.WaitForExit(30000) && (p.ExitCode == 0 || p.ExitCode == 1062) && Stopped(), "PopIn could not be turned off, so it is still running. Restart this PC and try again.", ExitThread); // 1062: already stopped
    }
    static bool Stopped() { for (int i = 0; i < 80; i++) { if (ServiceState() == ServiceControllerStatus.Stopped) return true; Thread.Sleep(250); } return false; }
    /// <summary>Starts a program away from the window's thread, because Windows may stop to ask for permission first.</summary>
    void Go(ProcessStartInfo i, Func<Process, bool> worked, string failed = "Windows could not start it. Restart this PC and try again.", Action done = null) {
        i.UseShellExecute = true; if (Window.Visible) { i.ErrorDialogParentHandle = Window.Handle; } Window.Busy(true); Window.Problem("");
        var t = new Thread(() => {
            string bad = ""; bool ok = false;
            try { using (var p = Run(i)) if (worked != null && p != null && !worked(p)) bad = failed; else ok = true; }
            catch (Win32Exception x) { if (x.NativeErrorCode != 1223) bad = x.NativeErrorCode == 2 ? "A PopIn file is missing. Run PopIn Admin Setup again." : x.Message; } // 1223: the person chose No
            catch (Exception x) { bad = x.Message; }
            On(() => { Window.Busy(false); Window.Problem(bad); if (done != null) { if (ok) done(); else if (bad != "") Open(); } }); look.Set();
        }) { IsBackground = true }; t.SetApartmentState(ApartmentState.STA); t.Start();
    }
    protected override void Dispose(bool d) { if (d) { ended = true; look.Set(); visit.Set(); one.Dispose(); tray.Dispose(); Window.Dispose(); } base.Dispose(d); }

    [STAThread] static void Main(string[] args) {
        bool hidden = args.Length > 0 && args[0].ToLowerInvariant() == "/tray";
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        var one = OneCopy.Start(Name); if (one == null) { if (!hidden) OneCopy.Wake(Name); return; }
        using (var app = new AdminApp(one, hidden)) Application.Run(app);
    }
}
