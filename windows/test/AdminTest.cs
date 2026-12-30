using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.ServiceProcess;
using System.Threading;
using System.Windows.Forms;

/// <summary>Runs the real PopIn window for server/test/windows.test.js, with a pretend service and a pretend Tailscale. args: a folder of the test's own, and the online address.</summary>
static class AdminTest {
    static object Get(object o, string f) { return o.GetType().GetField(f, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(o); }
    static void Pump(Func<bool> until, double seconds) { for (var w = Stopwatch.StartNew(); !until() && w.Elapsed.TotalSeconds < seconds; Thread.Sleep(20)) Application.DoEvents(); }
    [STAThread] static int Main(string[] a) {
        var server = new TcpListener(IPAddress.Loopback, 0); server.Start(); new Thread(() => { while (true) try { server.AcceptTcpClient().Close(); } catch (Exception) { return; } }) { IsBackground = true }.Start();
        File.WriteAllText(Path.Combine(a[0], "status.json"), "{\"pcs\":1,\"online\":1,\"waiting\":0,\"address\":\"" + a[1] + "\",\"sessions\":[]}");
        AdminApp.Port = ((IPEndPoint)server.LocalEndpoint).Port; AdminApp.Service = "NoSuchService"; AdminApp.Name = "PopInTest" + Process.GetCurrentProcess().Id; AdminApp.ToolName = "PopInTestTool"; AdminApp.Data = a[0]; AdminApp.Tailscale = @"C:\Pretend"; AdminApp.TailscaleIcon = "pretend";
        var state = ServiceControllerStatus.Running; var ran = new List<string>(); AdminApp.ServiceState = () => state;
        AdminApp.Run = i => { lock (ran) ran.Add(Path.GetFileName(i.FileName) + " " + i.Arguments + " " + i.Verb); if (i.Arguments.StartsWith("stop ")) state = ServiceControllerStatus.Stopped; return Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true }); };
        bool ended = false; var app = new AdminApp(OneCopy.Start(AdminApp.Name), false); app.ThreadExit += (s, e) => ended = true; Pump(() => ran.Count >= 2, 4);
        var menu = ((NotifyIcon)Get(Get(app, "tray"), "icon")).ContextMenuStrip; menu.Items[menu.Items.Count - 1].PerformClick(); Pump(() => ended, 8);
        foreach (var r in ran) Console.WriteLine(r.Trim()); Console.WriteLine(ended ? "closed" : "still open"); app.Dispose(); return 0;
    }
}
