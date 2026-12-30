using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Web.Script.Serialization;

[assembly: TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyProduct("PopIn")]

static class Json {
    public static string Write(object o) { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(o); }
    public static Dictionary<string, object> Read(string s) {
        var d = new JavaScriptSerializer { MaxJsonLength = 8000000, RecursionLimit = 20 }.DeserializeObject(s) as Dictionary<string, object>;
        if (d == null) throw new FormatException("Not an object");
        return d;
    }
    public static string Str(this Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v as string ?? "" : ""; }
    public static double Num(this Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null && !(v is string) ? Convert.ToDouble(v) : 0; }
    public static bool Flag(this Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v is bool && (bool)v; }
}

/// <summary>P-256 keys and signatures in the same formats the browser and server use.</summary>
static class Keys {
    static readonly byte[] SpkiHead = Convert.FromBase64String("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE");

    static byte[] Blob(string magic, byte[] body) { return Encoding.ASCII.GetBytes(magic).Concat(BitConverter.GetBytes(32)).Concat(body).ToArray(); }
    static byte[] Point(string spki) {
        var b = Convert.FromBase64String(spki);
        if (b.Length != SpkiHead.Length + 64 || !b.Take(SpkiHead.Length).SequenceEqual(SpkiHead)) throw new CryptographicException("Unexpected key format");
        return b.Skip(SpkiHead.Length).ToArray();
    }
    public static string Spki(CngKey k) {
        var blob = k.Export(CngKeyBlobFormat.EccPublicBlob);
        return Convert.ToBase64String(SpkiHead.Concat(blob.Skip(8)).ToArray());
    }
    public static CngKey New(CngAlgorithm a) { return CngKey.Create(a, null, new CngKeyCreationParameters { ExportPolicy = CngExportPolicies.AllowPlaintextExport }); }
    public static byte[] ExportPrivate(CngKey k) { return k.Export(CngKeyBlobFormat.EccPrivateBlob); }
    public static CngKey ImportPrivate(byte[] b) { return CngKey.Import(b, CngKeyBlobFormat.EccPrivateBlob); }
    public static string Sign(CngKey k, string text) {
        using (var e = new ECDsaCng(k) { HashAlgorithm = CngAlgorithm.Sha256 }) return Convert.ToBase64String(e.SignData(Encoding.UTF8.GetBytes(text)));
    }
    public static bool Verify(string spki, byte[] data, byte[] sig) {
        using (var k = CngKey.Import(Blob("ECS1", Point(spki)), CngKeyBlobFormat.EccPublicBlob))
        using (var e = new ECDsaCng(k) { HashAlgorithm = CngAlgorithm.Sha256 }) return e.VerifyData(data, sig);
    }
    /// <summary>SHA-256 of the ECDH shared secret.</summary>
    public static byte[] Agree(CngKey mine, string theirSpki) {
        using (var their = CngKey.Import(Blob("ECK1", Point(theirSpki)), CngKeyBlobFormat.EccPublicBlob))
        using (var e = new ECDiffieHellmanCng(mine) { KeyDerivationFunction = ECDiffieHellmanKeyDerivationFunction.Hash, HashAlgorithm = CngAlgorithm.Sha256 }) return e.DeriveKeyMaterial(their);
    }
    public static byte[] Hmac(byte[] key, string text) { using (var h = new HMACSHA256(key)) return h.ComputeHash(Encoding.UTF8.GetBytes(text)); }
    public static bool Same(byte[] a, byte[] b) { if (a.Length != b.Length) return false; int d = 0; for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i]; return d == 0; }
    public static byte[] Random(int n) { var b = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }
    public const int Rounds = 310000;
    public static byte[] FromPassword(string pw, byte[] salt) { using (var d = new Rfc2898DeriveBytes(Encoding.UTF8.GetBytes(pw.Normalize(NormalizationForm.FormKC)), salt, Rounds, HashAlgorithmName.SHA256)) return d.GetBytes(32); }
}

/// <summary>AES-256-CBC then HMAC-SHA256, with a strict counter so messages cannot be replayed, dropped or reordered.</summary>
sealed class SecureLink {
    readonly byte[] sendKey, sendMac, readKey, readMac; ulong sent, read;
    public SecureLink(byte[] master, string session) {
        sendKey = Keys.Hmac(master, "p2c-enc|" + session); sendMac = Keys.Hmac(master, "p2c-mac|" + session);
        readKey = Keys.Hmac(master, "c2p-enc|" + session); readMac = Keys.Hmac(master, "c2p-mac|" + session);
    }
    static byte[] Counter(ulong n) { var b = BitConverter.GetBytes(n); Array.Reverse(b); return b; }
    static byte[] Tag(byte[] key, ulong n, byte[] data, int len) {
        using (var h = new HMACSHA256(key)) { var c = Counter(n); h.TransformBlock(c, 0, 8, null, 0); h.TransformFinalBlock(data, 0, len); return h.Hash; }
    }
    /// <summary>Must be called in the order the results are sent.</summary>
    public byte[] Seal(byte[] plain) {
        using (var aes = new AesCryptoServiceProvider { Key = sendKey }) using (var enc = aes.CreateEncryptor()) {
            var ct = enc.TransformFinalBlock(plain, 0, plain.Length); var o = new byte[16 + ct.Length + 32];
            Buffer.BlockCopy(aes.IV, 0, o, 0, 16); Buffer.BlockCopy(ct, 0, o, 16, ct.Length);
            Buffer.BlockCopy(Tag(sendMac, sent++, o, 16 + ct.Length), 0, o, 16 + ct.Length, 32); return o;
        }
    }
    public byte[] Open(byte[] m) {
        if (m.Length < 64) throw new CryptographicException("Short message");
        var tag = new byte[32]; Buffer.BlockCopy(m, m.Length - 32, tag, 0, 32);
        if (!Keys.Same(tag, Tag(readMac, read, m, m.Length - 32))) throw new CryptographicException("Message check failed");
        read++;
        var iv = new byte[16]; Buffer.BlockCopy(m, 0, iv, 0, 16);
        using (var aes = new AesCryptoServiceProvider { Key = readKey, IV = iv }) using (var dec = aes.CreateDecryptor()) return dec.TransformFinalBlock(m, 16, m.Length - 48);
    }
}

