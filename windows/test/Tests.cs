using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

/// <summary>Installs and removes both programs in a made-up PC: a folder, a test key under the signed-in person, and stand-ins for Windows' tools. Each part runs in its own process with its own folder and key.</summary>
static class Tests {
    // Each run has its own key, so two can go on at once. A copy started by a test uses the same one.
    static readonly string Run_ = Environment.GetEnvironmentVariable("MYPCS_TESTRUN") ?? "-" + Process.GetCurrentProcess().Id;
    const string KeyName = @"Software\MyPCsUninstallTest", Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\", RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Policy = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
    const string Approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", EventLog_ = @"SYSTEM\CurrentControlSet\Services\EventLog\Application\", Tray = @"S-1-5-21-1\Control Panel\NotifyIconSettings";
    static string root, part; static int sleep = 1800, failed, passed; static readonly List<Process> started = new List<Process>(); static readonly Guid plan = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
    static string At(params string[] p) { return Path.Combine(new[] { root }.Concat(p).ToArray()); }
    static string AdminData { get { return At("ProgramData", "My PCs Admin"); } } static string UserData { get { return At("ProgramData", "My PCs User"); } }
    static string ProgramAdmin { get { return At("Program Files", "My PCs Admin"); } } static string ProgramUser { get { return At("Program Files", "My PCs User"); } }

