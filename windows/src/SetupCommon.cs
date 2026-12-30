using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

static class Install {
    public const string Version = "1.2.10";
    /// <summary>The name people see. Folders, services and registry keys keep the first name, My PCs, because updates and logins depend on them.</summary>
    public static string Shown(string name) { return name.Replace("My PCs", "PopIn"); }
    // Where things go. Tests point these somewhere harmless.
    public static RegistryKey Machine = Registry.LocalMachine; public static string Tools = Environment.SystemDirectory; public static Func<Environment.SpecialFolder, string> Folder = Environment.GetFolderPath;
    public static string ProgramFiles(string name) { return Path.Combine(Folder(Environment.SpecialFolder.ProgramFiles), name); }
    public static string Run(string exe, string args, bool mustWork = true) {
        var p = new Process { StartInfo = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } };
        p.Start(); var err = p.StandardError.ReadToEndAsync(); var o = p.StandardOutput.ReadToEnd(); p.WaitForExit();
        if (mustWork && p.ExitCode != 0) throw new Exception(Path.GetFileName(exe) + " failed: " + (o + err.Result).Trim());
        return o;
    }
    static string Sys(string n) { return Path.Combine(Tools, n); }
    public static void Sc(string args, bool mustWork = true) { Run(Sys("sc.exe"), args, mustWork); }
    public static void Netsh(string args, bool mustWork = true) { Run(Sys("netsh.exe"), args, mustWork); }
    public static void StopService(string id) {
        Sc("stop " + id, false);
        for (int i = 0; i < 40; i++) { var o = Run(Sys("sc.exe"), "query " + id, false); if (o.Contains("STOPPED") || o.Contains("1060")) break; Thread.Sleep(500); }
        Thread.Sleep(1000);
    }
    public static bool ServiceExists(string id) { return !Run(Sys("sc.exe"), "query " + id, false).Contains("1060"); }
    public static bool RuleExists(string name) { return Run(Sys("netsh.exe"), "advfirewall firewall show rule name=\"" + name + "\"", false).Contains(name); }
    /// <summary>Opens a web page as the signed-in person, not as administrator.</summary>
    public static void Browse(string url) { Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + url + "\""); }
    public static void StartMenu(string name, string target) { Link(StartMenuPath(name), target); }
    /// <summary>Makes a shortcut. Windows' older way of doing this fails on folder names in other alphabets.</summary>
    public static void Link(string path, string target) { var l = (IShellLink)new ShellLink(); l.SetPath(target); ((IPersistFile)l).Save(path, true); Marshal.FinalReleaseComObject(l); }
    public static string StartMenuPath(string name) { return Path.Combine(Folder(Environment.SpecialFolder.CommonPrograms), name + ".lnk"); }
    public static void Unpack(string resource, string path) { using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)) using (var f = File.Create(path)) s.CopyTo(f); }
    public static string UninstallKey(string id) { return @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + id; }
    /// <summary>Done first, so even an install that stops halfway can be removed from Windows Settings.</summary>
    public static void Register(string id, string name, string dir, string icon) {
        var un = Path.Combine(dir, "uninstall.exe");
        if (!string.Equals(un, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) File.Copy(Application.ExecutablePath, un, true);
        using (var k = Machine.CreateSubKey(UninstallKey(id))) {
            k.SetValue("DisplayName", Shown(name)); k.SetValue("DisplayVersion", Version); k.SetValue("Publisher", "PopIn"); k.SetValue("DisplayIcon", icon);
            k.SetValue("InstallLocation", dir); k.SetValue("UninstallString", "\"" + un + "\" /uninstall"); k.SetValue("NoModify", 1); k.SetValue("NoRepair", 1);
        }
    }
    /// <summary>Tells Windows to delete a file while it starts, in case this PC is shut down first. Needs administrator, so tests replace it.</summary>
    public static Action<string> AtRestart = f => MoveFileEx(f, null, 4);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool MoveFileEx(string from, string to, int flags);
    /// <summary>A running program cannot delete itself, so Windows keeps trying for a minute after this one closes.</summary>
    public static void DeleteLater(string file) {
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c \"for /l %i in (1,1,60) do @(del /f /q \"" + file + "\" & if not exist \"" + file + "\" exit) & ping -n 2 127.0.0.1 >nul\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory });
    }
}

[ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }
[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")] interface IShellLink {
    void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int size, IntPtr find, int flags); // the rest only keeps Windows' order
    void a(); void b(); void c(); void d(); void e(); void f(); void g(); void h(); void i(); void j(); void k(); void l(); void m(); void n(); void o(); void p();
    void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
}
[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")] interface IPersistFile {
    void GetClassID(out Guid id); [PreserveSig] int IsDirty(); void Load([MarshalAs(UnmanagedType.LPWStr)] string path, int mode); void Save([MarshalAs(UnmanagedType.LPWStr)] string path, bool remember);
}

