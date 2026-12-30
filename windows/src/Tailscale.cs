using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

/// <summary>Drives the Tailscale program already on this PC. Touches only the online link to PopIn.</summary>
static class Tailscale {
    public const int Port = 8420; const string Ours = "127.0.0.1:8420"; public const string Own = @"SOFTWARE\My PCs Admin";
    public static string Exe = Path.Combine(Install.ProgramFiles("Tailscale"), "tailscale.exe");
    public static bool Installed { get { return File.Exists(Exe); } }

    static Dictionary<string, object> Json(string args) {
        var s = Install.Run(Exe, args, false); var i = s.IndexOf('{');
        return (i < 0 ? null : new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(s.Substring(i)) as Dictionary<string, object>) ?? new Dictionary<string, object>();
    }
    /// <summary>This PC's address, such as my-pc.tail1234.ts.net. Explains what to do when Tailscale is not ready.</summary>
    public static string Name() {
        var s = Json("status --json"); object state, self, dns = null; s.TryGetValue("BackendState", out state);
        if ((state as string) == "NeedsLogin") throw new Exception("Tailscale is installed but not signed in. Click its icon by the clock, sign in with your free account, then press Turn on again. No icon? Open Tailscale from the Start menu.");
        if ((state as string) != "Running") throw new Exception("Tailscale is not connected. Click its icon by the clock, choose Connect, then press Turn on again. No icon? Open Tailscale from the Start menu.");
        if (s.TryGetValue("Self", out self) && self is Dictionary<string, object>) ((Dictionary<string, object>)self).TryGetValue("DNSName", out dns);
        var name = (dns as string ?? "").TrimEnd('.');
        if (!Regex.IsMatch(name, @"^[a-z0-9-]+(\.[a-z0-9-]+)*\.ts\.net$")) throw new Exception("Tailscale did not give this PC an address. Turn on MagicDNS in the Tailscale admin console, then press the button again.");
        return name;
    }
    static string Links() { return Install.Run(Exe, "serve status --json", false); }
    public static bool IsOn { get { return Links().Contains(Ours); } }

    static readonly object gate = new object(); static Process waiting; static bool cancelled;
    /// <summary>Stops waiting for the owner to allow the link in the browser, and starts nothing new.</summary>
    public static void Cancel() { lock (gate) { cancelled = true; if (waiting != null) try { waiting.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } } }

    /// <summary>Turns the link on. The first time, Tailscale gives a page where the owner has to allow it; approve is called with that page.</summary>
    public static void On(Action<string> approve, int waitSeconds = 300) {
        var now = Links(); if (now.Contains(":443\"") && !now.Contains(Ours)) throw new Exception("Tailscale on this PC already shares something else at that address. Turn that off first.");
        RememberUnattended(!now.Contains(Ours)); Install.Run(Exe, "set --unattended"); // keeps it connected when nobody is signed in to Windows
        var all = new StringBuilder(); bool asked = false;
        using (var p = new Process { StartInfo = new ProcessStartInfo(Exe, "funnel --bg " + Port) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } }) {
            DataReceivedEventHandler line = (s, e) => {
                if (e.Data == null) return; string open = null;
                lock (all) { all.AppendLine(e.Data); var m = Regex.Match(e.Data, @"https://login\.tailscale\.com/[^\s""]+"); if (m.Success && !asked) { asked = true; open = m.Value; } }
                if (open != null) approve(open);
            };
            p.OutputDataReceived += line; p.ErrorDataReceived += line; lock (gate) { if (cancelled) throw new Exception("Nothing was changed."); p.Start(); waiting = p; }
            try {
                p.BeginOutputReadLine(); p.BeginErrorReadLine();
                if (!p.WaitForExit(waitSeconds * 1000)) { p.Kill(); throw new Exception(asked ? "Tailscale is still waiting for you to allow this in the browser. Allow it there, then press Turn on again." : "Tailscale did not answer. Press Turn on again."); }
                p.WaitForExit(); if (p.ExitCode != 0) lock (all) throw new Exception("Tailscale could not turn it on: " + all.ToString().Trim());
            } finally { lock (gate) waiting = null; }
        }
        if (!IsOn) throw new Exception("Tailscale did not turn it on. " + (asked ? "Allow it in the browser page that opened, then press Turn on again." : all.ToString().Trim()));
    }
    /// <summary>Turns the link off and puts Tailscale's own setting back. Fails if Tailscale cannot be asked, rather than leaving the link behind unnoticed.</summary>
    public static void Off() {
        if (Installed) {
            if (Install.Run(Exe, "serve status --json").Contains(Ours)) Install.Run(Exe, "funnel --https=443 off");
            if (WeSetUnattended) Install.Run(Exe, "set --unattended=false");
        }
        Install.Machine.DeleteSubKeyTree(Own, false);
    }
    public static bool IsClean { get { using (var k = Install.Machine.OpenSubKey(Own)) if (k != null) return false; return !Installed || !Install.Run(Exe, "serve status --json").Contains(Ours); } }
    static bool Noted(string what) { using (var k = Install.Machine.OpenSubKey(Own)) return k != null && k.GetValue(what) != null; }
    static bool WeSetUnattended { get { return Noted("SetUnattended"); } }
    /// <summary>An early version turned that setting on without writing it down. When nobody can tell whose choice it was, it is left alone and the owner is told. Ask before Off.</summary>
    public static string Unsure() {
        if (!Installed || WeSetUnattended || Noted("WasUnattended") || !IsOn || Unattended() != true) return "";
        return "Tailscale is still set to stay connected when nobody is signed in to Windows. PopIn may have turned that on. If you do not want it, click the Tailscale icon by the clock, then Preferences, and turn off \"Run unattended\".";
    }
    /// <summary>Null when Tailscale does not say. It calls this setting ForceDaemon and leaves it out when it is off.</summary>
    static bool? Unattended() { var prefs = Json("debug prefs"); object on; if (prefs.Count == 0) return null; return prefs.TryGetValue("ForceDaemon", out on) && on is bool && (bool)on; }
    /// <summary>Off now: we are about to turn it on. On before our link was: the owner's own choice. On together with our link: nobody can tell, so nothing is written down.</summary>
    static void RememberUnattended(bool beforeUs) {
        var on = Unattended(); if (on == null || WeSetUnattended || (on == true && !beforeUs)) return;
        using (var k = Install.Machine.CreateSubKey(Own)) k.SetValue(on == true ? "WasUnattended" : "SetUnattended", 1, RegistryValueKind.DWord);
    }
}
