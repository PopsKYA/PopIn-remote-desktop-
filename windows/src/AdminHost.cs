using System;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Windows.Forms;

/// <summary>Windows service that keeps the server running.</summary>
sealed class AdminHost : ServiceBase {
    Process node; volatile bool stopping;
    AdminHost() { ServiceName = "MyPCsAdmin"; }
    protected override void OnStart(string[] args) {
        var dir = Path.GetDirectoryName(Application.ExecutablePath); var i = new ProcessStartInfo(Path.Combine(dir, "node.exe"), "\"" + Path.Combine(dir, @"src\main.js") + "\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir, RedirectStandardError = true };
        i.EnvironmentVariables["DATA_DIR"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "My PCs Admin");
        i.EnvironmentVariables["HOST"] = File.ReadAllText(Path.Combine(dir, "listen.txt")).Trim(); i.EnvironmentVariables["QUIET_SETUP"] = "1";
        node = new Process { StartInfo = i, EnableRaisingEvents = true };
        node.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) Log(Path.Combine(i.EnvironmentVariables["DATA_DIR"], "errors.log"), e.Data); };
        node.Exited += (s, e) => { if (!stopping) Environment.Exit(1); }; // Windows then restarts the service
        node.Start(); node.BeginErrorReadLine();
    }
    /// <summary>Adds a line. Once the file passes 1.5 MB, only the last 1 MB is kept.</summary>
    public static void Log(string path, string line) {
        const int Keep = 1 << 20;
        try {
            if (File.Exists(path) && new FileInfo(path).Length > Keep * 3 / 2) {
                var b = new byte[Keep]; int n = 0, r; using (var f = File.OpenRead(path)) { f.Seek(-Keep, SeekOrigin.End); while (n < Keep && (r = f.Read(b, n, Keep - n)) > 0) n += r; }
                var from = Array.IndexOf(b, (byte)10, 0, n) + 1; using (var f = File.Create(path)) f.Write(b, from, n - from);
            }
            File.AppendAllText(path, DateTime.Now.ToString("s") + " " + (line.Length > 4000 ? line.Substring(0, 4000) + "..." : line) + "\r\n");
        } catch (Exception) { } // a full disk must not stop the server
    }
    protected override void OnStop() { stopping = true; try { if (!node.HasExited) { node.Kill(); node.WaitForExit(5000); } } catch (InvalidOperationException) { } }
    static void Main() { ServiceBase.Run(new AdminHost()); }
}
