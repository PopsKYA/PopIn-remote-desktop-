using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

sealed class AdminSetup : SetupForm {
    const string Id = "MyPCsAdmin", Name_ = "My PCs Admin", Rule = "My PCs Admin (this house only)", App = "PopIn.exe", OldApp = "My PCs.exe", Host = "MyPCsAdmin.exe", RunValue = "MyPCsAdminTray";
    const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", RunChoice = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; const int Port = 8420;
    public static Func<bool> PortBusy = () => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == Port); public static Action WaitUntilUp = Answering;
    public static string Data { get { return Path.Combine(Install.Folder(Environment.SpecialFolder.CommonApplicationData), Name_); } } // worked out each time, so tests can never reach the real one
    static readonly string Url = "http://localhost:" + Port;
    const string OnlineName = "PopIn Online Access", OldOnline = "My PCs Online Access"; // what versions before 1.2.0 called it
    const string Link = "PopIn.lnk"; static readonly string[] OldLinks = { "My PCs.lnk", "My PCs.url" }; // the first version made .url
    static string At(Environment.SpecialFolder f, string file) { return Path.Combine(Install.Folder(f), file); }
    static readonly Environment.SpecialFolder[] Places = { Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.CommonPrograms };

    AdminSetup() : base("Install PopIn Admin", "Installs the server and the admin page on this PC. The server starts with Windows, and this PC must be on for you to reach your other PCs. When it finishes, your browser opens so you can create your admin login.", version: Install.Version) {
        var old = Place.Where(Id, Name_); // an update starts from what is set now
        var folder = Folder(old ?? Install.ProgramFiles(Name_), s => Place.Check(s, Id, Name_), "Logins and settings always stay in " + Data + ".");
        var lan = Check("Let other PCs in this house connect to it", old == null || IsOpen(old));
        Note("This opens port " + Port + " in Windows Firewall, for your own network only. Windows must have that network set to Private.");
        var awake = Check("Keep this PC awake while plugged in", old == null || KeepAwake.IsSet(Id));
        var online = Check("Then set up free access from my phone and other houses", old == null && !Linked());
        Button("Install", () => { string dir = folder(); bool open = lan.Checked, stay = awake.Checked, next = online.Checked; return step => {
            var left = Put(dir, open, stay, step); var code = SetupCode(dir);
            Install.Browse(Path.Combine(dir, App)); Install.Browse(Url + (code == "" ? "" : "/#setup=" + code)); if (next) Process.Start(Online(dir));
            return (code == "" ? "Installed. Your existing admin login still works. Open \"PopIn\" from the desktop or the icon by the clock." : "Installed. Create your admin login in the browser window that just opened. If it asks for a setup code, type " + code + ". Later, open \"PopIn\" from the desktop or the icon by the clock.") + left;
        }; });
    }
    static string Online(string dir) { return Path.Combine(dir, OnlineName + ".exe"); }
    static bool Linked() { try { return Tailscale.Installed && Tailscale.IsOn; } catch (Exception) { return false; } }
    /// <summary>Whether that copy lets other PCs in the house in.</summary>
    static bool IsOpen(string dir) { var f = Path.Combine(dir, "listen.txt"); return !File.Exists(f) || File.ReadAllText(f).Trim() == "0.0.0.0"; }
    public static string Put(string dir, bool open, bool stay, Action<string> step) {
        Removal.Waiting = () => Tailscale.Exe; bool was = KeepAwake.IsSet(Id);
        // Accounts and keys: only Windows, administrators and the server's own limited account. Users may read one file, which says whether the server is on.
        return Place.WithData(Id, Name_, Data, true, Place.Rules(FileSystemRights.Modify, false), "status.json", "{}", () => Place.Put(Id, Name_, dir, Host, to => {
            step("Copying files..."); var zip = Path.Combine(to, "server.zip"); Install.Unpack("server.zip", zip);
            using (var z = ZipFile.OpenRead(zip)) foreach (var e in z.Entries.Where(e => e.Name != "")) { var f = Path.Combine(to, e.FullName); Directory.CreateDirectory(Path.GetDirectoryName(f)); e.ExtractToFile(f, true); }
            File.Delete(zip); Install.Unpack("online.exe", Online(to)); Install.Unpack("host.exe", Path.Combine(to, Host)); Install.Unpack("app.exe", Path.Combine(to, App));
            File.WriteAllText(Path.Combine(to, "listen.txt"), open ? "0.0.0.0" : "127.0.0.1"); step("Starting the server...");
        }, () => {
            if (PortBusy()) throw new Exception("Another program is using port " + Port + ". If it is the PopIn test server in a terminal, close that and try again.");
        }, d => Point(d, stay), d => Point(d, was)));
    }
    /// <summary>Aims Windows at one folder and starts the server from it. Shortcuts change last, once the server answers.</summary>
    static void Point(string dir, bool stay) {
        var run = "binPath= \"\\\"" + Path.Combine(dir, Host) + "\\\"\" start= auto obj= \"NT AUTHORITY\\LocalService\" DisplayName= \"" + Install.Shown(Name_) + "\"";
        Install.Sc("create " + Id + " " + run, false); Install.Sc("config " + Id + " " + run); // create does nothing when an older version is there
        Install.Sc("description " + Id + " \"The PopIn server and admin page.\""); Install.Sc("failure " + Id + " reset= 86400 actions= restart/5000/restart/5000/restart/60000");
        CloseFirewall(Place.All(Id, Name_));
        if (IsOpen(dir)) Install.Netsh("advfirewall firewall add rule name=\"" + Rule + "\" dir=in action=allow protocol=TCP localport=" + Port + " remoteip=localsubnet profile=private,domain program=\"" + Path.Combine(dir, "node.exe") + "\"");
        KeepAwake.Set(Id, stay); Install.Sc("start " + Id); WaitUntilUp();
        // Going back to an older version puts its own shortcuts back.
        bool now = File.Exists(Path.Combine(dir, App)), first = !now && !File.Exists(Path.Combine(dir, OldApp)); var app = Path.Combine(dir, now ? App : OldApp); var link = now ? Link : OldLinks[first ? 1 : 0];
        Install.StartMenu(now ? OnlineName : OldOnline, now ? Online(dir) : Path.Combine(dir, OldOnline + ".exe")); File.Delete(Install.StartMenuPath(now ? OldOnline : OnlineName));
        foreach (var f in Places) {
            if (first) File.WriteAllText(At(f, link), "[InternetShortcut]\r\nURL=" + Url + "\r\nIconFile=" + Path.Combine(dir, Host) + "\r\nIconIndex=0\r\n"); else Install.Link(At(f, link), app);
            foreach (var other in OldLinks.Concat(new[] { Link }).Where(l => l != link)) File.Delete(At(f, other));
        }
        using (var k = Install.Machine.CreateSubKey(RunKey)) if (first) k.DeleteValue(RunValue, false); else k.SetValue(RunValue, "\"" + app + "\" /tray");
    }
    /// <summary>Our own rule, and any that Windows made by itself for the server program.</summary>
    static void CloseFirewall(string[] dirs) {
        Install.Netsh("advfirewall firewall delete rule name=\"" + Rule + "\"", false); foreach (var d in dirs) Install.Netsh("advfirewall firewall delete rule name=all program=\"" + Path.Combine(d, "node.exe") + "\"", false);
    }
    static void Answering() {
        for (int i = 0; i < 40; i++) { try { using (var w = new WebClient()) { w.DownloadString(Url + "/"); return; } } catch (WebException) { Thread.Sleep(500); } }
        throw new Exception("The server did not start. Restart this PC and run the installer again.");
    }
    static string SetupCode(string dir) {
        Environment.SetEnvironmentVariable("DATA_DIR", Data); return Install.Run(Path.Combine(dir, "node.exe"), "\"" + Path.Combine(dir, @"src\main.js") + "\" setup-code").Trim();
    }
    public static void Remove(Removal r) {
        // The online tool may still be waiting for the owner to allow the link, and would then turn it on again.
        Removal.Waiting = () => Tailscale.Exe; foreach (var d in r.Dirs) Removal.Kill(p => Place.Same(p, Online(d)) || Place.Same(p, Path.Combine(d, OldOnline + ".exe")));
        try { var unsure = Tailscale.Unsure(); if (unsure != "") r.Also.Add(unsure); } catch (Exception) { } // the next step reports it when Tailscale cannot be asked
        r.Step("The online address in Tailscale. Connect or uninstall Tailscale first", Tailscale.Off, () => Tailscale.IsClean); if (KeepAwake.WasNever(Id)) r.Also.Add(KeepAwake.NeverNote);
        r.Service(Id);
        r.Step("The Windows Firewall rule", () => CloseFirewall(r.Dirs), () => !Install.RuleExists(Rule));
        r.Step("The sleep setting", () => KeepAwake.Off(Id), () => KeepAwake.IsOff(Id));
        r.Value("Starting with Windows", RunKey, RunValue); r.Value("The startup choice in Task Manager", RunChoice, RunValue);
        foreach (var f in Places) foreach (var l in OldLinks.Concat(new[] { Link })) r.File(At(f, l)); foreach (var o in new[] { OnlineName, OldOnline }) r.File(Install.StartMenuPath(o));
        foreach (var a in new[] { App, OldApp }) r.TrayEntry(@"\" + Name_ + @"\" + a); r.Folder(Data);
    }
    /// <summary>Tailscale has its own uninstaller and may be used for other things, so the owner decides.</summary>
    static void AskAboutTailscale() {
        if (Tailscale.Installed && MessageBox.Show("Tailscale is still on this PC. It is a separate program with its own uninstaller.\n\nIf you only used it for PopIn, you can remove it too. Open the list of installed apps now?", Install.Shown(Name_), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes) Install.Browse("ms-settings:appsfeatures");
    }
    [STAThread] static void Main(string[] args) {
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length > 0 && args[0] == "/uninstall") Removal.Run(Id, Name_, "Remove PopIn Admin and everything it stored?\n\nThis permanently deletes all logins, your PC list, approved devices and the connection log. You will not be able to reach any of your PCs.\n\nTo update instead, choose No and run the newer Admin Setup.", Remove, AskAboutTailscale); else Application.Run(new AdminSetup());
    }
}
