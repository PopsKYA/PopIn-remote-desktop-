using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;
#if ADMIN
[assembly: AssemblyTitle("PopIn Admin Uninstall")]
#elif !TEST
[assembly: AssemblyTitle("PopIn User Uninstall")]
#endif

/// <summary>One file to double-click, built once for each program: PopIn Admin Uninstall and PopIn User Uninstall. Finds its program on this PC and starts that program's own uninstaller, the same one Windows Settings uses, which asks before it removes anything. Removes nothing itself.</summary>
static class Uninstall {
    static readonly string[][] Programs = { new[] { "MyPCsAdmin", "PopIn Admin" }, new[] { "MyPCsUser", "PopIn User" } };
#if ADMIN
    const int Mine = 0;
#else
    const int Mine = 1;
#endif
    // Tests replace these.
    public static RegistryKey Machine = Registry.LocalMachine;
    public static Action<string> Tell = s => MessageBox.Show(s, "PopIn Uninstall", MessageBoxButtons.OK, MessageBoxIcon.Information); public static Action<string> Start = exe => { using (var p = Process.Start(new ProcessStartInfo(exe, "/uninstall") { UseShellExecute = true })) p.WaitForExit(); };

    /// <summary>The uninstaller Windows has on record, which only an administrator can have put there. Null when that program is not installed.</summary>
    static string Find(string id) {
        using (var k = Machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + id)) { var m = Regex.Match(k == null ? "" : k.GetValue("UninstallString") as string ?? "", "^\"(.+\\\\uninstall\\.exe)\" /uninstall$", RegexOptions.IgnoreCase); return m.Success && File.Exists(m.Groups[1].Value) ? m.Groups[1].Value : null; }
    }
    /// <summary>which: 0 for PopIn Admin, 1 for PopIn User.</summary>
    public static void Go(int which) {
        var exe = Find(Programs[which][0]); var other = Programs[1 - which];
        if (exe == null) { Tell(Programs[which][1] + " is not installed on this PC." + (Find(other[0]) != null ? "\n\n" + other[1] + " is. To remove that one, use " + other[1] + " Uninstall." : "")); return; }
        try { Start(exe); } catch (Win32Exception e) { if (e.NativeErrorCode != 1223) Tell(e.Message); } // 1223: the person chose No when Windows asked
    }
    [STAThread] static void Main() { Application.EnableVisualStyles(); Go(Mine); }
}
