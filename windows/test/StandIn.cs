using System;
using System.IO;
using System.Linq;
using System.Threading;

/// <summary>Plays sc, netsh, powercfg or Tailscale, depending on its file name, and keeps what it was told in the state folder. Any other name just runs until it is closed.</summary>
static class StandIn {
    static string state, all;
    static string At(string f) { return Path.Combine(state, f); }
    static int Say(string s, int code = 0) { Console.WriteLine(s); return code; }
    static int Main(string[] a) {
        var me = System.Reflection.Assembly.GetExecutingAssembly().Location; state = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(me)), "state"); all = string.Join(" ", a);
        switch (Path.GetFileNameWithoutExtension(me).ToLowerInvariant()) {
            case "sc": return Refused() ? Say("FAILED 5: Access is denied.", 5) : Sc(a);
            case "netsh": return Netsh(a);
            case "powercfg": return Power(a);
            case "tailscale": return File.Exists(At("down")) ? Say("failed to connect to local Tailscale service", 1) : Tail(a);
            default: if (a.Length > 1 && a[0] == "wait") System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(a[1], "funnel --bg 8420") { UseShellExecute = false, CreateNoWindow = true }); Thread.Sleep(60000); return 0;
        }
    }
    static bool Refused() { return File.Exists(At("refuse")) && all.Contains(File.ReadAllText(At("refuse"))); }
    static string Option(string[] a, string name) { var i = Array.IndexOf(a, name); return i < 0 ? null : a[i + 1]; }
    static int Sc(string[] a) {
        var f = At("service " + a[1]); bool there = File.Exists(f);
        if (a[0] == "create" && there) return Say("[SC] CreateService FAILED 1073:", 1073);
        if (a[0] != "create" && !there) return Say("[SC] OpenService FAILED 1060:", 1060);
        var now = there ? File.ReadAllLines(f) : new[] { "STOPPED", "", "" };
        switch (a[0]) {
            case "create": case "config": now[1] = Option(a, "binPath=") ?? now[1]; now[2] = Option(a, "obj=") ?? now[2]; break;
            case "start": if (!File.Exists(now[1].Split('"')[1])) return Say("[SC] StartService FAILED 2:", 2); now[0] = "RUNNING"; break;
            case "stop": now[0] = "STOPPED"; break;
            case "query": return Say("SERVICE_NAME: " + a[1] + "\r\n        STATE              : " + now[0]);
            case "delete": File.Delete(f); return 0;
        }
        File.WriteAllLines(f, now); return 0;
    }
    static int Netsh(string[] a) {
        var rules = File.ReadAllLines(At("rules")).ToList(); Func<string, string> of = n => { var x = a.FirstOrDefault(s => s.StartsWith(n + "=")); return x == null ? null : x.Substring(n.Length + 1); };
        string name = of("name"), program = of("program"); Predicate<string> hit = r => (name == "all" || r.Split('|')[0] == name) && (program == null || r.Split('|')[1] == program);
        switch (a[2]) {
            case "show": return rules.Exists(hit) ? Say("Rule Name: " + name) : Say("No rules match the specified criteria.", 1);
            case "add": rules.Add(name + "|" + program); break;
            case "delete": if (rules.RemoveAll(hit) == 0) return Say("No rules match the specified criteria.", 1); break;
        }
        File.WriteAllLines(At("rules"), rules); return 0;
    }
    static int Power(string[] a) {
        var f = At("armed"); if (a[0] == "/devicequery") return Say(a[1] == "wake_programmable" ? "Test Card" : File.Exists(f) ? "Test Card" : "NONE");
        if (a[0] == "/deviceenablewake" && a[1] == "Test Card") File.WriteAllText(f, ""); else if (a[0] == "/devicedisablewake" && a[1] == "Test Card") File.Delete(f); else return Say("unknown: " + all, 1); return 0;
    }
    static int Tail(string[] a) {
        var s = File.ReadAllLines(At("tailscale")); // link, unattended
        if (all == "serve status --json") return Say(s[0] == "on" ? "{\"Web\":{\"pc.ts.net:443\":{\"Handlers\":{\"/\":{\"Proxy\":\"http://127.0.0.1:8420\"}}}}}" : "{}");
        if (all == "debug prefs") return Say(s[1] == "on" ? "{\"ForceDaemon\":true}" : "{\"WantRunning\":true}");
        if (all == "funnel --bg 8420") { if (File.Exists(At("wait"))) { File.WriteAllText(At("wait"), "waiting"); Thread.Sleep(5000); s = File.ReadAllLines(At("tailscale")); } s[0] = "on"; } // "wait": the owner allows it in the browser after 5 seconds
         else if (all == "funnel --https=443 off") s[0] = "off"; else if (all == "set --unattended") s[1] = "on"; else if (all == "set --unattended=false") s[1] = "off"; else return Say("unknown: " + all, 1);
        File.WriteAllLines(At("tailscale"), s); return 0;
    }
}
