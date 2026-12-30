using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

/// <summary>Runs the real PC program for server/test/windows.test.js, with its settings in a folder of the test's own. Never installed, and never as Windows itself.</summary>
static class AgentTest {
    static object Get(object o, string f) { return o.GetType().GetField(f, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(o); }
    [STAThread] static int Main(string[] a) {
        if (a[0] == "exit") return Exit();
        var c = Server.Enroll(a[1], a[2], a[3], a[4], a[5], File.Exists(Path.Combine(Config.Dir, "config.dat")) ? Config.Load() : null); c.Save(); Console.WriteLine(c.Name); if (a[0] == "again") return 0;
        new Thread(() => { Console.In.ReadToEnd(); Environment.Exit(0); }) { IsBackground = true }.Start(); // ends with the test
        int idle; if (int.TryParse(Environment.GetEnvironmentVariable("MYPCS_IDLE"), out idle)) Session.Idle = idle;
        new Agent(Config.Load()).Run(); return 0;
    }
    /// <summary>Exit on the tray icon asks Windows to stop the service, and nothing else.</summary>
    static int Exit() {
        ProcessStartInfo asked = null; Tray.Run = i => { asked = i; throw new Win32Exception(1223); }; // 1223: the person chose No
        using (var tray = new Tray()) {
            var menu = ((NotifyIcon)Get(Get(tray, "icon"), "icon")).ContextMenuStrip; menu.Items[menu.Items.Count - 1].PerformClick(); for (int i = 0; i < 100 && asked == null; i++) Thread.Sleep(50);
            Console.WriteLine(asked == null ? "nothing asked" : Path.GetFileName(asked.FileName) + " " + asked.Arguments + " " + asked.Verb); return 0;
        }
    }
}
