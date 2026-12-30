using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

/// <summary>Removes one thing at a time and checks that it is really gone. A step that fails never stops the others.</summary>
sealed class Removal {
    public static RegistryKey Users = Registry.Users; public static int RetryMs = 1000;
    public static Func<string, string, MessageBoxButtons, MessageBoxIcon, DialogResult> Say = (text, name, buttons, icon) => MessageBox.Show(text, name, buttons, icon, buttons == MessageBoxButtons.YesNo ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1);
    public readonly List<string> Left = new List<string>(); public readonly string[] Dirs; // the folder in use comes first
    public readonly List<string> Also = new List<string>(); public string Gone; // what else the owner should know; the uninstaller's own file, moved out of the way
    public Removal(params string[] dirs) { Dirs = dirs; }

    public void Step(string what, Action remove, Func<bool> gone) {
        string why = "";
        for (int i = 0; i < 4; i++) {
            if (i > 0) Thread.Sleep(RetryMs);
            try { remove(); why = ""; } catch (Exception e) { why = ": " + e.GetBaseException().Message; }
            try { if (gone()) return; } catch (Exception e) { why = ": " + e.GetBaseException().Message; }
        }
        Left.Add(what + why);
    }
    public void Service(string id) {
        Step("The Windows service " + id, () => { Install.StopService(id); foreach (var d in Dirs) KillIn(d); Install.Sc("delete " + id, false); }, () => !Install.ServiceExists(id));
        // Windows makes this entry by itself the first time the service writes to the event log.
        Key("The event log entry for " + id, @"SYSTEM\CurrentControlSet\Services\EventLog\Application\" + id);
    }
    public void Key(string what, string path) {
        Step(what, () => Install.Machine.DeleteSubKeyTree(path, false), () => { using (var k = Install.Machine.OpenSubKey(path)) return k == null; });
    }
    public void Value(string what, string path, string name) {
        Step(what, () => { using (var k = Install.Machine.OpenSubKey(path, true)) if (k != null) k.DeleteValue(name, false); }, () => { using (var k = Install.Machine.OpenSubKey(path)) return k == null || k.GetValue(name) == null; });
    }
    public void Folder(string path) { Step("The folder " + path, () => { if (Directory.Exists(path)) Directory.Delete(path, true); }, () => !Directory.Exists(path)); }
    public void File(string path) { Step("The file " + path, () => System.IO.File.Delete(path), () => !System.IO.File.Exists(path)); }
    /// <summary>Everything in the program folder except the uninstaller, which is still running from there.</summary>
    public void ProgramFolder(string dir) {
        Func<string[]> rest = () => Directory.Exists(dir) ? Directory.GetFileSystemEntries(dir).Where(f => !f.EndsWith(@"\uninstall.exe", StringComparison.OrdinalIgnoreCase)).ToArray() : new string[0];
        Step("Files in " + dir, () => { KillIn(dir); foreach (var f in rest()) if (Directory.Exists(f)) Directory.Delete(f, true); else System.IO.File.Delete(f); }, () => rest().Length == 0);
    }
    /// <summary>Windows lists every tray icon it has seen under Settings, Taskbar. Takes ours off that list for everyone signed in.</summary>
    public void TrayEntry(string exeEnding) {
        Step("The tray icon entry in Windows taskbar settings", () => Tray(exeEnding, true), () => Tray(exeEnding, false) == 0);
    }
    static int Tray(string exeEnding, bool delete) {
        int n = 0;
        foreach (var user in Users.GetSubKeyNames()) {
            RegistryKey all; try { all = Users.OpenSubKey(user + @"\Control Panel\NotifyIconSettings", delete); } catch (System.Security.SecurityException) { continue; }
            if (all != null) using (all) foreach (var name in all.GetSubKeyNames()) {
                bool ours; using (var k = all.OpenSubKey(name)) ours = k != null && (k.GetValue("ExecutablePath") as string ?? "").EndsWith(exeEnding, StringComparison.OrdinalIgnoreCase);
                if (ours) { n++; if (delete) all.DeleteSubKeyTree(name, false); }
            }
        }
        return n;
    }
    /// <summary>Another program that ours starts and waits for, Tailscale. When ours is closed, that wait is ended too; Tailscale itself keeps running.</summary>
    public static Func<string> Waiting = () => null;
    /// <summary>Closes only programs that were started from our own folder.</summary>
    public static void KillIn(string dir) { Kill(p => p.StartsWith(dir + @"\", StringComparison.OrdinalIgnoreCase)); }
    public static void Kill(Func<string, bool> which) {
        var me = Process.GetCurrentProcess().Id; var closed = new HashSet<int>();
        foreach (var p in Process.GetProcesses()) using (p) try { if (p.Id != me && which(PathOf(p.Id))) { p.Kill(); p.WaitForExit(5000); closed.Add(p.Id); } } catch (System.ComponentModel.Win32Exception) { } catch (InvalidOperationException) { }
        var waits = Waiting(); if (waits == null || closed.Count == 0) return;
        foreach (var id in StartedBy(closed)) if (Place.Same(PathOf(id), waits)) try { using (var p = Process.GetProcessById(id)) { p.Kill(); p.WaitForExit(5000); } } catch (ArgumentException) { } catch (System.ComponentModel.Win32Exception) { } catch (InvalidOperationException) { }
    }
    static List<int> StartedBy(HashSet<int> parents) {
        var found = new List<int>(); var h = CreateToolhelp32Snapshot(2, 0); if (h == (IntPtr)(-1)) return found;
        try { var e = new Entry(); e.Size = Marshal.SizeOf(e); for (bool more = Process32First(h, ref e); more; more = Process32Next(h, ref e)) if (parents.Contains(e.Parent)) found.Add(e.Id); return found; } finally { CloseHandle(h); }
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Entry { public int Size, Usage, Id; public IntPtr Heap; public int Module, Threads, Parent, Priority, Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe; }
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(int what, int pid);
    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] static extern bool Process32First(IntPtr h, ref Entry e);
    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] static extern bool Process32Next(IntPtr h, ref Entry e);

    /// <summary>Much faster than Process.MainModule, which takes over 20 seconds on a PC with many programs open.</summary>
    static string PathOf(int pid) {
        var h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return "";
        try { var s = new System.Text.StringBuilder(1024); int n = s.Capacity; return QueryFullProcessImageName(h, 0, s, ref n) ? s.ToString() : ""; } finally { CloseHandle(h); }
    }
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, System.Text.StringBuilder path, ref int size);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);

    /// <summary>Asks, removes, checks, then says plainly what happened. If anything is left, the entry in Windows Settings stays so it can be run again.</summary>
    public static void Run(string id, string name, string question, Action<Removal> work, Action after = null) {
        var dir = Place.Where(id, name); var shown = Install.Shown(name);
        if (dir == null) { Say("Windows has no safe record of where " + shown + " is installed, so nothing was removed.\n\nRun " + shown + " Setup again, then uninstall it.", shown, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        if (Say(question, shown, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        var r = new Removal(Place.All(id, name)); Environment.CurrentDirectory = Environment.SystemDirectory; // otherwise our own folder could count as in use
        using (var f = new Form { Text = shown, Width = 380, Height = 120, FormBorderStyle = FormBorderStyle.FixedDialog, ControlBox = false, StartPosition = FormStartPosition.CenterScreen }) {
            f.Controls.Add(new Label { Text = "Removing " + shown + "...", Dock = DockStyle.Fill, TextAlign = System.Drawing.ContentAlignment.MiddleCenter });
            f.Shown += async (s, e) => { await Task.Run(() => r.All(id, name, work)); f.Close(); };
            f.ShowDialog();
        }
        if (r.Left.Count > 0) {
            Say("Most of it was removed, but these are still on this PC:\n\n- " + string.Join("\n- ", r.Left) + "\n\nRestart this PC, then uninstall " + shown + " again from Windows Settings, Apps.", shown, MessageBoxButtons.OK, MessageBoxIcon.Error); return;
        }
        if (r.Gone != null) Install.AtRestart(r.Gone); // before the message, which may still be open when the PC is shut down
        Say(shown + " was removed. Everything it added was checked and is gone." + string.Concat(r.Also.Select(s => "\n\n" + s)), shown, MessageBoxButtons.OK, MessageBoxIcon.Information);
        if (after != null) after();
        if (r.Gone != null) Install.DeleteLater(r.Gone);
    }
    public void All(string id, string name, Action<Removal> work) {
        if (Dirs.Length == 0 || !Dirs.All(d => Place.IsOurs(d, name))) { Left.Add("The program folder, because it is not named " + name); return; }
        try { work(this); } catch (Exception e) { Left.Add(e.GetBaseException().Message); }
        foreach (var d in Dirs.Skip(1)) { KillIn(d); Folder(d); }
        ProgramFolder(Dirs[0]);
        if (Left.Count == 0) StepAside(Dirs[0]); if (Left.Count == 0) Key("The entry in Windows Settings, Apps", Install.UninstallKey(id));
        if (Left.Count > 0 && Gone != null) { Directory.CreateDirectory(Dirs[0], Place.Rules(System.Security.AccessControl.FileSystemRights.ReadAndExecute, true)); System.IO.File.Move(Gone, Path.Combine(Dirs[0], "uninstall.exe")); Gone = null; } // still needed for the next try
    }
    /// <summary>A running program cannot be deleted, but it can be renamed. So our file moves next to its folder under a name nobody will use again, and the folder goes now.
    /// Windows deletes that file when we close or at the next restart, and PopIn can be installed again before then without losing anything.</summary>
    void StepAside(string dir) {
        string un = Path.Combine(dir, "uninstall.exe"), to = dir + " " + Guid.NewGuid().ToString("N") + ".tmp";
        Step("The folder " + dir, () => {
            if (Gone == null && System.IO.File.Exists(un)) { System.IO.File.Move(un, to); Gone = to; }
            if (Directory.Exists(dir)) try { Directory.Delete(dir); } catch (Exception) { if (Gone != null) { System.IO.File.Move(Gone, un); Gone = null; } throw; }
        }, () => !Directory.Exists(dir));
    }
}

/// <summary>Stops this PC sleeping while plugged in, and remembers what the setting was. Both programs can be on one PC, so it is put back when the last one goes.</summary>
static class KeepAwake {
    const string Path_ = @"SOFTWARE\My PCs", Who = "Awake_", Plan = "Sleep_";
    public static Func<Guid> Active = () => { IntPtr p; Ok(PowerGetActiveScheme(IntPtr.Zero, out p)); try { return (Guid)Marshal.PtrToStructure(p, typeof(Guid)); } finally { LocalFree(p); } };
    public static Func<Guid, int> Read = plan => { uint v; Ok(PowerReadACValueIndex(IntPtr.Zero, ref plan, ref Sleep, ref Idle, out v)); return (int)v; };
    public static Action<Guid, int> Write = (plan, seconds) => { Ok(PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref Sleep, ref Idle, (uint)seconds)); var now = Active(); Ok(PowerSetActiveScheme(IntPtr.Zero, ref now)); };

    public static bool IsSet(string id) { using (var k = Install.Machine.OpenSubKey(Path_)) return k != null && k.GetValue(Who + id) != null; }
    /// <summary>True when this is the last one to go and sleep was already on Never before PopIn came, so nothing will change.</summary>
    public static bool WasNever(string id) {
        using (var k = Install.Machine.OpenSubKey(Path_)) return k != null && k.GetValueNames().Where(n => n.StartsWith(Who)).SequenceEqual(new[] { Who + id }) && k.GetValue(Plan + Active()) is int && (int)k.GetValue(Plan + Active()) == 0 && Read(Active()) == 0;
    }
    public const string NeverNote = "This PC was already set to never sleep while plugged in before PopIn was installed, so that was left as it is.";
    public static void Set(string id, bool on) {
        if (!on) { Off(id); return; }
        var plan = Active();
        using (var k = Install.Machine.CreateSubKey(Path_)) {
            if (k.GetValue(Plan + plan) == null) k.SetValue(Plan + plan, Read(plan), RegistryValueKind.DWord);
            k.SetValue(Who + id, 1, RegistryValueKind.DWord);
        }
        Write(plan, 0);
    }
    public static void Off(string id) {
        using (var k = Install.Machine.OpenSubKey(Path_, true)) {
            if (k == null) return; k.DeleteValue(Who + id, false);
            if (k.GetValueNames().Any(n => n.StartsWith(Who))) return;
            foreach (var n in k.GetValueNames().Where(n => n.StartsWith(Plan))) {
                var plan = new Guid(n.Substring(Plan.Length)); int now; try { now = Read(plan); } catch (System.ComponentModel.Win32Exception) { continue; } // that power plan was deleted
                if (now == 0 && (int)k.GetValue(n) != 0) Write(plan, (int)k.GetValue(n)); // anything else is the owner's own later choice
            }
        }
        Install.Machine.DeleteSubKeyTree(Path_, false);
    }
    public static bool IsOff(string id) { using (var k = Install.Machine.OpenSubKey(Path_)) return k == null || (k.GetValue(Who + id) == null && k.GetValueNames().Any(n => n.StartsWith(Who))); }

    static Guid Sleep = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20"), Idle = new Guid("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    static void Ok(uint code) { if (code != 0) throw new System.ComponentModel.Win32Exception((int)code); }
    [DllImport("powrprof")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr plan);
    [DllImport("powrprof")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid plan);
    [DllImport("powrprof")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, out uint value);
    [DllImport("powrprof")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, uint value);
    [DllImport("kernel32")] static extern IntPtr LocalFree(IntPtr p);
}