    static void Is(string what, bool ok, string more = "") { if (ok) passed++; else failed++; Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what + (ok || more == "" ? "" : "\n        " + more.Replace("\n", "\n        "))); }
    static void Equal(string what, string[] a, string[] b) { Is(what, a.SequenceEqual(b), "gone: " + string.Join("; ", a.Except(b).Take(8)) + "\nnew: " + string.Join("; ", b.Except(a).Take(8))); }
    static string Fails(Action a) { try { a(); return ""; } catch (Exception e) { return e.GetBaseException().Message; } }
    static void Wait(Func<bool> until, int seconds) { for (var end = DateTime.UtcNow.AddSeconds(seconds); !until() && DateTime.UtcNow < end; ) Thread.Sleep(100); }

    static void Aim() {
        var key = Registry.CurrentUser.CreateSubKey(KeyName + "-" + part + Run_);
        Install.Machine = key.CreateSubKey("HKLM"); Removal.Users = key.CreateSubKey("HKU"); Install.Tools = At("tools"); Removal.RetryMs = 100; Place.Longest = 200; Place.Risky = d => false; // the made-up PC is in a folder people can rename
        Place.Admins = WindowsIdentity.GetCurrent().User; Tailscale.Exe = At("tools", "tailscale.exe");
        Install.Folder = f => f == Environment.SpecialFolder.ProgramFiles ? At("Program Files") : f == Environment.SpecialFolder.CommonApplicationData ? At("ProgramData") : f == Environment.SpecialFolder.CommonDesktopDirectory ? At("Users", "Public", "Desktop")
            : f == Environment.SpecialFolder.CommonPrograms ? At("Start") : f == Environment.SpecialFolder.Windows ? At("Windows") : f == Environment.SpecialFolder.UserProfile ? At("Users", "bob") : "?";
        KeepAwake.Active = () => plan; KeepAwake.Read = p => sleep; KeepAwake.Write = (p, s) => sleep = s; Install.AtRestart = f => File.AppendAllText(At("restart"), f + "\r\n"); AdminSetup.PortBusy = () => false; AdminSetup.WaitUntilUp = () => { }; UserSetup.WaitUntilOnline = () => { }; Wake.Look = id => new Wake.Net { Mac = "02:00:00:00:00:01", Subnet = "192.168.1.0/24" };
    }
    /// <summary>Stops everything unless all that can be written or deleted is inside our own folder and key.</summary>
    static void Safe() {
        var paths = new[] { AdminSetup.Data, Config.Dir, Install.Tools, Tailscale.Exe, Install.ProgramFiles("x"), Install.StartMenuPath("x"), Install.Folder(Environment.SpecialFolder.CommonDesktopDirectory) };
        if (paths.Any(p => !p.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) || !Install.Machine.Name.Contains("MyPCsUninstallTest-") || !Removal.Users.Name.Contains("MyPCsUninstallTest-")) { Console.WriteLine("  A path points outside the test folder: " + string.Join(", ", paths)); Environment.Exit(1); }
    }
    static void Set(string path, string name, object value) { using (var k = Install.Machine.CreateSubKey(path)) k.SetValue(name, value); }
    static object Get(string path, string name) { using (var k = Install.Machine.OpenSubKey(path)) return k == null ? null : k.GetValue(name); }
    static void Icon_(string number, string exe) { using (var k = Removal.Users.CreateSubKey(Tray + @"\" + number)) k.SetValue("ExecutablePath", exe); }
    /// <summary>What was on the PC before us, with names close to ours.</summary>
    static void Neighbours() {
        foreach (var d in new[] { "Program Files\\Other", "ProgramData\\Other", "ProgramData\\My PCs Admin 2", "Users\\Public\\Desktop", "Users\\bob", "Windows", "Start", "Games" }) Directory.CreateDirectory(At(d));
        File.Copy(At("tools", "sc.exe"), At("Program Files", "Other", "other.exe")); foreach (var f in new[] { @"ProgramData\Other\a.txt", @"ProgramData\My PCs Admin 2\a.txt", @"Users\Public\Desktop\Other.lnk", @"Users\Public\Desktop\My PCs notes.txt", @"Start\Other.lnk", @"Games\save.dat" }) File.WriteAllText(At(f), "keep");
        Set(Uninstall + "OtherApp", "DisplayName", "Other"); Set(RunKey, "Other", "other.exe"); Set(Approved, "Other", new byte[] { 2, 0 }); Set(Policy, "EnableLUA", 1); Set(EventLog_ + "Other", "a", "b");
        Icon_("1", @"C:\Other\PopIn.exe"); Icon_("2", @"C:\My PCs Admin\PopIn.exe.old"); File.WriteAllText(At("state", "rules"), "Other|c:\\other\\node.exe\r\nMy PCs Admin|c:\\x.exe\r\n"); File.WriteAllText(At("state", "tailscale"), "off\r\noff\r\n");
        const string card = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\0001"; Set(card, "NetCfgInstanceId", "{card}"); Set(card, "Characteristics", 0x84); Set(card, "*IfType", 6); Set(card, "*PhysicalMediaType", 14); Set(card, "DriverDesc", "Test Card"); Set(card, "*WakeOnMagicPacket", "0"); Set(card, "PnPCapabilities", 0x18);
        Set(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 1);
    }
    static string[] Snapshot() {
        var all = new List<string> { "sleep " + sleep };
        foreach (var d in Directory.GetDirectories(root, "*", SearchOption.AllDirectories)) all.Add(d + "\\");
        foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) all.Add(f + " " + (Path.GetFileName(f).StartsWith("Other") == false && f.EndsWith(".lnk") ? Target(f) : Convert.ToBase64String(System.Security.Cryptography.SHA1.Create().ComputeHash(File.ReadAllBytes(f))))); // a shortcut made again has a new date inside, so only where it leads counts
        Keys_(Install.Machine, all); Keys_(Removal.Users, all); all.Sort(StringComparer.Ordinal); return all.ToArray();
    }
    static void Keys_(RegistryKey k, List<string> all) {
        all.Add(k.Name); foreach (var n in k.GetValueNames()) { var v = k.GetValue(n); all.Add(k.Name + " | " + n + " = " + k.GetValueKind(n) + " " + (v is byte[] ? BitConverter.ToString((byte[])v) : v is string[] ? string.Join(",", (string[])v) : v)); }
        foreach (var n in k.GetSubKeyNames()) using (var s = k.OpenSubKey(n)) Keys_(s, all);
    }
    static string PutAdmin(string dir) { return AdminSetup.Put(Place.Check(dir, "MyPCsAdmin", "My PCs Admin"), true, true, s => { }); }
    /// <summary>Turns what was just installed into what an older version left: 1.0.0 with web shortcuts only, or 1.1.0 with the program under its first name.</summary>
    static void Older(string dir, bool first) {
        File.Move(Path.Combine(dir, "PopIn Online Access.exe"), Path.Combine(dir, "My PCs Online Access.exe")); if (first) File.Delete(Path.Combine(dir, "PopIn.exe")); else File.Move(Path.Combine(dir, "PopIn.exe"), Path.Combine(dir, "My PCs.exe"));
        File.Delete(At("Start", "PopIn Online Access.lnk")); Install.StartMenu("My PCs Online Access", Path.Combine(dir, "My PCs Online Access.exe"));
        foreach (var f in new[] { At("Users", "Public", "Desktop"), At("Start") }) {
            File.Delete(Path.Combine(f, "PopIn.lnk")); if (first) File.WriteAllText(Path.Combine(f, "My PCs.url"), "[InternetShortcut]\r\nURL=http://localhost:8420\r\nIconFile=" + Path.Combine(dir, "MyPCsAdmin.exe") + "\r\nIconIndex=0\r\n"); else Install.Link(Path.Combine(f, "My PCs.lnk"), Path.Combine(dir, "My PCs.exe"));
        }
        using (var k = Install.Machine.OpenSubKey(RunKey, true)) if (first) k.DeleteValue("MyPCsAdminTray"); else k.SetValue("MyPCsAdminTray", "\"" + Path.Combine(dir, "My PCs.exe") + "\" /tray");
        Set(Uninstall + "MyPCsAdmin", "DisplayVersion", first ? "1.0.0" : "1.1.0"); Set(Uninstall + "MyPCsAdmin", "DisplayName", "My PCs Admin");
    }
    /// <summary>Nothing with the old name is left where people look.</summary>
    static bool Renamed(string dir) { return !new[] { At("Start"), At("Users", "Public", "Desktop") }.SelectMany(f => Directory.GetFiles(f, "My PCs*")).Any(f => !f.EndsWith("notes.txt")) && !Directory.GetFiles(dir, "My PCs*").Any() && (string)Get(Uninstall + "MyPCsAdmin", "DisplayName") == "PopIn Admin" && Place.Same(Target(At("Start", "PopIn.lnk")), Path.Combine(dir, "PopIn.exe")) && ((string)Get(RunKey, "MyPCsAdminTray")).Contains("PopIn.exe"); }
    static string PutUser(string dir) { return PutUser(dir, () => Login("a")); }
    static string PutUser(string dir, Func<Config> signIn) { return UserSetup.Put(Place.Check(dir, "MyPCsUser", "My PCs User"), true, signIn, s => { }) + (UserSetup.TurnOn(true).Contains("could not") ? "wake failed" : ""); }
    static Config Login(string key) { return new Config { Server = "http://192.168.1.20:8420", Name = "Kid's PC", TicketKey = "t", PcId = 3, Key = Encoding.ASCII.GetBytes(key), Salt = new byte[] { 1 }, PasswordKey = new byte[] { 2 } }; }
    static string Key_() { return Encoding.ASCII.GetString(Config.Load().Key); }
    /// <summary>What Windows and Tailscale add by themselves while the programs are used.</summary>
    static void UseAdmin(string dir) {
        Set(EventLog_ + "MyPCsAdmin", "EventMessageFile", "x"); Set(Approved, "MyPCsAdminTray", new byte[] { 3, 0 }); Icon_("8", @"{6D809377-6AF0-444B-8957-A3773F02200E}\My PCs Admin\My PCs.exe"); Icon_("9", Path.Combine(dir, "PopIn.exe"));
        File.AppendAllText(At("state", "rules"), "node.exe|" + Path.Combine(dir, "node.exe") + "\r\n"); File.WriteAllText(Path.Combine(AdminData, "my-pcs.db"), "logins"); Tailscale.On(s => { });
    }
    static void UseUser(string dir) { Set(EventLog_ + "MyPCsUser", "EventMessageFile", "x"); Icon_("10", Path.Combine(dir, "MyPCsUser.exe")); }
    static Removal RemoveAdmin() { var r = new Removal(Place.All("MyPCsAdmin", "My PCs Admin")); r.All("MyPCsAdmin", "My PCs Admin", AdminSetup.Remove); return r; }
    static Removal RemoveUser() { var r = new Removal(Place.All("MyPCsUser", "My PCs User")); r.All("MyPCsUser", "My PCs User", UserSetup.Remove); return r; }
    static void Finish(Removal r, string dir) {
        Is("its folder is gone at once, only the uninstaller's own file waits next to it", !Directory.Exists(dir) && r.Gone != null && Directory.GetFiles(Path.GetDirectoryName(dir), "My PCs*.tmp").SequenceEqual(new[] { r.Gone }), r.Gone ?? "no file");
        if (r.Gone == null) return; Install.DeleteLater(r.Gone); Wait(() => !File.Exists(r.Gone), 10); Is("then that goes too", !File.Exists(r.Gone));
    }
    static Process Open(string exe) { var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root }); started.Add(p); return p; }
    static string Left(Removal r) { return string.Join("\n", r.Left); }
    static string Target(string lnk) { var l = (IShellLink)new ShellLink(); ((IPersistFile)l).Load(lnk, 0); var s = new StringBuilder(300); l.GetPath(s, 300, IntPtr.Zero, 0); return s.ToString(); }
    static string[] Service(string id) { var f = At("state", "service " + id); return File.Exists(f) ? File.ReadAllLines(f) : new[] { "", "", "" }; }

    static void AdminFirst() {
        var before = Snapshot(); PutAdmin(ProgramAdmin); PutUser(ProgramUser); UseAdmin(ProgramAdmin); UseUser(ProgramUser);
        Is("sleep is off while installed", sleep == 0); Is("Ctrl+Alt+Del is allowed", (int)Get(Policy, "SoftwareSASGeneration") == 1);
        Is("the PC can be woken and Fast Startup is off", Wake.List().Single().Magic && !Wake.FastStartup() && File.Exists(At("state", "armed")));
        Is("starts with Windows", (string)Get(RunKey, "MyPCsAdminTray") == "\"" + Path.Combine(ProgramAdmin, "PopIn.exe") + "\" /tray");
        Is("server runs with the limited account", Service("MyPCsAdmin")[2] == @"NT AUTHORITY\LocalService" && Service("MyPCsAdmin")[1] == "\"" + Path.Combine(ProgramAdmin, "MyPCsAdmin.exe") + "\"", Service("MyPCsAdmin")[1]);
        Is("user service runs with --service", Service("MyPCsUser")[1] == "\"" + Path.Combine(ProgramUser, "MyPCsUser.exe") + "\" --service", Service("MyPCsUser")[1]);
        Is("shortcuts open the new program", new[] { At("Users", "Public", "Desktop", "PopIn.lnk"), At("Start", "PopIn.lnk") }.All(f => Place.Same(Target(f), Path.Combine(ProgramAdmin, "PopIn.exe"))) && Place.Same(Target(At("Start", "PopIn Online Access.lnk")), Path.Combine(ProgramAdmin, "PopIn Online Access.exe")));
        var ours = new[] { Open(Path.Combine(ProgramAdmin, "PopIn.exe")), Open(Path.Combine(ProgramAdmin, "node.exe")) }; var others = new[] { Open(Path.Combine(ProgramUser, "MyPCsUser.exe")), Open(At("Program Files", "Other", "other.exe")) };
        var r = RemoveAdmin(); Is("Admin removed", r.Left.Count == 0, Left(r)); Finish(r, ProgramAdmin);
        Is("its programs were closed", ours.All(p => p.HasExited)); Is("other programs were left running", others.All(p => !p.HasExited));
        Is("sleep stays off for My PCs User", sleep == 0); Is("My PCs User is untouched", File.Exists(Path.Combine(ProgramUser, "MyPCsUser.exe")) && File.Exists(Path.Combine(UserData, "config.dat")) && Service("MyPCsUser")[0] == "RUNNING"); others[1].Kill(); others[1].WaitForExit();
        r = RemoveUser(); Is("User removed", r.Left.Count == 0, Left(r)); Finish(r, ProgramUser); Is("its program was closed", others[0].HasExited);
        Equal("folders, registry, firewall, Tailscale and sleep are exactly as before", before, Snapshot());
    }
    static void UserFirst() {
        Set(Policy, "SoftwareSASGeneration", 2); File.WriteAllText(At("state", "tailscale"), "off\r\non\r\n"); Directory.CreateDirectory(At("Игры & more")); // Tailscale was already unattended
        var before = Snapshot(); string a = At("Игры & more", "My PCs Admin"), u = At("Games", "My PCs User"); PutUser(At("Games")); PutAdmin(At("Игры & more")); UseAdmin(a); UseUser(u);
        Is("shortcut works in a folder with another alphabet", Place.Same(Target(At("Start", "PopIn.lnk")), Path.Combine(a, "PopIn.exe")), Target(At("Start", "PopIn.lnk"))); Is("Ctrl+Alt+Del keeps the old value too", (int)Get(Policy, "SoftwareSASGeneration") == 3);
        var r = RemoveUser(); Is("User removed", r.Left.Count == 0, Left(r)); Finish(r, u); Is("Ctrl+Alt+Del went back to 2", (int)Get(Policy, "SoftwareSASGeneration") == 2); Is("sleep stays off for My PCs Admin", sleep == 0);
        r = RemoveAdmin(); Is("Admin removed", r.Left.Count == 0, Left(r)); Finish(r, a);
        Equal("folders, registry, firewall, Tailscale and sleep are exactly as before", before, Snapshot());
        PutUser(ProgramUser); sleep = 600; RemoveUser(); Is("a sleep time the owner chose later is kept", sleep == 600);
    }
    static void Trouble() {
        var before = Snapshot(); PutAdmin(ProgramAdmin); UseAdmin(ProgramAdmin); File.WriteAllText(At("state", "down"), ""); Removal r;
        using (File.Open(Path.Combine(ProgramAdmin, "web", "page.html"), FileMode.Open, FileAccess.Read, FileShare.None)) r = RemoveAdmin();
        Is("Tailscale and the locked file are reported, nothing else", r.Left.Count == 2 && r.Left[0].Contains("Tailscale") && r.Left[1].StartsWith("Files in"), Left(r));
        Is("everything else is gone", !Directory.Exists(AdminData) && Service("MyPCsAdmin")[0] == "" && Get(RunKey, "MyPCsAdminTray") == null && !File.Exists(At("Start", "PopIn.lnk")) && sleep == 1800 && !File.ReadAllText(At("state", "rules")).Contains("My PCs Admin (") && !File.Exists(Path.Combine(ProgramAdmin, "node.exe")));
        Is("the entry in Windows Settings stays", Place.Where("MyPCsAdmin", "My PCs Admin") == ProgramAdmin && File.Exists(Path.Combine(ProgramAdmin, "uninstall.exe"))); Is("Tailscale is still to do", File.ReadAllLines(At("state", "tailscale")).SequenceEqual(new[] { "on", "on" }));
        File.Delete(At("state", "down")); r = RemoveAdmin(); Is("the second run finishes", r.Left.Count == 0, Left(r)); Finish(r, ProgramAdmin); Is("Tailscale's own setting is back", File.ReadAllLines(At("state", "tailscale")).SequenceEqual(new[] { "off", "off" }));
        Equal("everything is exactly as before", before, Snapshot());
        PutUser(ProgramUser); Set(Uninstall + "MyPCsUser", "InstallLocation", At("Games")); r = new Removal(At("Games")); r.All("MyPCsUser", "My PCs User", UserSetup.Remove);
        Is("a wrong folder in the registry is never deleted", File.Exists(At("Games", "save.dat")) && r.Left.Count == 1 && Place.Where("MyPCsUser", "My PCs User") == null, Left(r)); Is("and nothing was half removed", Service("MyPCsUser")[0] == "RUNNING");
        var say = Removal.Say; string said = ""; Removal.Say = (text, n, b, i) => { said += text; return DialogResult.Yes; }; Removal.Run("MyPCsUser", "My PCs User", "Remove?", UserSetup.Remove); Removal.Say = say;
        Is("the uninstaller then says to run Setup again, and stops", said.Contains("nothing was removed") && !said.Contains("Remove?") && Service("MyPCsUser")[0] == "RUNNING", said);
        PutUser(ProgramUser); Is("installing again repairs that", Place.Where("MyPCsUser", "My PCs User") == ProgramUser && RemoveUser().Left.Count == 0);
    }
    static void Self() {
        PutUser(ProgramUser); var un = Path.Combine(ProgramUser, "uninstall.exe"); var p = Process.Start(new ProcessStartInfo(un, "/self " + part + " \"" + root + "\"") { UseShellExecute = false, WorkingDirectory = root }); started.Add(p);
        Wait(() => File.Exists(At("said")), 20); Thread.Sleep(7000); Is("the uninstaller's last message is still open", !p.HasExited); Is("the rest is gone", !File.Exists(Path.Combine(ProgramUser, "MyPCsUser.exe")) && Get(Uninstall + "MyPCsUser", "DisplayName") == null);
        Is("it asked, then said it was done", File.ReadAllLines(At("said")).Length == 2 && File.ReadAllText(At("said")).Contains("was removed"), File.ReadAllText(At("said")));
        p.WaitForExit(10000); Wait(() => Directory.GetFiles(At("Program Files"), "*.tmp").Length == 0, 10); Is("its own file goes after it closes", !Directory.Exists(ProgramUser) && Directory.GetFiles(At("Program Files"), "*.tmp").Length == 0); Is("Windows was also told to delete it at a restart, under a name nobody uses again", File.ReadAllText(At("restart")).Contains(".tmp") && !File.ReadAllText(At("restart")).Contains("uninstall.exe"));
    }
    /// <summary>Runs as the real uninstall.exe, with its last message left open for 8 seconds.</summary>
    static void SelfUninstall() {
        Removal.Say = (text, name, buttons, icon) => { File.AppendAllText(At("said"), text.Replace("\n", " ") + "\r\n"); return DialogResult.Yes; };
        Removal.Run("MyPCsUser", "My PCs User", "Remove?", UserSetup.Remove); Thread.Sleep(8000);
    }
    static void Choosing() {
        Func<string, string> check = s => Place.Check(s, "MyPCsAdmin", "My PCs Admin"); Action<string, string, string> no = (what, path, why) => { var m = Fails(() => check(path)); Is("refuses " + what, m.Contains(why), path + " -> " + (m == "" ? "accepted" : m)); };
        Is("adds our name", check(At("Games")) == At("Games", "My PCs Admin")); Is("adds it once", check(At("Games", "My PCs Admin")) == At("Games", "My PCs Admin")); Is("tidies what was typed", check(" \"" + At("Games").ToLowerInvariant().Replace('\\', '/') + "/\" ") == At("Games", "My PCs Admin"));
        Directory.CreateDirectory(At("Games", "My PCs Admin")); Is("an empty folder with our name is fine", check(At("Games")) == At("Games", "My PCs Admin")); File.WriteAllText(At("Games", "My PCs Admin", "mine.txt"), "keep");
        no("a folder with other files", At("Games"), "already has other files"); Is("installing there anyway stops", Fails(() => AdminSetup.Put(At("Games", "My PCs Admin"), true, true, s => { })) != ""); Is("and the other files are untouched", File.ReadAllText(At("Games", "My PCs Admin", "mine.txt")) == "keep" && Directory.GetFiles(At("Games", "My PCs Admin")).Length == 1 && !Directory.Exists(AdminData));
        File.Delete(At("Games", "My PCs Admin", "mine.txt")); File.Copy(At("tools", "sc.exe"), At("Games", "My PCs Admin", "uninstall.exe")); no("another program's uninstall.exe", At("Games"), "already has other files");
        File.Copy(Application.ExecutablePath, At("Games", "My PCs Admin", "uninstall.exe"), true); Is("our own uninstaller left behind is fine", check(At("Games")) == At("Games", "My PCs Admin")); File.WriteAllText(At("Games", "My PCs Admin", "mine.txt"), "keep"); no("that with something else next to it", At("Games"), "already has other files");
        foreach (var b in new[] { 7, 4 }) { Place.Bus = x => b; no("a disk plugged in from outside, " + b, At("Program Files"), "plugged in from outside"); } Place.Bus = Place_Bus; Is("this PC's own disk says how it is connected", Place.Bus(Path.GetPathRoot(Environment.SystemDirectory)) > 0);
        Directory.CreateDirectory(At("Real")); Install.Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c mklink /j \"" + At("Link") + "\" \"" + At("Real") + "\""); no("a junction", At("Link"), "link"); Directory.CreateDirectory(At("Real", "In")); no("a folder inside a junction", At("Link", "In"), "link");
        Install.Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c mklink /j \"" + At("Real", "My PCs Admin") + "\" \"" + At("Games") + "\""); no("a junction with our name", At("Real"), "link"); Is("and never deletes through one", !Place.IsOurs(At("Real", "My PCs Admin"), "My PCs Admin")); Directory.Delete(At("Real", "My PCs Admin")); Directory.Delete(At("Link"));
        no("a relative path", "Games", "whole folder"); no("a drive without a slash", "C:Games", "whole folder"); no("nothing", "", "whole folder"); no("a network folder", @"\\server\share", "network"); no("a network folder with slashes", "//server/share", "network"); no("a device path", @"\\?\C:\Games", "network");
        no("bad characters", root + "\\Ga|mes", "cannot use"); no("a second colon", root + "\\Games:x", "cannot use"); no("a percent sign", At("%TEMP%"), "without %"); no("a missing folder", At("Nowhere"), "does not exist"); no("a file", At("Games", "save.dat"), "does not exist"); File.WriteAllText(At("Windows", "My PCs Admin"), ""); Directory.CreateDirectory(At("Plain")); File.WriteAllText(At("Plain", "My PCs Admin"), ""); no("a file with our name", At("Plain"), "already a file");
        no("the Users folder", At("Users"), "Users folder"); no("someone's own folder", At("Users", "bob"), "Users folder"); no("the Windows folder", At("Windows"), "Windows folder"); no("ProgramData", At("ProgramData"), "ProgramData"); no("a way around with ..", At("Games", "..", "Windows"), "Windows folder");
        Directory.CreateDirectory(ProgramUser); no("a folder inside My PCs User", ProgramUser, "not inside a My PCs folder"); var kind = Place.Kind; var format = Place.Format;
        foreach (var k in new[] { DriveType.Network, DriveType.Removable, DriveType.CDRom, DriveType.NoRootDirectory, DriveType.Ram }) { Place.Kind = r => k; no("a drive that is " + k, At("Games"), "drive inside this PC"); } Place.Kind = kind;
        foreach (var f in new[] { "FAT32", "exFAT" }) { Place.Format = r => f; no("a drive that is " + f, At("Real"), f); } Place.Format = r => "ReFS"; Is("ReFS is fine", Fails(() => check(At("Real"))) == ""); Place.Format = r => { throw new IOException(); }; no("a drive that cannot be read", At("Real"), "cannot read"); Place.Format = format;
        var letter = "ZYXWVUT".Select(c => c + ":").FirstOrDefault(d => !Directory.Exists(d + "\\")); var subst = Path.Combine(Environment.SystemDirectory, "subst.exe");
        if (letter != null) { Install.Run(subst, letter + " \"" + At("Real") + "\""); try { no("a drive letter that stands for a folder", letter + "\\", "another name"); } finally { Install.Run(subst, letter + " /d"); } }
        Place.Longest = 100; no("a very long name", At(new string('x', 60)), "does not exist"); Directory.CreateDirectory(At(new string('x', 60))); no("a very long name", At(new string('x', 60)), "too long"); Place.Longest = 200;
        // The real folders of this PC. Only looked at, never written to.
        var fake = Install.Folder; Install.Folder = Environment.GetFolderPath; Place.Longest = 100; var c0 = Path.GetPathRoot(Environment.SystemDirectory);
        no("the real Users folder", c0 + "Users", "Users folder"); no("this person's real folder", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Users folder"); no("the real System32", Environment.SystemDirectory, "Windows folder"); no("the real ProgramData", c0 + "ProgramData", "ProgramData");
        Is("the start of a drive is fine", Place.Check(c0, "MyPCsTest", "My PCs User") == c0 + "My PCs User"); Is("Program Files is not risky", !Place.IsRisky(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "My PCs User"))); Install.Folder = fake; Place.Longest = 200;
        Place.Risky = Place.IsRisky; no("a folder that people can rename", At("Real"), "could swap"); Place.Risky = d => { throw new UnauthorizedAccessException(); }; no("a folder whose rights cannot be read", At("Real"), "could swap"); Place.Risky = d => false; Is("installs protect with the real Administrators group", new SecurityIdentifier("S-1-5-32-544") == realAdmins);

        PutAdmin(At("Real")); var dir = At("Real", "My PCs Admin"); var a = Directory.GetAccessControl(dir);
        Func<FileSystemSecurity, string> rules = s => string.Join(", ", s.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(r => r.IdentityReference.Value.Replace(Place.Admins.Value, "admins") + "=" + r.FileSystemRights + (r.AccessControlType == AccessControlType.Allow ? "" : "!")).OrderBy(s2 => s2, StringComparer.Ordinal));
        const string full = "S-1-5-18=FullControl, S-1-5-19=ReadAndExecute, Synchronize, S-1-5-32-545=ReadAndExecute, Synchronize, admins=FullControl";
        Is("program folder: Windows and administrators all, others read and run", rules(a) == full && a.AreAccessRulesProtected, rules(a)); Is("owned by administrators", a.GetOwner(typeof(SecurityIdentifier)).Equals(Place.Admins));
        Is("every file and folder in it is the same", Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).All(f => rules(Directory.Exists(f) ? (FileSystemSecurity)Directory.GetAccessControl(f) : File.GetAccessControl(f)) == full));
        const string closed = "S-1-5-18=FullControl, S-1-5-19=Modify, Synchronize, admins=FullControl"; Is("logins: nothing for users", rules(Directory.GetAccessControl(AdminData)) == closed, rules(Directory.GetAccessControl(AdminData)));
        File.WriteAllText(Path.Combine(AdminData, "my-pcs.db"), ""); Is("a new file there is closed to users", rules(File.GetAccessControl(Path.Combine(AdminData, "my-pcs.db"))) == closed);
        var st = Path.Combine(AdminData, "status.json"); Is("users may read status.json only", rules(File.GetAccessControl(st)) == "S-1-5-18=FullControl, S-1-5-19=Modify, Synchronize, S-1-5-32-545=Read, Synchronize, admins=FullControl", rules(File.GetAccessControl(st)));
        File.WriteAllText(st, "{\"pcs\":1}"); PutAdmin(At("Real")); Is("an update keeps status.json", File.ReadAllText(st) == "{\"pcs\":1}" && rules(File.GetAccessControl(st)).Contains("S-1-5-32-545=Read,"));
    }
    static readonly SecurityIdentifier realAdmins = Place.Admins; static readonly Func<string, int> Place_Bus = Place.Bus;
    static void Moving() {
        var before = Snapshot(); string b = At("Games", "My PCs Admin"), url = At("Users", "Public", "Desktop", "My PCs.url");
        PutAdmin(ProgramAdmin); Older(ProgramAdmin, true); // now it looks like the older version
        UseAdmin(ProgramAdmin); int times = 0; AdminSetup.WaitUntilUp = () => { if (times++ == 0) throw new Exception("The server did not start."); };
        var m = Fails(() => PutAdmin(At("Games"))); Is("a move that fails says so", m.Contains("did not start") && m.Contains("still runs from " + ProgramAdmin), m);
        Is("the old one is running again", Service("MyPCsAdmin")[0] == "RUNNING" && Service("MyPCsAdmin")[1].Contains(ProgramAdmin) && Place.Where("MyPCsAdmin", "My PCs Admin") == ProgramAdmin); Is("the new folder is gone, its neighbours are not", !Directory.Exists(b) && File.Exists(At("Games", "save.dat")) && Place.All("MyPCsAdmin", "My PCs Admin").Length == 1);
        Is("the old shortcut still works", File.Exists(url) && !File.Exists(At("Start", "PopIn.lnk"))); Is("the firewall points at the old one", File.ReadAllText(At("state", "rules")).Contains("(this house only)|" + ProgramAdmin));
        var tray = Open(Path.Combine(ProgramAdmin, "node.exe")); m = PutAdmin(At("Games")); Is("the move works the next time", m == "" && !Directory.Exists(ProgramAdmin) && File.Exists(Path.Combine(b, "PopIn.exe")), m); Is("the old copy was closed", tray.HasExited);
        Is("Windows points at the new folder everywhere", Service("MyPCsAdmin")[1] == "\"" + Path.Combine(b, "MyPCsAdmin.exe") + "\"" && Place.Same(Target(At("Start", "PopIn.lnk")), Path.Combine(b, "PopIn.exe")) && Place.Same(Target(At("Start", "PopIn Online Access.lnk")), Path.Combine(b, "PopIn Online Access.exe")) && ((string)Get(RunKey, "MyPCsAdminTray")).Contains(b)
            && (string)Get(Uninstall + "MyPCsAdmin", "UninstallString") == "\"" + Path.Combine(b, "uninstall.exe") + "\" /uninstall" && ((string)Get(Uninstall + "MyPCsAdmin", "DisplayIcon")).StartsWith(b) && File.ReadAllText(At("state", "rules")).Contains("(this house only)|" + b) && !File.ReadAllText(At("state", "rules")).Contains(ProgramAdmin));
        Is("the old .url shortcuts are gone", !File.Exists(url) && !File.Exists(At("Start", "My PCs.url"))); Is("logins stay", File.ReadAllText(Path.Combine(AdminData, "my-pcs.db")) == "logins");
        string c = At("Real", "My PCs Admin"); Directory.CreateDirectory(At("Real")); using (File.Open(Path.Combine(b, "node.exe"), FileMode.Open, FileAccess.Read, FileShare.Read)) m = PutAdmin(At("Real"));
        Is("a file in use in the old folder is reported and remembered", m.Contains(b) && Place.All("MyPCsAdmin", "My PCs Admin").SequenceEqual(new[] { c, b }), m); var r = RemoveAdmin(); Is("uninstalling then removes both folders", r.Left.Count == 0 && !Directory.Exists(b), Left(r)); Finish(r, c); Directory.Delete(At("Real"));
        Equal("everything is exactly as before", before, Snapshot());

        PutUser(ProgramUser); File.WriteAllText(At("state", "refuse"), "config MyPCsUser binPath= \"" + At("Games")); m = Fails(() => PutUser(At("Games"))); Is("a refused service change goes back too", m.Contains("still runs from " + ProgramUser) && Service("MyPCsUser")[1].Contains(ProgramUser), m); File.Delete(At("state", "refuse"));
        Is("My PCs User moves", PutUser(At("Games")) == "" && !Directory.Exists(ProgramUser) && Service("MyPCsUser")[1].Contains(At("Games")) && Key_() == "a"); r = RemoveUser(); Is("and is removed", r.Left.Count == 0, Left(r)); Finish(r, At("Games", "My PCs User"));
        Equal("everything is exactly as before again", before, Snapshot());
    }
    static string Ticks(Type type) {
        using (var f = (Form)Activator.CreateInstance(type, true)) return string.Join(", ", Every(f).OfType<CheckBox>().Select(c => c.Text.Split(' ')[0] + (c.Checked ? "+" : "-")).Concat(Every(f).OfType<TextBox>().Where(t => !t.Enabled || t.Text == Login("").Name || t.Text == Login("").Server).Select(t => (t.Enabled ? "" : "grey:") + t.Text)));
    }
    static string Uninstall_(string id, string name, Action<Removal> work) { string said = ""; var say = Removal.Say; Removal.Say = (text, n, b, i) => { said += text + "\n"; return DialogResult.Yes; }; Removal.Run(id, name, "Remove?", work); Removal.Say = say; Wait(() => Directory.GetFiles(At("Program Files"), "*.tmp").Length == 0, 10); return said; }
    static void Updating() {
        var before = Snapshot(); string m, victim = At("Games", "My PCs Admin");
        // Folders somebody else put in ProgramData.
        Action<string, Action> stops = (what, put) => { var was = Snapshot(); m = Fails(put); Is("stops at " + what + ", and changes nothing", m.Contains("was not made by PopIn") && was.SequenceEqual(Snapshot()), m); };
        Directory.CreateDirectory(AdminData); Directory.CreateDirectory(UserData); var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null); var owner = Place.Owner;
        Place.Owner = f => users; stops("a planted Admin folder", () => PutAdmin(ProgramAdmin)); stops("a planted User folder", () => PutUser(ProgramUser)); Place.Owner = owner;
        File.WriteAllText(Path.Combine(AdminData, "my-pcs.db"), "x"); Place.Owner = f => f.EndsWith(".db") ? users : owner(f); stops("a planted file", () => PutAdmin(ProgramAdmin)); Place.Owner = owner; Directory.Delete(AdminData, true); Directory.Delete(UserData);
        Directory.CreateDirectory(At("Trap")); File.WriteAllText(At("Trap", "a.txt"), "keep"); var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe"); foreach (var d in new[] { AdminData, UserData }) Install.Run(cmd, "/c mklink /j \"" + d + "\" \"" + At("Trap") + "\"");
        stops("a link for the Admin data", () => PutAdmin(ProgramAdmin)); stops("a link for the User data", () => PutUser(ProgramUser)); Directory.Delete(AdminData); Directory.Delete(UserData); Directory.Delete(At("Trap"), true);
        // A first install that cannot go ahead leaves nothing behind.
        m = Fails(() => PutUser(ProgramUser, () => { throw new Exception("Wrong password."); })); Is("a wrong login says so", m == "Wrong password.", m); Equal("and leaves nothing behind", before, Snapshot());
        AdminSetup.PortBusy = () => true; m = Fails(() => PutAdmin(ProgramAdmin)); AdminSetup.PortBusy = () => false; Is("a busy port says so", m.Contains("using port"), m); Equal("and leaves nothing behind either", before, Snapshot());
        Is("a first install has everything ticked", Ticks(typeof(AdminSetup)) == "Let+, Keep+, Then+" && Ticks(typeof(UserSetup)) == "Keep+, Let+", Ticks(typeof(AdminSetup)) + " / " + Ticks(typeof(UserSetup)));
        File.WriteAllText(At("state", "tailscale"), "on\r\non\r\n"); Is("except online access that is on already", Ticks(typeof(AdminSetup)) == "Let+, Keep+, Then-"); File.WriteAllText(At("state", "tailscale"), "off\r\noff\r\n");

        // Updates in the same folder that fail.
        PutAdmin(ProgramAdmin); PutUser(ProgramUser); File.WriteAllText(Path.Combine(AdminData, "my-pcs.db"), "logins"); File.WriteAllText(Path.Combine(ProgramAdmin, "src", "main.js"), "the old version"); File.WriteAllText(Path.Combine(ProgramAdmin, "only-old.txt"), ""); Older(ProgramAdmin, true); var old = Snapshot(); int times = 0;
        Action<string, string, Action> undone = (what, why, put) => { m = Fails(put); Is(what + ": says what happened", m.Contains(why) && (m.Contains("still runs from " + ProgramAdmin) || m.Contains("put back and is running again")), m); Equal("  and every file, setting and the running server are as they were", old, Snapshot()); };
        Action other = () => AdminSetup.Put(ProgramAdmin, false, false, s => { });
        AdminSetup.WaitUntilUp = () => { if (times++ == 0) throw new Exception("The server did not start."); }; undone("the new server does not answer", "did not start", other); AdminSetup.WaitUntilUp = () => { };
        AdminSetup.PortBusy = () => true; undone("the port is taken", "using port", other); AdminSetup.PortBusy = () => false;
        foreach (var f in new[] { @"web\page.html", "package.json", "node.exe" }) using (File.Open(Path.Combine(ProgramAdmin, f), FileMode.Open, FileAccess.Read, FileShare.Read)) undone("a file is in use, " + f, "", other);
        undone("copying fails", "disk is full", () => AdminSetup.Put(ProgramAdmin, false, false, s => { if (s.StartsWith("Copying")) throw new IOException("The disk is full."); }));
        // A move that is refused must not take someone else's files with it.
        Directory.CreateDirectory(victim); File.WriteAllText(Path.Combine(victim, "mine.txt"), "keep"); m = Fails(() => AdminSetup.Put(victim, true, true, s => { })); Is("a refused move leaves other people's files alone", File.ReadAllText(Path.Combine(victim, "mine.txt")) == "keep" && m.Contains("still runs from " + ProgramAdmin), m); Directory.Delete(victim, true); Equal("  and the installed copy too", old, Snapshot());

        // From both older versions, forwards and back.
        foreach (var first in new[] { true, false }) {
            PutAdmin(ProgramAdmin); Older(ProgramAdmin, first); var v = first ? "1.0.0" : "1.1.0"; old = Snapshot(); times = 0; AdminSetup.WaitUntilUp = () => { if (times++ == 0) throw new Exception("The server did not start."); };
            m = Fails(() => PutAdmin(ProgramAdmin)); AdminSetup.WaitUntilUp = () => { }; Equal("a failed update puts " + v + " back exactly, with its old name", old, Snapshot());
            Is("updating " + v + " works and only the new name is left", PutAdmin(ProgramAdmin) == "" && Renamed(ProgramAdmin) && File.ReadAllText(Path.Combine(AdminData, "my-pcs.db")) == "logins");
        }
        // My PCs User: was reachable, so an update that does not come online is undone; one that was offline before is not held up.
        int asked = 0; UserSetup.WaitUntilOnline = () => { asked++; Is("the old status is forgotten first", File.ReadAllText(Config.StatusPath) == "offline"); throw new Exception("could not connect"); };
        PutUser(ProgramUser); Is("no waiting for a PC that was not online", asked == 0); File.WriteAllText(Config.StatusPath, "online\n\nPC\nserver"); m = Fails(() => PutUser(ProgramUser, null)); Is("an update that does not come online is undone", asked == 1 && m.Contains("could not connect") && m.Contains("put back and is running again") && Service("MyPCsUser")[0] == "RUNNING", m); UserSetup.WaitUntilOnline = () => { }; File.WriteAllText(Config.StatusPath, "offline");
        // The new key is safe before anything else can fail, and a login that is refused changes nothing.
        m = Fails(() => PutUser(ProgramUser, () => { throw new Exception("Wrong username or password."); })); Is("a refused login changes nothing", m.Contains("Nothing was changed") && Key_() == "a" && Service("MyPCsUser")[0] == "RUNNING", m);
        File.WriteAllText(At("state", "refuse"), "config MyPCsUser"); m = Fails(() => PutUser(ProgramUser, () => Login("b"))); File.Delete(At("state", "refuse")); Is("signed in again, then the update failed: the new login is kept", Key_() == "b", m);
        m = Fails(() => PutUser(ProgramUser, () => { throw new Exception("Wrong password."); })); Is("a wrong login changes nothing", m.StartsWith("Wrong password.") && Key_() == "b" && Service("MyPCsUser")[0] != "", m);
        PutUser(ProgramUser, null); Is("keeping the login needs no server", Key_() == "b" && Service("MyPCsUser")[0] == "RUNNING"); Is("the version is recorded", (string)Get(Uninstall + "MyPCsUser", "DisplayVersion") == Install.Version);

        // The window starts from what is set now.
        Is("an update ticks what is on", Ticks(typeof(AdminSetup)) == "Let+, Keep+, Then-", Ticks(typeof(AdminSetup))); other(); Is("and not what is off", Ticks(typeof(AdminSetup)) == "Let-, Keep-, Then-", Ticks(typeof(AdminSetup)));
        const string kept = "Keep+, Keep+, Let+, grey:http://192.168.1.20:8420, grey:Kid's PC, grey:, grey:, grey:, grey:"; Is("User offers to keep the login", Ticks(typeof(UserSetup)) == kept, Ticks(typeof(UserSetup)));
        m = UserSetup.TurnOn(false); Is("wake unticked: put back, and says it counts after a restart", m.Contains("put back") && m.Contains("restart") && Wake.IsRestored(), m); Is("and stays unticked", Ticks(typeof(UserSetup)) == kept.Replace("Let+", "Let-"), Ticks(typeof(UserSetup)));
        using (var k = Install.Machine.OpenSubKey(@"SOFTWARE\My PCs User", true)) k.DeleteValue("TurnOn"); Is("an older version did not ask, so it is offered", Ticks(typeof(UserSetup)) == kept); File.WriteAllText(Path.Combine(UserData, "config.dat"), "broken"); Is("a login that cannot be read is asked for again", Ticks(typeof(UserSetup)) == "Keep+, Let+", Ticks(typeof(UserSetup))); PutUser(ProgramUser);

        // Rights set on one file by someone are forgotten.
        foreach (var f in new[] { Path.Combine(AdminData, "my-pcs.db"), Path.Combine(UserData, "config.dat") }) { var a = File.GetAccessControl(f); a.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.FullControl, AccessControlType.Allow)); File.SetAccessControl(f, a); }
        PutAdmin(ProgramAdmin); PutUser(ProgramUser); Is("an update closes the login files again", new[] { Path.Combine(AdminData, "my-pcs.db"), Path.Combine(UserData, "config.dat") }.All(f => !File.GetAccessControl(f).GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(x => x.IdentityReference.Value == "S-1-1-0" || x.IdentityReference.Value == "S-1-5-32-545")));
        Is("users may still read the status", File.GetAccessControl(Path.Combine(UserData, "status.txt")).GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(x => x.IdentityReference.Value == "S-1-5-32-545"));

        var r = RemoveUser(); File.Delete(r.Gone); r = RemoveAdmin(); File.Delete(r.Gone); Equal("everything is exactly as before", before, Snapshot());
    }
    static void Leaving() {
        var before = Snapshot(); string m;
        // The two files to double-click, one for each program. Each starts only its own program's uninstaller, which asks before it removes anything.
        var begun = new List<string>(); var told = new List<string>(); global::Uninstall.Machine = Install.Machine; global::Uninstall.Start = begun.Add; global::Uninstall.Tell = told.Add;
        global::Uninstall.Go(0); Is("PopIn Admin Uninstall on a PC without PopIn says so, and starts nothing", begun.Count == 0 && told.Count == 1 && told[0] == "PopIn Admin is not installed on this PC.", string.Join(" | ", told));
        PutAdmin(ProgramAdmin); told.Clear(); global::Uninstall.Go(1); Is("PopIn User Uninstall on a PC with only PopIn Admin leaves that alone and points to the other file", begun.Count == 0 && told.Count == 1 && told[0].StartsWith("PopIn User is not installed on this PC.") && told[0].Contains("PopIn Admin Uninstall"), string.Join(" | ", told));
        PutUser(ProgramUser); told.Clear(); global::Uninstall.Go(0); global::Uninstall.Go(1);
        Is("with both installed, each file starts only its own uninstaller", told.Count == 0 && begun.SequenceEqual(new[] { Path.Combine(ProgramAdmin, "uninstall.exe"), Path.Combine(ProgramUser, "uninstall.exe") }, StringComparer.OrdinalIgnoreCase), string.Join(" | ", begun.Concat(told)));
        // The uninstaller's own file.
        var r = RemoveUser(); PutUser(ProgramUser); File.Delete(r.Gone); Is("installed again before the restart: nothing of it is lost at the restart", File.Exists(Path.Combine(ProgramUser, "uninstall.exe")) && File.Exists(Path.Combine(ProgramUser, "MyPCsUser.exe")));
        using (File.Open(Path.Combine(ProgramUser, "uninstall.exe"), FileMode.Open, FileAccess.Read, FileShare.Read)) r = RemoveUser(); Is("an uninstaller held by another program is reported, and the entry stays", r.Left.Count == 1 && r.Gone == null && Place.Where("MyPCsUser", "My PCs User") == ProgramUser && File.Exists(Path.Combine(ProgramUser, "uninstall.exe")), Left(r));
        r = RemoveUser(); Is("the second run finishes", r.Left.Count == 0, Left(r)); Finish(r, ProgramUser);
        Directory.CreateDirectory(ProgramUser); File.Copy(Application.ExecutablePath, Path.Combine(ProgramUser, "uninstall.exe")); PutUser(ProgramUser); Is("installs over a folder with only an old uninstaller", File.Exists(Path.Combine(ProgramUser, "MyPCsUser.exe")));

        // What the last message says.
        m = Uninstall_("MyPCsUser", "My PCs User", UserSetup.Remove); Is("User: says the wake settings count after a restart, nothing about sleep", m.Contains("was removed") && m.Contains("next restart") && !m.Contains("never sleep"), m);
        File.WriteAllText(At("state", "tailscale"), "off\r\non\r\n"); Tailscale.On(s => { }); Is("Tailscale was already unattended: the owner's choice, so not mentioned", Tailscale.Unsure() == ""); Tailscale.Off();
        File.WriteAllText(At("state", "tailscale"), "on\r\non\r\n"); Tailscale.On(s => { }); Is("an early version left no note: nothing is claimed", Get(Tailscale.Own, "SetUnattended") == null);
        // The online tool is still waiting for the owner, who allows it 5 seconds later.
        File.WriteAllText(At("state", "wait"), ""); started.Add(Process.Start(new ProcessStartInfo(Path.Combine(ProgramAdmin, "PopIn Online Access.exe"), "wait \"" + At("tools", "tailscale.exe") + "\"") { UseShellExecute = false, CreateNoWindow = true })); Wait(() => File.ReadAllText(At("state", "wait")) != "", 5); var end = DateTime.UtcNow.AddSeconds(6);
        m = Uninstall_("MyPCsAdmin", "My PCs Admin", AdminSetup.Remove); Is("Admin: mentions Tailscale's setting that it cannot be sure of", m.Contains("Run unattended") && m.Contains("was removed") && !m.Contains("never sleep"), m); while (DateTime.UtcNow < end) Thread.Sleep(100);
        Is("the waiting tool was closed, so the link stays off", File.ReadAllLines(At("state", "tailscale"))[0] == "off"); File.Delete(At("state", "wait")); File.Delete(At("restart")); File.WriteAllText(At("state", "tailscale"), "off\r\noff\r\n");
        Equal("everything is exactly as before", before, Snapshot());
        sleep = 0; PutUser(ProgramUser); PutAdmin(ProgramAdmin); m = Uninstall_("MyPCsUser", "My PCs User", UserSetup.Remove); Is("sleep was already on Never, not the last one to go: not mentioned", !m.Contains("never sleep"), m); m = Uninstall_("MyPCsAdmin", "My PCs Admin", AdminSetup.Remove); Is("the last one says sleep was left that way", m.Contains("never sleep") && sleep == 0, m);
    }
    static void Windows_() {
        Install.Folder = f => f == Environment.SpecialFolder.ProgramFiles || f == Environment.SpecialFolder.CommonApplicationData || f == Environment.SpecialFolder.Windows ? Environment.GetFolderPath(f) : f == Environment.SpecialFolder.CommonDesktopDirectory ? @"C:\Users\Public\Desktop" : ""; Directory.CreateDirectory(At("png"));
        foreach (var zoom in new[] { 1f, 1.5f }) foreach (var type in new[] { typeof(AdminSetup), typeof(UserSetup) }) foreach (var update in new[] { false, true }) foreach (var bad in new[] { false, true }) {
            SetupForm.Zoom = zoom; var name = type.Name + " at " + zoom * 100 + "%" + (update ? " updating" : "") + (bad ? " with a refused folder" : " when finished");
            Directory.CreateDirectory(UserData); Login("a").Save(); foreach (var n in new[] { "Admin", "User" }) if (update) Set(Uninstall + "MyPCs" + n, "InstallLocation", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\My PCs " + n); else Install.Machine.DeleteSubKeyTree(Install.UninstallKey("MyPCs" + n), false);
            using (var f = (Form)Activator.CreateInstance(type, true)) {
                f.StartPosition = FormStartPosition.Manual; f.Location = new Point(-20000, 0); f.ShowInTaskbar = false; f.Show(); Application.DoEvents();
                if (bad) { Every(f).OfType<TextBox>().First(t => t.AccessibleName == "Install in").Text = @"C:\Users"; Every(f).OfType<Label>().Last().Text = "Another program is using port 8420. If it is the My PCs test server in a terminal, close that and try again."; f.PerformLayout(); Application.DoEvents(); }
                else {
                    foreach (var l in Every(f).OfType<Label>()) l.Text = l.Text.Replace(UserData, @"C:\ProgramData\My PCs User"); // as long as it really is
                    Every(f).OfType<Label>().Last().Text = type == typeof(UserSetup) ? "Updated. \"Living room PC\" keeps its login and access password. The driver of this PC's wired network card has no wake setting, so it may not work. Restart this PC once. Then check its BIOS settings by hand; this program cannot see or change those."
                        : "Installed. Create your admin login in the browser window that just opened. If it asks for a setup code, type ABCD-EFGH-IJKL. Later, open \"PopIn\" from the desktop or the icon by the clock."; f.PerformLayout(); Application.DoEvents();
                }
                var cut = Every(f).Where(c => c.Visible && c.Text != "" && !(c is TextBox) && c != f).Where(c => { var want = c.GetPreferredSize(new Size(c.Width, 0)); var at = f.RectangleToClient(c.Parent.RectangleToScreen(c.Bounds)); return want.Height > c.Height + 1 || want.Width > c.Width + 1 || !f.ClientRectangle.Contains(at); }).Select(c => c.Text).ToArray();
                Is("nothing is cut off: " + name + ", " + f.Width + " x " + f.Height, cut.Length == 0, string.Join("\n", cut)); Is("fits on the screen: " + name, f.Height <= (zoom == 1 ? 728 : 1008), f.Height + " high");
                using (var b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(Point.Empty, f.Size)); b.Save(At("png", type.Name + "-" + zoom * 100 + (update ? "-update" : "") + (bad ? "-refused" : "") + ".png"), ImageFormat.Png); }
            }
        }
    }
    static void Settings() {
        Directory.CreateDirectory(UserData); Login("a").Save(); var file = Path.Combine(Config.Dir, "config.dat"); int missing = 0; bool over = false;
        var watch = new Thread(() => { while (!Volatile.Read(ref over)) if (!File.Exists(file)) missing++; }) { IsBackground = true }; watch.Start();
        for (int i = 0; i < 300; i++) Login("k" + i).Save(); Volatile.Write(ref over, true); watch.Join();
        Is("the settings are never gone while they are being saved", missing == 0, "missing " + missing + " times"); Is("the last ones count", Key_() == "k299");
        string m; using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) m = Fails(() => Login("b").Save()); Is("another program holding the file: it says so and the old settings stay", m != "" && Key_() == "k299", m);
        Login("b").Save(); Is("and it works again afterwards", Key_() == "b" && Directory.GetFiles(Config.Dir).Length == 1);
        foreach (var n in new[] { "plain.txt=plain.txt", "say \"hi\".txt=say _hi_.txt", "a|b<c>.txt=a_b_c_.txt", "What? 1:2.txt=What_ 1_2.txt", @"..\..\Windows\x.dll=x.dll", "/etc/a.txt=a.txt", "C:evil.txt=C_evil.txt", " .. =", @"folder\=" }) { var p = n.Split('='); string got; try { got = Files.Clean(p[0]); } catch (Exception e) { got = "refused: " + e.Message; } Is("an upload called [" + p[0] + "] is saved as [" + p[1] + "]", got == p[1], got); }
    }
    static IEnumerable<Control> Every(Control c) { return new[] { c }.Concat(c.Controls.Cast<Control>().SelectMany(Every)); }

    [STAThread] static int Main(string[] args) {
        if (args[0] == "/self") { part = args[1]; root = args[2]; Environment.SetEnvironmentVariable("MYPCS_DIR", UserData); Aim(); Safe(); SelfUninstall(); return 0; }
        if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) { Console.WriteLine("  Run this without administrator rights, so a mistake here cannot touch the real program."); return 1; }
        part = args[0]; root = Path.GetFullPath(args[1]); Environment.SetEnvironmentVariable("MYPCS_DIR", UserData); Environment.SetEnvironmentVariable("MYPCS_TESTRUN", Run_); Console.OutputEncoding = Encoding.UTF8; var watch = Stopwatch.StartNew(); Registry.CurrentUser.DeleteSubKeyTree(KeyName + "-" + part + Run_, false);
        try { Aim(); Safe(); Neighbours(); typeof(Tests).GetMethod(part, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, null); }
        catch (Exception e) { Is("ran to the end", false, e.GetBaseException().ToString()); }
        finally { foreach (var p in started) try { if (!p.HasExited) p.Kill(); } catch (InvalidOperationException) { } Registry.CurrentUser.DeleteSubKeyTree(KeyName + "-" + part + Run_, false); }
        Console.WriteLine("  " + passed + " passed, " + failed + " failed in " + watch.Elapsed.TotalSeconds.ToString("0") + " s"); return failed == 0 ? 0 : 1;
    }
}
