using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

/// <summary>Turning a PC on over the network. The background program (built with /define:AGENT) only reads the settings and can send a packet; only the installer changes anything.
/// Nothing here can see or change the mainboard's own BIOS settings, and those decide whether a PC that is shut down can be turned on.</summary>
static partial class Wake {
#if AGENT
    static RegistryKey Machine { get { return Registry.LocalMachine; } }
#else
    static RegistryKey Machine { get { return Install.Machine; } }
#endif
    const string Cards = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}", Fast = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", FastName = "HiberbootEnabled", Caps = "PnPCapabilities";
    const int NoPower = 0x8, NoWake = 0x10; // PnPCapabilities: Windows may not switch the card to low power; the card may not wake the PC
    const string Magic = "*WakeOnMagicPacket", Standby = "*ModernStandbyWoLMagicPacket";
    // From fully off there is no standard name, so each maker has its own: newer Intel, Realtek, older Intel.
    static readonly string[] FromOff = { "WakeOnMagicPacketFromS5", "S5WakeOnLan", "*S5WakeOnLan", "EnablePME" };

    public sealed class Card { public string Id, Path, Name, Mac, Subnet; public bool Wifi, Magic; public string Off; }
    public sealed class Net { public string Mac = "", Subnet = ""; }
    public sealed class Route { public IPAddress From; public IPEndPoint[] To; }
    // Tests replace these two.
    public static Func<string, Net> Look = LookUp;
    public static Func<List<Route>> Routes = AllRoutes;

    /// <summary>This PC's real network cards. VPNs, Tailscale, virtual machines and Bluetooth are left out, and so are cards that are switched off or no longer there.</summary>
    public static List<Card> List() {
        var found = new List<Card>();
        using (var all = Machine.OpenSubKey(Cards)) if (all != null) foreach (var n in all.GetSubKeyNames().Where(n => Regex.IsMatch(n, @"^\d{4}$"))) using (var k = all.OpenSubKey(n)) {
            if (k == null) continue;
            int traits = Num(k, "Characteristics", 0), type = Num(k, "*IfType", 0), medium = Num(k, "*PhysicalMediaType", 0); var id = k.GetValue("NetCfgInstanceId") as string;
            bool wifi = type == 71, wired = type == 6 && (medium == 14 || medium == 0);
            if (id == null || (traits & 4) == 0 || (traits & 1) != 0 || (!wifi && !wired)) continue; // 4: a real device, 1: made of software
            var net = Look(id); if (net == null || net.Mac.Length != 17) continue;
            var off = FromOff.FirstOrDefault(f => Has(k, f)); bool allowed = (Num(k, Caps, 0) & (NoPower | NoWake)) == 0;
            found.Add(new Card { Id = id, Path = Cards + @"\" + n, Name = NameOf(k), Mac = net.Mac, Subnet = net.Subnet, Wifi = wifi, Magic = allowed && On(k, Magic), Off = off == null ? "unknown" : On(k, off) ? "yes" : "no" });
        }
        return found.OrderBy(c => c.Wifi).ToList();
    }
    /// <summary>Fast Startup is only really in use when hibernation is on too.</summary>
    public static bool FastStartup() {
        using (var p = Machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power")) using (var f = Machine.OpenSubKey(Fast)) using (var rule = Machine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\System")) {
            bool hibernate = p == null || Num(p, "HibernateEnabled", Num(p, "HibernateEnabledDefault", 1)) != 0;
            return hibernate && ((rule != null && Num(rule, FastName, 0) == 1) || f == null || Num(f, FastName, 1) != 0);
        }
    }
    /// <summary>What this PC tells the server when it connects. Card addresses only, no names.</summary>
    public static object Report() {
        return new { type = "wake", fast = FastStartup(), adapters = List().Take(8).Select(c => new { mac = c.Mac, subnet = c.Subnet, wifi = c.Wifi, magic = c.Magic, off = c.Off }).ToArray() };
    }

    static int asked; // when the last packets went out
    /// <summary>The server asks this PC to turn on another one in this house. All it can name is up to four card addresses, once every three seconds; nothing is sent back.</summary>
    public static bool Ask(Dictionary<string, object> m) {
        object v; var list = m.TryGetValue("macs", out v) && !(v is string) ? v as IEnumerable : null; if (list == null) return false;
        var macs = list.Cast<object>().Select(o => Clean(o as string)).Where(s => s != null).Distinct().Take(4).ToArray(); if (macs.Length == 0) return false;
        int now = Environment.TickCount | 1, last = asked; if ((last != 0 && unchecked((uint)(now - last)) < 3000) || Interlocked.CompareExchange(ref asked, now, last) != last) return false;
        Task.Run(() => Send(macs)); return true;
    }
    /// <summary>"AA:BB:CC:DD:EE:FF", or null for anything that is not one network card's own address.</summary>
    public static string Clean(string s) {
        if (s == null || !Regex.IsMatch(s, @"\A[0-9A-Fa-f]{2}([:-])([0-9A-Fa-f]{2}\1){4}[0-9A-Fa-f]{2}\z")) return null;
        s = s.Replace('-', ':').ToUpperInvariant(); return s == "00:00:00:00:00:00" || (Convert.ToByte(s.Substring(0, 2), 16) & 1) != 0 ? null : s;
    }
    public static byte[] Packet(string mac) {
        var m = Clean(mac); if (m == null) throw new ArgumentException("Not a network card address");
        return Enumerable.Repeat((byte)255, 6).Concat(Enumerable.Repeat(m.Split(':').Select(b => Convert.ToByte(b, 16)), 16).SelectMany(b => b)).ToArray();
    }
    /// <summary>Three times, a tenth of a second apart, on every network this PC is on. Returns how many packets went out. One network failing does not stop the others.</summary>
    public static int Send(string[] macs) {
        int sent = 0; var packets = macs.Select(Packet).ToArray(); var routes = Routes();
        for (int i = 0; i < 3; i++) {
            if (i > 0) Thread.Sleep(100);
            foreach (var r in routes) try {
                using (var u = new UdpClient(new IPEndPoint(r.From, 0)) { EnableBroadcast = true }) foreach (var p in packets) foreach (var to in r.To) try { u.Send(p, p.Length, to); sent++; } catch (SocketException) { }
            } catch (SocketException) { }
        }
        return sent;
    }

    static List<Route> AllRoutes() {
        return Up().SelectMany(n => Addresses(n)).Where(a => Bits(a) < 31).Select(a => new Route { From = a.Address, To = new[] { new IPEndPoint(Mask(a, true), 9), new IPEndPoint(IPAddress.Broadcast, 9) } }).ToList();
    }
    static Net LookUp(string id) {
        var n = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase)); if (n == null) return null;
        var mac = MacOf(n); if (Clean(mac) == null) return null;
        // With a virtual machine switch the card's network address moves to a stand-in that has the same card address.
        var a = Addresses(n).Concat(Up().Where(i => MacOf(i) == mac).SelectMany(i => Addresses(i))).FirstOrDefault(i => Bits(i) >= 8 && Bits(i) < 31);
        return new Net { Mac = mac, Subnet = a == null ? "" : Mask(a, false) + "/" + Bits(a) };
    }
    static IEnumerable<NetworkInterface> Up() { return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback); }
    static string MacOf(NetworkInterface n) { return string.Join(":", n.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2"))); }
    static IEnumerable<UnicastIPAddressInformation> Addresses(NetworkInterface n) {
        return n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !(a.Address.GetAddressBytes()[0] == 169 && a.Address.GetAddressBytes()[1] == 254)); // 169.254: no network found
    }
    static int Bits(UnicastIPAddressInformation a) { return a.IPv4Mask.GetAddressBytes().Sum(b => Convert.ToString(b, 2).Count(c => c == '1')); }
    static IPAddress Mask(UnicastIPAddressInformation a, bool broadcast) { byte[] ip = a.Address.GetAddressBytes(), m = a.IPv4Mask.GetAddressBytes(); return new IPAddress(ip.Select((b, i) => (byte)(broadcast ? b | ~m[i] : b & m[i])).ToArray()); }

    static int Num(RegistryKey k, string name, int none) { int n; var v = k.GetValue(name); return v is int ? (int)v : int.TryParse(v as string, out n) ? n : none; }
    /// <summary>Whether the card's driver has this setting at all, and offers 1 for "on".</summary>
    static bool Has(RegistryKey k, string name) {
        using (var p = k.OpenSubKey(@"Ndi\params\" + name)) using (var choices = p == null ? null : p.OpenSubKey("Enum")) return p == null ? k.GetValue(name) != null : choices == null || choices.GetValue("1") != null;
    }
    /// <summary>A setting nobody has touched is not written down; then the driver's own default counts.</summary>
    static bool On(RegistryKey k, string name) { using (var p = k.OpenSubKey(@"Ndi\params\" + name)) return Num(k, name, p == null ? 0 : Num(p, "default", 0)) == 1; }
    /// <summary>The name powercfg uses. A second card of the same kind has "#2" at the end, which only this one shows.</summary>
    static string NameOf(RegistryKey k) {
        var dev = k.GetValue("DeviceInstanceID") as string; using (var e = dev == null ? null : Machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + dev)) return (e == null ? null : e.GetValue("FriendlyName") as string) ?? k.GetValue("DriverDesc") as string ?? "";
    }
}

#if !AGENT
/// <summary>For the installer: lets the wired cards wake this PC and turns Fast Startup off, remembering every old value first. Cards are never restarted, so nobody is cut off; it counts after the PC's next restart.</summary>
static partial class Wake {
    // Its own key: the uninstaller deletes "My PCs" and "My PCs User" for other settings.
    const string Memory = @"SOFTWARE\My PCs Wake", Windows = "Windows", Undoing = "Undoing", Armed = "Armed";

    /// <summary>Returns what the owner should know, in plain words. It cannot say the PC will turn on, because that depends on the BIOS.</summary>
    public static string Enable() {
        if (Undoing_()) Restore(); // an uninstall that stopped halfway
        Set(Windows, Fast, FastName, 0);
        var wired = List().Where(c => !c.Wifi).ToList(); string cannot = "";
        foreach (var c in wired) {
            bool magic; using (var k = Machine.OpenSubKey(c.Path)) {
                magic = Has(k, Magic);
                foreach (var name in new[] { Magic, Standby }.Concat(FromOff)) if (Has(k, name) && !On(k, name)) Set(c.Id, c.Path, name, 1);
                int caps = Num(k, Caps, 0); if ((caps & (NoPower | NoWake)) != 0) Set(c.Id, c.Path, Caps, caps & ~(NoPower | NoWake));
            }
            if (!magic) cannot = "The driver of this PC's wired network card has no wake setting, so it may not work. ";
            Arm(c);
        }
        return (wired.Count == 0 ? "This PC has no wired network card in use. Over Wi-Fi it can be woken from sleep at best, not turned on. " : cannot)
            + (FastStartup() ? "A rule set on this PC keeps Fast Startup on, so it cannot be turned on after a shutdown. " : "")
            + "Restart this PC once. Then check its BIOS settings by hand; this program cannot see or change those.";
    }
    /// <summary>Puts every old value back, except where the owner has chosen something else since. Forgets each one only after checking it is back.</summary>
    public static void Restore() {
        string[] ids; using (var m = Machine.OpenSubKey(Memory)) { if (m == null) return; ids = m.GetSubKeyNames(); }
        // First forget what the owner changed later. Done once: taking back the wake permission below can make Windows change one of these values itself.
        if (!Undoing_()) {
            foreach (var id in ids) using (var own = Machine.OpenSubKey(Memory + @"\" + id, true)) using (var k = Open(id, false)) {
                bool taken = false; foreach (var n in Names(own)) if (k == null || !Same(k.GetValue(n), own.GetValue("New " + n))) { Forget(own, n); taken |= n == Caps; }
                if (k == null || taken) own.DeleteValue(Armed, false);
            }
            using (var m = Machine.OpenSubKey(Memory, true)) m.SetValue(Undoing, 1);
        }
        foreach (var id in ids) using (var own = Machine.OpenSubKey(Memory + @"\" + id, true)) {
            var card = own.GetValue(Armed) as string;
            if (card != null) {
                object caps; using (var k = Open(id, false)) caps = k == null ? null : k.GetValue(Caps);
                if (Query("wake_armed").Contains(card)) { PowerCfg("/devicedisablewake \"" + card + "\"", true); if (Query("wake_armed").Contains(card)) throw new Exception("Windows still lets " + card + " wake this PC."); }
                if (!Names(own).Contains(Caps)) using (var k = Open(id, true)) if (k != null) Write(k, Caps, caps); // not ours, so left as it was a moment ago
                own.DeleteValue(Armed);
            }
            using (var k = Open(id, true)) foreach (var n in Names(own)) { var old = own.GetValue("Old " + n); if (k != null) Write(k, n, old, old == null ? RegistryValueKind.Unknown : own.GetValueKind("Old " + n)); Forget(own, n); }
        }
        Machine.DeleteSubKeyTree(Memory, false);
    }
    public static bool IsRestored() { using (var m = Machine.OpenSubKey(Memory)) return m == null; }

    static bool Undoing_() { using (var m = Machine.OpenSubKey(Memory)) return m != null && m.GetValue(Undoing) != null; }
    /// <summary>The place a remembered value belongs. A card is found by its own id, because its number can change; null if it is gone.</summary>
    static RegistryKey Open(string id, bool write) {
        if (id == Windows) return Machine.OpenSubKey(Fast, write);
        using (var all = Machine.OpenSubKey(Cards)) if (all != null) foreach (var n in all.GetSubKeyNames().Where(n => Regex.IsMatch(n, @"^\d{4}$"))) {
            using (var k = all.OpenSubKey(n)) if (k == null || !string.Equals(k.GetValue("NetCfgInstanceId") as string, id, StringComparison.OrdinalIgnoreCase)) continue;
            return Machine.OpenSubKey(Cards + @"\" + n, write);
        }
        return null;
    }
    /// <summary>Remembers, then changes. If it is different from what was wanted, that is the first time or the owner's later choice, so either way it is the value to go back to.</summary>
    static void Set(string id, string path, string name, int want) {
        using (var k = Machine.OpenSubKey(path, true)) {
            if (k == null) return; var now = k.GetValue(name); if (now != null && now.ToString() == want.ToString()) return;
            // Drivers keep these as text; Windows' own two are numbers.
            object next = now is int || name == Caps || name == FastName ? (object)want : want.ToString();
            using (var own = Machine.CreateSubKey(Memory + @"\" + id)) { Forget(own, name); if (now != null) own.SetValue("Old " + name, now, k.GetValueKind(name)); own.SetValue("New " + name, next); } // no "Old": there was no value
            k.SetValue(name, next);
        }
    }
    static void Write(RegistryKey k, string name, object v, RegistryValueKind kind = RegistryValueKind.Unknown) {
        if (Same(k.GetValue(name), v)) return;
        if (v == null) k.DeleteValue(name, false); else k.SetValue(name, v, kind);
        if (!Same(k.GetValue(name), v)) throw new Exception(name + " did not go back to its old value.");
    }
    static string[] Names(RegistryKey own) { return own.GetValueNames().Where(n => n.StartsWith("New ")).Select(n => n.Substring(4)).ToArray(); }
    static void Forget(RegistryKey own, string name) { own.DeleteValue("Old " + name, false); own.DeleteValue("New " + name, false); }
    static bool Same(object a, object b) { return a == null || b == null ? a == b : a.GetType() == b.GetType() && a.Equals(b); }

    /// <summary>Windows' own list of what may wake the PC, the "Allow this device to wake the computer" tick. Works at once, without a restart. Compared by card name, never by translated text.</summary>
    static void Arm(Card c) {
        if (c.Name == "" || c.Name.Contains("\"") || Query("wake_armed").Contains(c.Name) || !Query("wake_programmable").Contains(c.Name)) return;
        using (var own = Machine.CreateSubKey(Memory + @"\" + c.Id)) using (var k = Machine.OpenSubKey(c.Path)) {
            own.SetValue(Armed, c.Name); var before = k.GetValue(Caps);
            PowerCfg("/deviceenablewake \"" + c.Name + "\"", false); // if refused, the registry setting above does it after the restart
            // Windows may write the same permission into the registry by itself. That is our doing too, not a later choice by the owner.
            var after = k.GetValue(Caps); if (after == null || Same(before, after)) return;
            if (own.GetValue("New " + Caps) == null && before != null) own.SetValue("Old " + Caps, before);
            own.SetValue("New " + Caps, after);
        }
    }
    static string PowerCfg(string args, bool mustWork) { return Install.Run(Path.Combine(Install.Tools, "powercfg.exe"), args, mustWork); }
    static HashSet<string> Query(string what) { return new HashSet<string>(PowerCfg("/devicequery " + what, false).Split('\n').Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase); }
}
#endif