/// <summary>A plain installer window: fields on top, one button, progress and problems underneath.</summary>
class SetupForm : Form {
    public static float Zoom = ScreenZoom(); // 1.5 when Windows is set to 150%
    static float ScreenZoom() { using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96; }
    static int Px(int n) { return (int)Math.Round(n * Zoom); }
    static Padding Pad(int l, int t, int r, int b) { return new Padding(Px(l), Px(t), Px(r), Px(b)); }
    static Font Type(string name, float points) { return new Font(name, points * 96 / 72 * Zoom, GraphicsUnit.Pixel); }
    static readonly Color Quiet = Color.FromArgb(70, 80, 78), Bad = Color.FromArgb(176, 42, 24); readonly int wide; TableLayoutPanel pair;
    readonly TableLayoutPanel grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = Pad(24, 18, 24, 18) };
    protected readonly Label Message = new Label { AutoSize = true, Margin = Pad(3, 10, 3, 6), AccessibleRole = AccessibleRole.Alert };
    protected SetupForm(string title, string intro, int width = 430, string version = "") {
        wide = width; Message.MaximumSize = new Size(Px(wide), 0);
        Text = title; Font = Type("Segoe UI", 10f); AutoScaleMode = AutoScaleMode.None; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen; BackColor = Color.White;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); Controls.Add(grid);
        var top = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0) }; grid.Controls.Add(top);
        top.Controls.Add(new Label { Text = title, Font = Type("Segoe UI Semibold", 15f), AutoSize = true, MaximumSize = new Size(Px(wide), 0), Margin = Pad(3, 0, 3, 6) });
        if (version != "") top.Controls.Add(new Label { Text = version, Font = Type("Segoe UI", 8.5f), ForeColor = Quiet, AutoSize = true, Anchor = AnchorStyles.Bottom, Margin = Pad(4, 0, 3, 10) }); Note(intro);
    }
    protected void Note(string s) { grid.Controls.Add(new Label { Text = s, AutoSize = true, MaximumSize = new Size(Px(wide), 0), ForeColor = Quiet, Margin = Pad(3, 2, 3, 6) }); }
    /// <summary>half puts this field and the next half one side by side.</summary>
    protected TextBox Field(string label, string value = "", bool secret = false, bool half = false) {
        var into = grid; int w = half ? wide / 2 - 6 : wide;
        if (half && pair == null) { grid.Controls.Add(pair = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0) }); }
        if (half) { into = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = pair.Controls.Count == 0 ? Pad(0, 0, 6, 0) : new Padding(0) }; pair.Controls.Add(into); if (pair.Controls.Count == 2) pair = null; }
        into.Controls.Add(new Label { Text = label, AutoSize = true, MaximumSize = new Size(Px(w), 0), Margin = Pad(3, 8, 3, 2) });
        var t = new TextBox { Width = Px(w), Margin = Pad(3, 3, 3, 3), Text = value, UseSystemPasswordChar = secret, AccessibleName = label }; into.Controls.Add(t); return t;
    }
    protected CheckBox Check(string label, bool on = true) { var c = new CheckBox { Text = label, AutoSize = true, Checked = on, MaximumSize = new Size(Px(wide), 0), Margin = Pad(3, 10, 3, 2) }; grid.Controls.Add(c); return c; }
    /// <summary>Asks where to install. The line underneath always shows the exact folder that will be used, or why that one cannot be. Returns the checked folder.</summary>
    protected Func<string> Folder(string start, Func<string, string> check, string also = "") {
        grid.Controls.Add(new Label { Text = "Install in", AutoSize = true, Margin = Pad(3, 8, 3, 2) });
        var row = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0) };
        var browse = new Button { Text = "Browse...", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = Pad(4, 0, 4, 0), Margin = Pad(3, 0, 3, 3), AccessibleName = "Browse for a folder" };
        var t = new TextBox { Text = start, AccessibleName = "Install in", Margin = Pad(3, 3, 3, 3) }; row.Controls.Add(t); row.Controls.Add(browse); grid.Controls.Add(row);
        t.Width = Px(wide) - browse.GetPreferredSize(Size.Empty).Width - Px(6);
        var note = new Label { AutoSize = true, MaximumSize = new Size(Px(wide), 0), Margin = Pad(3, 0, 3, 4), AccessibleRole = AccessibleRole.StaticText }; grid.Controls.Add(note);
        Action show = () => {
            try {
                var d = check(t.Text); note.ForeColor = Quiet; note.Text = "Goes in " + d + ". " + also;
            } catch (Exception e) { note.ForeColor = Bad; note.Text = e.GetBaseException().Message; }
        };
        t.TextChanged += (s, e) => show(); show();
        browse.Click += (s, e) => {
            using (var b = new FolderBrowserDialog { Description = "Choose where to install. PopIn makes its own folder inside it.", SelectedPath = Path.GetDirectoryName(t.Text.Trim().Length > 3 && t.Text.IndexOfAny(Path.GetInvalidPathChars()) < 0 ? t.Text.Trim() : start) })
                if (b.ShowDialog(this) == DialogResult.OK) { t.Text = b.SelectedPath; try { t.Text = check(b.SelectedPath); } catch (Exception) { } } // the line underneath already says why not
        };
        return () => { var d = check(t.Text); t.Text = d; return d; };
    }
    /// <summary>work runs off the window's thread and returns the finished message; prepare reads and checks the fields first.</summary>
    protected void Button(string label, Func<Func<Action<string>, string>> prepare, bool closes = true) {
        var Go = new Button { Text = label, AutoSize = true, Padding = Pad(14, 4, 14, 4), Margin = Pad(3, 14, 3, 2) }; if (AcceptButton == null) AcceptButton = Go; grid.Controls.Add(Go); grid.Controls.Add(Message);
        Go.Click += async (s, e) => {
            if (Go.Text == "Close") { Close(); return; }
            grid.Enabled = false; Message.ForeColor = Quiet; bool done = false;
            try { var work = prepare(); Action<string> step = m => BeginInvoke((Action)(() => Message.Text = m)); var r = await Task.Run(() => work(step)); await Task.Delay(50); Message.ForeColor = Color.FromArgb(18, 110, 70); Message.Text = r; done = true; }
            catch (Exception x) { Message.ForeColor = Bad; Message.Text = x.GetBaseException().Message; }
            grid.Enabled = true; if (done && closes) Go.Text = "Close";
        };
    }
}