/// <summary>This PC's settings. Readable only by Windows itself and administrators, and encrypted for this machine.</summary>
sealed class Config {
#if TEST
    public static readonly string Dir = Environment.GetEnvironmentVariable("MYPCS_DIR"); // never in a real build: anyone signed in could point it somewhere else
#else
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "My PCs User");
#endif
    static string PathOf { get { return Path.Combine(Dir, "config.dat"); } }
    public static string StatusPath { get { return Path.Combine(Dir, "status.txt"); } }
    public string Server, Name, TicketKey; public int PcId; public byte[] Key, Salt, PasswordKey;

    public static Config Load() {
        var d = Json.Read(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(PathOf), null, DataProtectionScope.LocalMachine)));
        return new Config { Server = d.Str("server"), Name = d.Str("name"), TicketKey = d.Str("ticketKey"), PcId = (int)d.Num("pcId"),
            Key = Convert.FromBase64String(d.Str("key")), Salt = Convert.FromBase64String(d.Str("salt")), PasswordKey = Convert.FromBase64String(d.Str("pw")) };
    }
    public void Save() {
        var s = Json.Write(new { server = Server, name = Name, ticketKey = TicketKey, pcId = PcId, key = Convert.ToBase64String(Key), salt = Convert.ToBase64String(Salt), pw = Convert.ToBase64String(PasswordKey) });
        var tmp = PathOf + ".new";
        var b = ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.LocalMachine);
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) f.Write(b, 0, b.Length);
        // In one step, so a power cut leaves the old settings or the new ones, never none: without them this PC cannot be reached again.
        for (int i = 0; !MoveFileEx(tmp, PathOf, 1 | 8); i++) { // a virus scanner may hold either file for a moment
            var why = new System.ComponentModel.Win32Exception().Message; if (i == 40) throw new IOException("The settings could not be saved. " + why); System.Threading.Thread.Sleep(50);
        }
    }
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool MoveFileEx(string from, string to, int flags); // 1: replace, 8: only return once it is on the disk
}

static class Server {
    /// <summary>Checks an address and tidies it. Plain http is allowed only inside the house, since it is not encrypted.</summary>
    public static string Clean(string s) {
        s = s.Trim().TrimEnd('/'); if (!s.Contains("://")) s = (s.StartsWith("localhost") || char.IsDigit(s.FirstOrDefault()) ? "http://" : "https://") + s;
        Uri u; if (!Uri.TryCreate(s, UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https") || u.PathAndQuery != "/") throw new Exception("That server address is not valid. Example: http://192.168.1.20:8420");
        if (u.Scheme == "http" && !IsHome(u.Host)) throw new Exception("A server outside your home needs an address starting with https://");
        return u.GetLeftPart(UriPartial.Authority);
    }
    static bool IsHome(string host) {
        if (host == "localhost") return true; IPAddress ip; if (!IPAddress.TryParse(host, out ip)) return false;
        var b = ip.GetAddressBytes(); return b.Length == 4 && (b[0] == 127 || b[0] == 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] >= 16 && b[1] < 32));
    }
    public static Dictionary<string, object> Post(string url, object body) {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
        using (var w = new WebClient { Encoding = Encoding.UTF8 }) {
            w.Headers["content-type"] = "application/json";
            try { return Json.Read(w.UploadString(url, Json.Write(body))); }
            catch (WebException e) {
                if (e.Response == null) throw new Exception("Cannot reach the server at " + url.Substring(0, url.IndexOf("/api")) + ". Check the address, and that the admin PC is on.");
                string m = null; try { using (var r = new StreamReader(e.Response.GetResponseStream())) m = Json.Read(r.ReadToEnd()).Str("error"); } catch { }
                throw new Exception(string.IsNullOrEmpty(m) ? "The server refused: " + e.Message : m);
            }
        }
    }
    /// <summary>Signs this PC in with the user login the admin created, and returns its settings. now is what it had before, if anything: its key tells the server which PC this is, and a name nobody changed here stays what the admin made it.</summary>
    public static Config Enroll(string server, string username, string password, string pcName, string accessPassword, Config now) {
        var key = Keys.New(CngAlgorithm.ECDsaP256);
        var r = Post(server + "/api/pc/enroll", new { username = username, password = password, name = pcName, publicKey = Keys.Spki(key), oldKey = now == null ? "" : OldKey(now), keepName = now != null && now.Name == pcName });
        var salt = Keys.Random(16);
        return new Config { Server = server, Name = r.Str("name"), PcId = (int)r.Num("pcId"), TicketKey = r.Str("ticketKey"), Key = Keys.ExportPrivate(key), Salt = salt, PasswordKey = Keys.FromPassword(accessPassword, salt) };
    }
    static string OldKey(Config c) { using (var k = Keys.ImportPrivate(c.Key)) return Keys.Spki(k); }
}
