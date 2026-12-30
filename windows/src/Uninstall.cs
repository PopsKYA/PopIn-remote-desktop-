using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;
[assembly: AssemblyTitle("PopIn Uninstall")]

/// <summary>One file to double-click. Finds what is installed on this PC and starts its own uninstaller, the same one Windows Settings uses. Removes nothing itself.</summary>
static class Uninstall {
    // Tests replace these.
    public static RegistryKey Machine = Registry.LocalMachine; public static Func<string, DialogResult> Ask = s => MessageBox.Show(s, "PopIn Uninstall", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
    public static Action<string> Tell = s => MessageBox.Show(s, "PopIn Uninstall", MessageBoxButtons.OK, MessageBoxIcon.Information); public static Action<string> Start = exe => { using (var p = Process.Start(new ProcessStartInfo(exe, "/uninstall") { UseShellExecute = true })) p.WaitForExit(); };

    /// <summary>The uninstaller Windows has on record, which only an administrator can have put there. Null when that program is not installed.</summary>
    static string Find(string id) {
        using (var k = Machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + id)) { var m = Regex.Match(k == null ? "" : k.GetValue("UninstallString") as string ?? "", "^\"(.+\\\\uninstall\\.exe)\" /uninstall$", RegexOptions.IgnoreCase); return m.Success && File.Exists(m.Groups[1].Value) ? m.Groups[1].Value : null; }
    }
    public static void Go() {
        var found = new[] { new { Name = "PopIn User", What = "This PC can then no longer be reached.", Exe = Find("MyPCsUser") }, new { Name = "PopIn Admin", What = "This deletes all logins and your PC list, and none of your PCs can be reached any more.", Exe = Find("MyPCsAdmin") } }.Where(f => f.Exe != null).ToArray();
        if (found.Length == 0) { Tell("PopIn is not installed on this PC."); return; }
        foreach (var f in found) {
            // With only one installed there is nothing to choose, and its own uninstaller asks before it does anything.
            if (found.Length > 1 && Ask("Both PopIn Admin and PopIn User are on this PC.\n\nRemove " + f.Name + "? " + f.What) != DialogResult.Yes) continue;
            try { Start(f.Exe); } catch (Win32Exception e) { if (e.NativeErrorCode != 1223) Tell(e.Message); } // 1223: the person chose No when Windows asked
        }
    }
    [STAThread] static void Main() { Application.EnableVisualStyles(); Go(); }
}
