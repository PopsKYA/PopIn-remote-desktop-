using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class UserSetup : SetupForm {
    const string Id = "MyPCsUser", Name_ = "My PCs User", Policy = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", Own = @"SOFTWARE\My PCs User";
    const string Exe = "MyPCsUser.exe";

    UserSetup() : base("Install PopIn User", "Lets your admin see and control this PC, including when nobody is signed in. A tray icon always shows it is installed, and says when an admin is connected. This PC cannot see or control anyone.", 640, Install.Version) {
        var old = Place.Where(Id, Name_); var now = old == null ? null : Current(); // an update starts from what is set now
        var keep = now == null ? null : Check("Keep the current login and access password (installed as " + now.Name + ")");
        var server = Field("Server address (on the admin page, under Users)", now == null ? "" : now.Server, half: true); var name = Field("Name for this PC", now == null ? Environment.MachineName : now.Name, half: true);
        var user = Field("Username", half: true); var pass = Field("Login password", "", true, true);
        var a = Field("New access password (10 characters or more)", "", true, true); var b = Field("Same access password again", "", true, true);
        if (keep != null) { Action grey = () => { foreach (var t in new[] { server, name, user, pass, a, b }) t.Enabled = !keep.Checked; }; keep.CheckedChanged += (s, e) => grey(); grey(); }
        Note("The admin types the access password each time they connect. It is checked on this PC and never sent.");
        var folder = Folder(old ?? Install.ProgramFiles(Name_), s => Place.Check(s, Id, Name_), "Settings always stay in " + Config.Dir + ".");
        var sleep = Check("Keep this PC awake while plugged in, so it can always be reached", old == null || KeepAwake.IsSet(Id));
        var wake = Check("Let the admin turn this PC on remotely (needs a network cable, turns Fast Startup off)", WantsWake());
        Button("Install", () => {
            string dir = folder(); bool awake = sleep.Checked, wakes = wake.Checked;
            if (keep != null && keep.Checked) return step => "Updated. \"" + now.Name + "\" keeps its login and access password." + Put(dir, awake, null, step) + TurnOn(wakes);
            string address = Server.Clean(server.Text), u = user.Text.Trim(), p = pass.Text, n = name.Text.Trim(), access = a.Text;
            if (u == "" || p == "" || n == "") throw new Exception("Fill in every box.");
            if (n.Length > 40) throw new Exception("Use 40 characters or fewer for this PC's name.");
            if (access.Length < 10) throw new Exception("The access password needs 10 characters or more.");
            if (access != b.Text) throw new Exception("The two access passwords do not match.");
            return step => { var left = Put(dir, awake, () => { var c = Server.Enroll(address, u, p, n, access, now); n = c.Name; return c; }, step); return "Installed. \"" + n + "\" now shows on the admin page." + left + TurnOn(wakes); };
        });
    }
    /// <summary>The settings of the installed copy, or null when they cannot be read or were not put there by us.</summary>
    static Config Current() { try { Place.Trust(Config.Dir, false); return Config.Load(); } catch (Exception) { return null; } }
    /// <summary>signIn is null to keep the current login. Signing in replaces this PC's key on the server at once, so it waits until the new files are ready, and the new settings are saved straight after it. An older version reads them too.</summary>
    public static string Put(string dir, bool awake, Func<Config> signIn, Action<string> step) {
        bool was = KeepAwake.IsSet(Id); var rules = Place.Rules(0, false); // users may look in the folder, but read the status only, never the settings
        rules.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        return Place.WithData(Id, Name_, Config.Dir, false, rules, "status.txt", "offline", () => {
            bool update = Place.Where(Id, Name_) != null, on = update && IsOnline(); var status = Config.StatusPath;
            Action enter = () => { if (signIn != null) { step("Signing in to the server..."); Save(signIn()); } }; if (!update) enter(); // nothing to lose yet
            step("Installing..."); return Place.Put(Id, Name_, dir, Exe, to => { Install.Unpack("agent.exe", Path.Combine(to, Exe)); if (update) enter(); }, () => { if (on) File.WriteAllText(status, "offline"); }, d => {
                // It was reachable before, so it has to be again. If not, the old version comes back: this PC may be in another house.
                Point(d, awake); if (on) { step("Checking that it connects..."); WaitUntilOnline(); }
            }, d => Point(d, was));
        });
    }
    static bool IsOnline() { try { var s = File.ReadAllText(Config.StatusPath).Split('\n')[0].Trim(); return s == "online" || s == "active"; } catch (IOException) { return false; } }
    public static Action WaitUntilOnline = () => {
        for (int i = 0; i < 180; i++) { if (IsOnline()) return; Thread.Sleep(500); }
        throw new Exception("The new version started but could not connect to the server.");
    };
    static void Save(Config c) { for (int i = 0; ; i++) try { c.Save(); return; } catch (IOException) { if (i == 9) throw; Thread.Sleep(300); } } // the running copy may just be reading it
    static void Point(string dir, bool awake) {
        var run = "binPath= \"\\\"" + Path.Combine(dir, Exe) + "\\\" --service\" start= auto DisplayName= \"" + Install.Shown(Name_) + "\"";
        Install.Sc("create " + Id + " " + run, false); Install.Sc("config " + Id + " " + run); // create does nothing when an older version is there
        Install.Sc("description " + Id + " \"Lets the PopIn admin see and control this PC.\""); Install.Sc("failure " + Id + " reset= 86400 actions= restart/5000/restart/5000/restart/60000");
        AllowCtrlAltDel(); KeepAwake.Set(Id, awake); Install.Sc("start " + Id);
    }
    /// <summary>Extra, so a problem here never makes the install fail. Unticked on a reinstall puts the old settings back.</summary>
    public static string TurnOn(bool on) {
        try {
            using (var own = Install.Machine.CreateSubKey(Own)) own.SetValue("TurnOn", on ? 1 : 0, RegistryValueKind.DWord);
            if (on) return " " + Wake.Enable(); if (Wake.IsRestored()) return ""; Wake.Restore(); return " " + BackNote;
        } catch (Exception e) { return " Turning this PC on remotely could not be set up: " + e.GetBaseException().Message; }
    }
    const string BackNote = "The network card and Fast Startup settings were put back. They count after this PC's next restart.";
    /// <summary>What was chosen last time. Versions before this one did not ask, so then it is offered.</summary>
    static bool WantsWake() { using (var own = Install.Machine.OpenSubKey(Own)) { var v = own == null ? null : own.GetValue("TurnOn"); return !(v is int) || (int)v != 0; } }
    /// <summary>Windows ignores a program pressing Ctrl+Alt+Del unless services are allowed to. Remembered so uninstalling puts it back.</summary>
    static void AllowCtrlAltDel() {
        using (var k = Install.Machine.CreateSubKey(Policy)) using (var own = Install.Machine.CreateSubKey(Own)) {
            var old = k.GetValue("SoftwareSASGeneration") as int? ?? -1; if ((old & 1) == 1 && old != -1) return;
            if (own.GetValue("OldSas") == null) own.SetValue("OldSas", old); k.SetValue("SoftwareSASGeneration", old == 2 ? 3 : 1, RegistryValueKind.DWord);
        }
    }
    public static void Remove(Removal r) {
        r.Service(Id);
        r.Step("The Ctrl+Alt+Del setting", RestoreCtrlAltDel, () => { using (var k = Install.Machine.OpenSubKey(Own)) return k == null; });
        if (KeepAwake.WasNever(Id)) r.Also.Add(KeepAwake.NeverNote); if (!Wake.IsRestored()) r.Also.Add(BackNote);
        r.Step("The sleep setting", () => KeepAwake.Off(Id), () => KeepAwake.IsOff(Id));
        r.Step("The wake-up and Fast Startup settings", Wake.Restore, Wake.IsRestored);
        r.TrayEntry(@"\" + Name_ + @"\" + Exe); r.Folder(Config.Dir);
    }
    static void RestoreCtrlAltDel() {
        using (var own = Install.Machine.OpenSubKey(Own)) if (own != null && own.GetValue("OldSas") is int) using (var k = Install.Machine.CreateSubKey(Policy)) { var old = (int)own.GetValue("OldSas"); if (old < 0) k.DeleteValue("SoftwareSASGeneration", false); else k.SetValue("SoftwareSASGeneration", old, RegistryValueKind.DWord); }
        Install.Machine.DeleteSubKeyTree(Own, false);
    }
    [STAThread] static void Main(string[] args) {
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length > 0 && args[0] == "/uninstall") Removal.Run(Id, Name_, "Remove PopIn User and all its settings from this PC?\n\nThe admin will no longer be able to reach this PC. Files that were sent to this PC stay in Downloads.", Remove); else Application.Run(new UserSetup());
    }
}
