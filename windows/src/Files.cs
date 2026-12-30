using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

/// <summary>File transfer with exactly the rights of the person signed in to Windows, never more.</summary>
sealed class Files : IDisposable {
    static readonly Guid DownloadsId = new Guid("374DE290-123F-4565-9164-39C4925E467B");
    const int Chunk = 128 * 1024, Window = 16;
    readonly Action<object> say; readonly Action<byte[]> send;
    readonly ConcurrentDictionary<int, Upload> uploads = new ConcurrentDictionary<int, Upload>();
    readonly ConcurrentDictionary<int, SemaphoreSlim> downloads = new ConcurrentDictionary<int, SemaphoreSlim>();
    volatile bool closed;
    sealed class Upload { public FileStream File; public string Path; public long Left; }

    public Files(Action<object> say, Action<byte[]> send) { this.say = say; this.send = send; }

    static T AsUser<T>(Func<string, T> work) {
        IntPtr token = IntPtr.Zero;
        if (WindowsIdentity.GetCurrent().IsSystem && !Native.WTSQueryUserToken(Native.WTSGetActiveConsoleSessionId(), out token)) throw new IOException("Nobody is signed in to Windows there, so files are not available.");
        try {
            IntPtr p; if (Native.SHGetKnownFolderPath(DownloadsId, 0, token, out p) != 0) throw new IOException("The Downloads folder was not found.");
            var downloads = Marshal.PtrToStringUni(p); Marshal.FreeCoTaskMem(p);
            if (token == IntPtr.Zero) return work(downloads);
            using (WindowsIdentity.Impersonate(token)) return work(downloads);
        } finally { if (token != IntPtr.Zero) Native.CloseHandle(token); }
    }

    public bool Handle(Dictionary<string, object> m) {
        int id = (int)m.Num("id");
        switch (m.Str("t")) {
            case "ls": Try(id, () => List(m.Str("path"))); return true;
            case "get": Try(id, () => Download(id, m.Str("path"))); return true;
            case "gotit": { SemaphoreSlim s; if (downloads.TryGetValue(id, out s)) try { s.Release(); } catch (ObjectDisposedException) { } return true; }
            case "put": Try(id, () => StartUpload(id, m.Str("name"), (long)m.Num("size"))); return true;
            case "stop": { Upload u; if (uploads.TryRemove(id, out u)) Discard(u); SemaphoreSlim s; if (downloads.TryRemove(id, out s)) s.Release(); return true; }
        }
        return false;
    }
    void Try(int id, Action a) { try { a(); } catch (Exception e) { try { say(new { t = "filefail", id = id, message = e is UnauthorizedAccessException ? "Windows does not allow access to that." : e.Message }); } catch { /* the session is already gone */ } } }

    void List(string path) {
        say(AsUser<object>(downloads => {
            if (path == "drives") return new { t = "ls", path = "This PC", parent = (string)null, dirs = DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => new { name = d.Name, path = d.Name }).ToArray(), files = new object[0], more = false };
            var dir = new DirectoryInfo(path == "" ? downloads : path);
            var files = dir.EnumerateFiles().Where(f => (f.Attributes & FileAttributes.Hidden) == 0).Take(1001).ToArray();
            return new { t = "ls", path = dir.FullName, parent = dir.Parent == null ? "drives" : dir.Parent.FullName,
                dirs = dir.EnumerateDirectories().Where(d => (d.Attributes & FileAttributes.Hidden) == 0).Take(1000).Select(d => new { name = d.Name, path = d.FullName }).ToArray(),
                files = files.Take(1000).Select(f => new { name = f.Name, path = f.FullName, size = f.Length }).ToArray(), more = files.Length > 1000 };
        }));
    }

    void Download(int id, string path) {
        var file = AsUser(_ => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        var gate = new SemaphoreSlim(Window);
        if (!downloads.TryAdd(id, gate)) { file.Dispose(); throw new IOException("That transfer is already running."); }
        say(new { t = "getstart", id = id, name = Path.GetFileName(path), size = file.Length });
        new Thread(() => Try(id, () => {
            using (file) {
                var buf = new byte[Chunk]; int n;
                while ((n = file.Read(buf, 0, Chunk)) > 0) {
                    if (!gate.Wait(60000)) throw new IOException("The transfer stalled.");
                    if (closed || !downloads.ContainsKey(id)) return;
                    var o = new byte[5 + n]; o[0] = 3; o[1] = (byte)(id >> 24); o[2] = (byte)(id >> 16); o[3] = (byte)(id >> 8); o[4] = (byte)id; Buffer.BlockCopy(buf, 0, o, 5, n); send(o);
                }
            }
            SemaphoreSlim s; if (downloads.TryRemove(id, out s)) say(new { t = "getdone", id = id });
        })) { IsBackground = true }.Start();
    }

    /// <summary>The name to save an upload under: the last part only, with anything Windows does not allow made into _.</summary>
    public static string Clean(string name) { return new string(name.Substring(name.LastIndexOfAny(new[] { '/', '\\' }) + 1).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim(' ', '.'); }
    void StartUpload(int id, string name, long size) {
        name = Clean(name);
        if (name == "" || size < 0) throw new IOException("That file name cannot be used.");
        var u = AsUser(downloads => {
            for (int i = 0; i < 1000; i++) {
                var p = Path.Combine(downloads, i == 0 ? name : Path.GetFileNameWithoutExtension(name) + " (" + i + ")" + Path.GetExtension(name));
                try { return new Upload { File = new FileStream(p, FileMode.CreateNew, FileAccess.Write, FileShare.None), Path = p, Left = size }; } catch (IOException) { if (!File.Exists(p)) throw; }
            }
            throw new IOException("Too many files with that name.");
        });
        if (!uploads.TryAdd(id, u)) { Discard(u); throw new IOException("That transfer is already running."); }
        say(new { t = "putstart", id = id });
        if (size == 0) Finish(id, u);
    }
    /// <summary>One piece of an upload: 1 type byte, 4 id bytes, then data.</summary>
    public void Piece(byte[] m) {
        if (m.Length < 5) return; int id = (m[1] << 24) | (m[2] << 16) | (m[3] << 8) | m[4]; Upload u; if (!uploads.TryGetValue(id, out u)) return;
        Try(id, () => {
            try { if (m.Length - 5 > u.Left) throw new IOException("The file was larger than expected."); u.File.Write(m, 5, m.Length - 5); u.Left -= m.Length - 5; }
            catch { uploads.TryRemove(id, out u); Discard(u); throw; }
            say(new { t = "putgot", id = id }); if (u.Left == 0) Finish(id, u);
        });
    }
    void Finish(int id, Upload u) { uploads.TryRemove(id, out u); u.File.Dispose(); say(new { t = "putdone", id = id, name = Path.GetFileName(u.Path) }); }
    static void Discard(Upload u) { u.File.Dispose(); try { AsUser(_ => { File.Delete(u.Path); return 0; }); } catch { } }
    public void Dispose() { closed = true; foreach (var u in uploads.Values) Discard(u); uploads.Clear(); foreach (var s in downloads.Values) try { s.Release(); } catch { } }
}
