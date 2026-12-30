using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

/// <summary>The program folder. Uninstalling deletes all of it, so it is always a folder of our own, and only administrators can change what is in it.</summary>
static class Place {
    static readonly string[] Names = { "My PCs Admin", "My PCs User" }; const string Others = "OtherFolders";
    public static int Longest = 100; // leaves room for our longest file name
    // Tests are not run as administrator, so they put the signed-in person here, and pretend about drives.
    public static SecurityIdentifier Admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
    public static Func<string, DriveType> Kind = root => new DriveInfo(root).DriveType; public static Func<string, string> Format = root => new DriveInfo(root).DriveFormat; public static Func<string, bool> Risky = IsRisky; public static Func<string, int> Bus = BusOf; public static Func<string, IdentityReference> Owner = OwnerOf;

    public static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    static bool Under(string dir, string place) { return !string.IsNullOrEmpty(place) && (dir + @"\").StartsWith(place.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase); }
    static string Last(string dir) { return dir.Substring(dir.LastIndexOf('\\') + 1); }
    static string Parent(string dir) { return dir.Substring(0, dir.LastIndexOf('\\')); }
    static bool IsLink(string dir) { return (File.GetAttributes(dir + @"\") & FileAttributes.ReparsePoint) != 0; }
    /// <summary>The last check before anything is deleted: a full path, ending in our own name, and not a link to somewhere else.</summary>
    public static bool IsOurs(string dir, string name) {
        return dir != null && Regex.IsMatch(dir, @"^[A-Za-z]:\\") && !dir.Contains(@"\..") && dir.Contains('\\') && Same(Last(dir), name) && !(Directory.Exists(dir) && IsLink(dir));
    }

    /// <summary>Where it is installed now, from its entry in Windows Settings. Null when it is not installed.</summary>
    public static string Where(string id, string name) {
        using (var k = Install.Machine.OpenSubKey(Install.UninstallKey(id))) { var d = k == null ? null : (k.GetValue("InstallLocation") as string ?? "").TrimEnd('\\'); return IsOurs(d, name) ? d : null; }
    }
    /// <summary>Every program folder of ours in that entry: the one in use, the one its uninstaller is in (normally the same), and any that an earlier move could not finish removing.</summary>
    public static string[] All(string id, string name) {
        using (var k = Install.Machine.OpenSubKey(Install.UninstallKey(id))) {
            if (k == null) return new string[0]; var un = Regex.Match(k.GetValue("UninstallString") as string ?? "", "^\"(.+)\\\\uninstall\\.exe\"").Groups[1].Value;
            return new[] { Where(id, name), un }.Concat(k.GetValue(Others) as string[] ?? new string[0]).Where(d => IsOurs(d, name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }
    static void Note(string id, string dir, bool add) {
        using (var k = Install.Machine.OpenSubKey(Install.UninstallKey(id), true)) {
            if (k == null) return; var list = (k.GetValue(Others) as string[] ?? new string[0]).Where(d => !Same(d, dir)).Concat(add ? new[] { dir } : new string[0]).ToArray();
            if (list.Length == 0) k.DeleteValue(Others, false); else k.SetValue(Others, list);
        }
    }

    /// <summary>Turns what the owner picked into the folder that will be used, or says plainly why it cannot be.</summary>
    public static string Check(string picked, string id, string name) {
        var s = picked.Trim().Trim('"').Trim(); string dir, format, real;
        if (s.StartsWith(@"\\") || s.StartsWith("//")) throw new Exception("Choose a folder on a drive inside this PC, not on the network.");
        if (!Regex.IsMatch(s, @"^[A-Za-z]:[\\/]")) throw new Exception(@"Type the whole folder, such as D:\.");
        if (s.Contains("%")) throw new Exception("Choose a folder without % in its name.");
        try { dir = Path.GetFullPath(s).TrimEnd('\\'); } catch (Exception e) { if (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) throw new Exception("Windows cannot use that folder name."); throw; }
        var root = dir.Substring(0, 2) + @"\"; if (Kind(root) != DriveType.Fixed) throw new Exception("Choose a drive inside this PC. " + root + " is a network, removable or missing drive.");
        int bus = Bus(root); if (bus == 7 || bus == 4) throw new Exception("Drive " + root + " is plugged in from outside. If it were unplugged the program would be gone, so choose a drive inside this PC.");
        try { format = Format(root); } catch (IOException) { throw new Exception("Windows cannot read drive " + root); } catch (UnauthorizedAccessException) { throw new Exception("Windows cannot read drive " + root); }
        if (format != "NTFS" && format != "ReFS") throw new Exception("Drive " + root + " is " + format + ", which cannot protect the program's files. Choose an NTFS drive.");
        if (!dir.Contains('\\') || !Same(Last(dir), name)) dir += @"\" + name;
        if (!Directory.Exists(Parent(dir) + @"\")) throw new Exception(Parent(dir) + " does not exist. Make that folder first, or choose another.");
        for (var d = dir; d.Contains('\\'); d = Parent(d)) if (Directory.Exists(d) && IsLink(d)) throw new Exception(d + " is a link to another place. Choose a normal folder.");
        real = Real(Parent(dir) + @"\"); if (real == null || !Same(real.Substring(0, 2), root.Substring(0, 2))) throw new Exception(root + " is only another name for a folder somewhere else. Choose that folder itself.");
        dir = real.TrimEnd('\\') + @"\" + name;
        var people = Install.Folder(Environment.SpecialFolder.CommonDesktopDirectory); // C:\Users\Public\Desktop
        if (Under(dir, Path.GetDirectoryName(Path.GetDirectoryName(people))) || Under(dir, Install.Folder(Environment.SpecialFolder.UserProfile))) throw new Exception("Choose a folder outside the Users folder. People's own folders are not safe for this program.");
        if (Under(dir, Install.Folder(Environment.SpecialFolder.Windows))) throw new Exception("Choose a folder outside the Windows folder.");
        if (Under(dir, Install.Folder(Environment.SpecialFolder.CommonApplicationData))) throw new Exception("Choose a folder outside ProgramData. Logins and settings are kept there.");
        if (Parent(dir).Split('\\').Any(p => Names.Any(n => Same(n, p)))) throw new Exception("Choose a folder that is not inside a My PCs folder. Removing that one would remove this one too.");
        if (dir.Length > Longest) throw new Exception("That folder's name is too long. Choose one nearer the start of the drive.");
        if (File.Exists(dir)) throw new Exception(dir + " is already a file. Choose another folder.");
        if (Directory.Exists(dir) && !All(id, name).Any(d => Same(d, dir)) && !IsEmpty(dir) && !OnlyUninstaller(dir)) throw new Exception(dir + " already has other files in it. Uninstalling would delete them, so choose another folder.");
        bool risky; try { risky = Risky(dir); } catch (UnauthorizedAccessException) { risky = true; }
        if (risky) throw new Exception("Other people who use this PC could swap that folder for their own, and the program runs with full rights. Use " + root + name + " or Program Files instead.");
        return dir;
    }
    static bool IsEmpty(string dir) { try { return !Directory.EnumerateFileSystemEntries(dir).Any(); } catch (UnauthorizedAccessException) { return false; } }

    /// <summary>What an uninstall can leave behind when its own file was in use: nothing but this same program, which Windows knows by the name it was built with.</summary>
    static bool OnlyUninstaller(string dir) {
        try { var f = Directory.GetFileSystemEntries(dir); return f.Length == 1 && Same(Last(f[0]), "uninstall.exe") && File.Exists(f[0]) && Same(Install.Shown(BuiltAs(f[0])), BuiltAs(Application.ExecutablePath)); } catch (UnauthorizedAccessException) { return false; }
    }
    static string BuiltAs(string exe) { return FileVersionInfo.GetVersionInfo(exe).OriginalFilename ?? "?"; }

    /// <summary>True when someone who is not an administrator could rename a folder above ours and put another program in its place. Our own protection cannot stop that.</summary>
    public static bool IsRisky(string dir) {
        var safe = new[] { "S-1-5-18", "S-1-5-32-544", "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", "S-1-3-0" };
        for (var d = Parent(dir); ; d = Parent(d)) {
            bool top = !d.Contains('\\'); var a = Directory.GetAccessControl(d + @"\");
            var rights = FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | (top ? 0 : FileSystemRights.Delete);
            if (!top && !safe.Contains(a.GetOwner(typeof(SecurityIdentifier)).Value)) return true;
            if (a.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(r => r.AccessControlType == AccessControlType.Allow && (r.PropagationFlags & PropagationFlags.InheritOnly) == 0 && (r.FileSystemRights & rights) != 0 && !safe.Contains(r.IdentityReference.Value))) return true;
            if (top) return false;
        }
    }

    /// <summary>Windows and administrators: everything. The server's limited account: what is given, 0 for nothing. Users: read and run, or nothing. The same for all files inside.</summary>
    public static DirectorySecurity Rules(FileSystemRights service, bool users) {
        var acl = new DirectorySecurity(); acl.SetAccessRuleProtection(true, false); acl.SetOwner(Admins);
        Action<SecurityIdentifier, FileSystemRights> allow = (who, what) => acl.AddAccessRule(new FileSystemAccessRule(who, what, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        allow(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl); allow(Admins, FileSystemRights.FullControl);
        if (service != 0) allow(new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null), service); if (users) allow(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute);
        return acl;
    }
    /// <summary>Protected before the first file goes in. An empty folder somebody else made is replaced, because they could still hold it open.</summary>
    static void Make(string dir, bool ours) {
        var acl = Rules(FileSystemRights.ReadAndExecute, true); if (!ours && Directory.Exists(dir) && !IsLink(dir) && OnlyUninstaller(dir)) File.Delete(Path.Combine(dir, "uninstall.exe"));
        if (Directory.Exists(dir) && !ours) Directory.Delete(dir);
        if (Directory.Exists(dir)) Directory.SetAccessControl(dir, acl); else Directory.CreateDirectory(dir, acl);
        if (IsLink(dir) || !Directory.GetAccessControl(dir).GetOwner(typeof(SecurityIdentifier)).Equals(Admins)) throw new Exception("Windows could not protect " + dir + ". Choose another folder.");
    }

    /// <summary>Installs into dir. unpack copies the files to where it is told; ready stops everything when the PC is not ready; point aims Windows at a folder and starts it; back does that with the old choices.
    /// The version already there keeps running until the new files are complete, and is put back when the new one does not work.</summary>
    public static string Put(string id, string name, string dir, string exe, Action<string> unpack, Action ready, Action<string> point, Action<string> back) {
        string old = Where(id, name), fresh = Path.Combine(dir, Fresh); if (old != null && !Directory.Exists(old)) old = null;
        bool move = old != null && !Same(old, dir), made = false, stopped = false; int swap = 0;
        Action halt = () => { stopped = true; Install.StopService(id); foreach (var d in All(id, name)) Removal.KillIn(d); ready(); };
        try {
            if (old == null) halt();
            Make(dir, All(id, name).Any(d => Same(d, dir))); made = true;
            if (old == null) Install.Register(id, name, dir, Path.Combine(dir, exe)); else if (move) Note(id, dir, true);
            Clear(fresh); Directory.CreateDirectory(fresh); unpack(fresh);
            if (old != null) halt();
            Swap(dir, ref swap); point(dir);
            if (move) Note(id, old, true); Again(() => Install.Register(id, name, dir, Path.Combine(dir, exe))); Note(id, dir, false);
        } catch (Exception e) {
            string end = old == null ? "" : " Nothing was changed: " + Install.Shown(name) + " still runs from " + old + ".";
            if (old != null && stopped) try {
                Install.StopService(id); if (made) Removal.KillIn(dir); if (!move) SwapBack(dir, swap); back(old);
                end = move ? " " + Install.Shown(name) + " was not moved and still runs from " + old + "." : " The version you had was put back and is running again.";
            } catch (Exception x) { end = " The version you had is still in " + old + " but did not start again: " + x.GetBaseException().Message; }
            if (move && made) Drop(id, name, dir); else if (made) try { Clear(fresh); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw new Exception(e.GetBaseException().Message + end);
        }
        try { Clear(Path.Combine(dir, Aside)); } catch (IOException) { } catch (UnauthorizedAccessException) { } // goes the next time
        var stuck = All(id, name).Where(d => !Same(d, dir) && !Drop(id, name, d)).ToArray();
        return stuck.Length == 0 ? "" : " Some files in " + string.Join(" and ", stuck) + " are still in use. They are removed the next time you update or uninstall.";
    }
    const string Fresh = "setup-new", Aside = "setup-old";
    static void Clear(string dir) { if (Directory.Exists(dir)) Again(() => Directory.Delete(dir, true)); }
    /// <summary>What an update replaces: everything except the uninstaller, which stays usable all the time.</summary>
    static string[] Parts(string dir) { return Directory.GetFileSystemEntries(dir).Where(f => !new[] { Fresh, Aside, "uninstall.exe" }.Any(n => Same(n, Last(f)))).ToArray(); }
    /// <summary>Only renames, so it takes a moment and needs no space. step says how far it got: 1 the old files are going aside, 2 the new ones are coming in.</summary>
    static void Swap(string dir, ref int step) {
        string aside = Path.Combine(dir, Aside), fresh = Path.Combine(dir, Fresh); Clear(aside); Directory.CreateDirectory(aside); step = 1;
        foreach (var f in Parts(dir)) Again(() => Directory.Move(f, Path.Combine(aside, Last(f)))); step = 2;
        foreach (var f in Directory.GetFileSystemEntries(fresh)) Again(() => Directory.Move(f, Path.Combine(dir, Last(f)))); Clear(fresh);
    }
    static void SwapBack(string dir, int step) {
        var aside = Path.Combine(dir, Aside); if (step == 0) return;
        if (step == 2) foreach (var f in Parts(dir)) Again(() => { if (Directory.Exists(f)) Directory.Delete(f, true); else File.Delete(f); });
        foreach (var f in Directory.GetFileSystemEntries(aside)) Again(() => Directory.Move(f, Path.Combine(dir, Last(f)))); Clear(aside);
    }
    /// <summary>A virus scanner often holds a new file for a moment.</summary>
    static void Again(Action work) {
        for (int i = 0; ; i++) try { work(); return; } catch (Exception e) { if (i == 3 || !(e is IOException || e is UnauthorizedAccessException)) throw; Thread.Sleep(Removal.RetryMs); }
    }

    /// <summary>Anyone may make folders in ProgramData, so one with our name could have been put there by someone else, to read or swap what we store. Stops with a plain message unless Windows or an administrator made it. files: also every file inside.</summary>
    public static void Trust(string data, bool files) {
        var no = new Exception(data + " was not made by PopIn (once called My PCs), or someone else owns part of it, so nothing was changed. If PopIn was never on this PC, delete that folder and try again. If it was, do not delete it: your logins and settings may be inside. Ask for help with this message.");
        if (File.Exists(data)) throw no; if (!Directory.Exists(data)) return; try {
        var makers = new[] { Admins, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) }; if (IsLink(data) || !makers.Contains(Owner(data))) throw no;
        if (files) foreach (var f in Inside(data, no)) if (!makers.Concat(new[] { new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null) }).Contains(Owner(f) ?? Admins)) throw no;
        } catch (UnauthorizedAccessException) { throw no; }
    }
    /// <summary>Null when it is gone: a running server makes and removes files of its own.</summary>
    static IdentityReference OwnerOf(string f) { try { return (Directory.Exists(f) ? (FileSystemSecurity)Directory.GetAccessControl(f, AccessControlSections.Owner) : File.GetAccessControl(f, AccessControlSections.Owner)).GetOwner(typeof(SecurityIdentifier)); } catch (FileNotFoundException) { return null; } }
    /// <summary>Everything in a folder, never following a link.</summary>
    static IEnumerable<string> Inside(string dir, Exception link) {
        foreach (var f in Directory.GetFileSystemEntries(dir)) {
            bool gone = false; try { if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0) throw link; } catch (FileNotFoundException) { gone = true; } if (gone) continue; yield return f;
            if (Directory.Exists(f)) foreach (var g in Inside(f, link)) yield return g;
        }
    }
    /// <summary>Makes sure the data folder is ours and closed before anything else happens, then does the work. status is the one file users may read. A new folder goes away again when nothing got installed.</summary>
    public static string WithData(string id, string name, string data, bool files, DirectorySecurity rules, string status, string first, Func<string> work) {
        Trust(data, files); bool made = !Directory.Exists(data);
        if (made) Directory.CreateDirectory(data, rules); else Directory.SetAccessControl(data, rules);
        Trust(data, files); // someone may have been quicker
        foreach (var f in Inside(data, new Exception(data + " has a link to another place in it, which PopIn never makes, so nothing was changed. Do not delete the folder: your logins may be inside. Ask for help with this message."))) {
            // Forget what was set on this file or folder alone, so that only the rules above count.
            try { if (Directory.Exists(f)) { var s = new DirectorySecurity(); s.SetAccessRuleProtection(false, false); Directory.SetAccessControl(f, s); } else { var s = new FileSecurity(); s.SetAccessRuleProtection(false, false); File.SetAccessControl(f, s); } } catch (FileNotFoundException) { }
        }
        status = Path.Combine(data, status); if (!File.Exists(status)) File.WriteAllText(status, first);
        var a = File.GetAccessControl(status, AccessControlSections.Access); a.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.Read, AccessControlType.Allow)); File.SetAccessControl(status, a);
        try { return work(); } catch (Exception) { if (made && Where(id, name) == null) try { Directory.Delete(data, true); } catch (IOException) { } throw; }
    }
    static bool Drop(string id, string name, string dir) {
        for (int i = 0; i < 4 && Directory.Exists(dir) && IsOurs(dir, name); i++) {
            if (i > 0) Thread.Sleep(Removal.RetryMs);
            try { Removal.KillIn(dir); Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        if (Directory.Exists(dir)) return false; Note(id, dir, false); return true;
    }

    /// <summary>The folder's true path, which shows when a drive letter only stands for another folder. Null if Windows will not say.</summary>
    static string Real(string dir) {
        var h = CreateFile(dir, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero); if (h == (IntPtr)(-1)) return null;
        try { var s = new StringBuilder(1024); int n = GetFinalPathNameByHandle(h, s, s.Capacity, 0); var p = s.ToString(); return n > 0 && n < s.Capacity && Regex.IsMatch(p, @"^\\\\\?\\[A-Za-z]:\\") ? p.Substring(4) : null; } finally { CloseHandle(h); }
    }
    /// <summary>How the disk is connected: 7 is USB, 4 is FireWire. Many outside disks call themselves fixed, so the drive type alone is not enough. 0 if Windows will not say.</summary>
    static int BusOf(string root) {
        var h = CreateFile(@"\\.\" + root.Substring(0, 2), 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); if (h == (IntPtr)(-1)) return 0;
        try { var o = new byte[1024]; int n; return DeviceIoControl(h, 0x2D1400, new byte[12], 12, o, o.Length, out n, IntPtr.Zero) && n >= 32 ? BitConverter.ToInt32(o, 28) : 0; } finally { CloseHandle(h); }
    }
    [DllImport("kernel32", SetLastError = true)] static extern bool DeviceIoControl(IntPtr h, int what, byte[] ask, int askSize, byte[] answer, int answerSize, out int size, IntPtr wait);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateFile(string name, int access, int share, IntPtr security, int how, int flags, IntPtr template);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern int GetFinalPathNameByHandle(IntPtr h, StringBuilder path, int size, int flags);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
}
