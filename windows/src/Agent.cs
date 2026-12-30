using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

/// <summary>Stays connected to the server and answers sessions. It has no code to start one or to look anyone up.</summary>
sealed class Agent {
    readonly Config config; readonly object sendLock = new object();
    ClientWebSocket socket; Session session; int failures; DateTime lockedUntil;
    public Agent(Config c) { config = c; }

    string link = "offline"; readonly object telling = new object(); // offline, online, or refused when the server does not know this PC any more
    /// <summary>Puts what is true now in the status file, always worked out afresh, so a late message can never hide a session. True once the file is known to say it.</summary>
    public bool Tell(int wait = 0) {
        lock (telling) { var s = session; if (s != null && s.InUse) StatusFile.Want("active", s.Admin); else StatusFile.Want(link); }
        return StatusFile.Sure(wait);
    }

    public void Run() {
        System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12 | (System.Net.SecurityProtocolType)12288;
        for (int wait = 1; ; wait = Math.Min(wait * 2, 30)) {
            var began = DateTime.UtcNow; refused = false;
            try { Connection().Wait(); } catch (Exception e) { Trace.WriteLine(e.GetBaseException().Message); }
            EndSession(session); link = refused ? "refused" : "offline"; Tell();
            if ((DateTime.UtcNow - began).TotalSeconds > 60) wait = 1;
            Thread.Sleep(wait * 1000);
        }
    }

    bool refused, asked; // the server closed the connection because of who this PC says it is
    async Task Connection() {
        asked = false;
        using (socket = new ClientWebSocket()) {
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            using (var limit = new CancellationTokenSource(15000)) await socket.ConnectAsync(new Uri("ws" + config.Server.Substring(4) + "/ws/pc"), limit.Token);
            var buf = new byte[64 * 1024];
            while (true) {
                var ms = new MemoryStream(); WebSocketReceiveResult r;
                do {
                    r = await socket.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None);
                    if (r.MessageType == WebSocketMessageType.Close) { var why = (int)(socket.CloseStatus ?? 0); refused = asked && (why == 4000 || why == 4001); return; }
                    ms.Write(buf, 0, r.Count); if (ms.Length > 4 * 1024 * 1024) return;
                } while (!r.EndOfMessage);
                if (r.MessageType == WebSocketMessageType.Binary) { var s = session; if (s != null) try { s.Receive(ms.ToArray()); } catch (Exception e) { Trace.WriteLine(e.Message); Finish(s); } }
                else OnText(Json.Read(Encoding.UTF8.GetString(ms.ToArray())));
            }
        }
    }

    void OnText(Dictionary<string, object> m) {
        var id = m.Str("sessionId");
        switch (m.Str("type")) {
            case "challenge": using (var k = Keys.ImportPrivate(config.Key)) SendText(new { type = "auth", pcId = config.PcId, signature = Keys.Sign(k, "mypcs-pc:" + m.Str("nonce")) }); asked = true; break;
            case "ready": asked = false; link = "online"; Tell(); if (m.Flag("wake")) try { SendText(Wake.Report()); } catch (Exception e) { Trace.WriteLine(e.Message); } break;
            case "wake": Wake.Ask(m); break; // turns on another PC in this house: card addresses only, and nothing is answered
            case "session": EndSession(session); try { session = new Session(this, config, id, m.Str("ticket")); } catch (Exception e) { Trace.WriteLine(e.Message); SendText(new { type = "end", sessionId = id, why = e is TimeoutException ? "clock" : "" }); } break;
            case "signal": { var s = session; object data; if (s != null && s.Id == id && m.TryGetValue("data", out data)) try { s.Hello(data as Dictionary<string, object>); } catch (Exception e) { Trace.WriteLine(e.Message); Finish(s); } break; }
            case "end": { var s = session; if (s != null && s.Id == id) EndSession(s); break; }
        }
    }
    public void Finish(Session s, string why = "") { if (!EndSession(s)) return; try { SendText(new { type = "end", sessionId = s.Id, why = why }); } catch { } }
    bool EndSession(Session s) { if (s == null || Interlocked.CompareExchange(ref session, null, s) != s) return false; s.Dispose(); Tell(); return true; }

    public void SendText(object o) { lock (sendLock) socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(Json.Write(o))), WebSocketMessageType.Text, true, CancellationToken.None).Wait(); }
    /// <summary>Seals and sends under one lock, so the counter always matches the order on the wire.</summary>
    public void SendSealed(SecureLink link, byte[] plain) { lock (sendLock) socket.SendAsync(new ArraySegment<byte>(link.Seal(plain)), WebSocketMessageType.Binary, true, CancellationToken.None).Wait(); }

    // Five wrong access passwords pause everyone for a minute, doubling each time after. Shared by all sessions.
    public string Locked() { var s = (lockedUntil - DateTime.UtcNow).TotalSeconds; return s > 0 ? "Too many wrong passwords. Try again in " + Math.Ceiling(s) + " seconds." : null; }
    public void Tried(bool ok) { if (ok) failures = 0; else if (++failures >= 5) lockedUntil = DateTime.UtcNow.AddSeconds(60 * Math.Pow(2, Math.Min(failures - 5, 5))); }
}

sealed class Session : IDisposable {
    public readonly string Id;
    public readonly string Admin; public volatile bool InUse; // someone is controlling this PC
    readonly Agent agent; readonly Config config; readonly string deviceKey;
    /// <summary>How long a session stays open with nothing happening. Input and file transfers count, pictures do not. Tests make it short.</summary>
    public static int Idle = 20 * 60 * 1000; int used = Environment.TickCount;
    static readonly HashSet<string> NotUse = new HashSet<string> { "ack", "up", "cursor", "monitor" };
    SecureLink link; string transcript; bool allowed; volatile bool closed, stopping;
    Control control; Files files; ScreenReader screen; int inFlight; readonly AutoResetEvent wake = new AutoResetEvent(false);

    public Session(Agent a, Config c, string id, string ticket) {
        agent = a; config = c; Id = id;
        var parts = ticket.Split('.');
        if (parts.Length != 2 || !Keys.Verify(c.TicketKey, Encoding.UTF8.GetBytes(parts[0]), Url64(parts[1]))) throw new CryptographicException("Ticket not signed by our server");
        var t = Json.Read(Encoding.UTF8.GetString(Url64(parts[0])));
        // Five spare minutes, because house PC clocks drift. The session id already makes each ticket single-use.
        var now = (DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;
        if (t.Str("sessionId") != id || (int)t.Num("pcId") != c.PcId || t.Str("role") != "admin") throw new CryptographicException("Ticket not valid for this session"); if (t.Num("exp") + 300000 < now) throw new TimeoutException("Ticket too old, or this PC's clock is ahead");
        Admin = Ui.Line(t.Str("username"), 32); deviceKey = t.Str("deviceKey");
    }
    static byte[] Url64(string s) { s = s.Replace('-', '+').Replace('_', '/'); return Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '=')); }

    /// <summary>Sets up encryption directly with the admin's approved device. The server only passes this along.</summary>
    public void Hello(Dictionary<string, object> m) {
        if (m == null || link != null) throw new CryptographicException("Unexpected greeting");
        var theirs = m.Str("pub");
        if (!Keys.Verify(deviceKey, Encoding.UTF8.GetBytes("mypcs-hello|" + Id + "|" + theirs), Convert.FromBase64String(m.Str("sig")))) throw new CryptographicException("Greeting not signed by the approved device");
        using (var mine = Keys.New(CngAlgorithm.ECDiffieHellmanP256)) using (var me = Keys.ImportPrivate(config.Key)) {
            var pub = Keys.Spki(mine); transcript = Id + "|" + theirs + "|" + pub;
            link = new SecureLink(Keys.Agree(mine, theirs), Id);
            agent.SendText(new { type = "signal", sessionId = Id, data = new { pub = pub, sig = Keys.Sign(me, "mypcs-hello-pc|" + transcript), salt = Convert.ToBase64String(config.Salt), rounds = Keys.Rounds } });
        }
    }
    void Say(object o) { var j = Encoding.UTF8.GetBytes(Json.Write(o)); var b = new byte[j.Length + 1]; b[0] = 2; Buffer.BlockCopy(j, 0, b, 1, j.Length); Send(b); }
    void Send(byte[] b) { if (!closed) agent.SendSealed(link, b); }

    public void Receive(byte[] sealedMessage) {
        if (stopping) return; if (link == null) throw new CryptographicException("Data before greeting");
        var b = link.Open(sealedMessage);
        if (b.Length > 0 && b[0] == 3 && allowed) { used = Environment.TickCount; files.Piece(b); return; }
        if (b.Length < 3 || b[0] != 2) throw new CryptographicException("Unexpected data");
        var m = Json.Read(Encoding.UTF8.GetString(b, 1, b.Length - 1)); var t = m.Str("t");
        if (!allowed) { if (t != "auth") throw new CryptographicException("Not signed in to this PC"); SignIn(m.Str("proof")); return; }
        if (!NotUse.Contains(t)) used = Environment.TickCount;
        switch (t) {
            case "ack": Interlocked.Decrement(ref inFlight); wake.Set(); return;
            case "monitor": screen.Monitor = (int)Math.Max(0, m.Num("i")); screen.Refresh(); return;
            case "cursor": screen.Pointer = m.Flag("on"); return; // a phone draws its own arrow
            case "saver": screen.Saver(m.Flag("on")); return;
            case "cad": if (!SasEvent()) Say(new { t = "note", message = "Ctrl+Alt+Del is not available on that PC right now." }); return;
            case "restart": Say(new { t = "note", message = "Restarting. It should be back online in a few minutes." }); Process.Start(new ProcessStartInfo("shutdown", "/r /t 5") { UseShellExecute = false, CreateNoWindow = true }); return;
            case "clipset": { var s = m.Str("s"); Clip(() => { if (s != "") Clipboard.SetText(s); }); Say(new { t = "note", message = "Text copied to that PC's clipboard." }); return; }
            case "clipget": { string s = ""; Clip(() => s = Clipboard.GetText()); Say(new { t = "clip", s = s.Length > 1000000 ? s.Substring(0, 1000000) : s }); return; }
            case "setpw": {
                var salt = Convert.FromBase64String(m.Str("salt")); var key = Convert.FromBase64String(m.Str("key")); if (salt.Length != 16 || key.Length != 32) throw new FormatException("Bad password data");
                config.Salt = salt; config.PasswordKey = key; config.Save(); Say(new { t = "note", message = "This PC's access password was changed." }); return;
            }
        }
        if (!control.Handle(m)) files.Handle(m);
    }

    void SignIn(string proof) {
        var locked = agent.Locked(); byte[] given; try { given = Convert.FromBase64String(proof); } catch (FormatException) { given = new byte[0]; }
        var ok = locked == null && Keys.Same(given, Keys.Hmac(config.PasswordKey, "mypcs-auth|" + transcript));
        if (locked == null) agent.Tried(ok);
        if (!ok) { Say(new { t = "bad", message = locked ?? "Wrong access password for this PC." }); return; }
        // Whoever is at this PC must be able to see it: first the status that the tray icon shows, then control.
        InUse = true; used = Environment.TickCount;
        if (!agent.Tell(4000)) { Stop("bad", "That PC could not show that it is being controlled, so it was not opened. Try again in a minute. If it keeps happening, restart that PC."); return; }
        control = new Control(); files = new Files(Say, Send); screen = new ScreenReader(); allowed = true;
        new Thread(StaySeen) { IsBackground = true, Name = "seen" }.Start();
        Say(new { t = "ok", monitors = ScreenReader.Monitors().Count });
#if !TEST // tests never look at the screen
        new Thread(Stream) { IsBackground = true, Name = "screen" }.Start();
#endif
    }
    /// <summary>Ends the session when the status that the tray icon shows has not been right for about 4 seconds, or nothing has happened for a long time.</summary>
    void StaySeen() {
        for (int file = 0; !closed && !stopping; Thread.Sleep(500)) {
            file = StatusFile.Checked() ? 0 : file + 1;
            if (file >= 8) Stop("note", "Disconnected: that PC could no longer show that it is being controlled."); else if (unchecked((uint)(Environment.TickCount - used)) > Idle) Stop("note", "Disconnected after 20 minutes without use.", "idle");
        }
    }
    /// <summary>Stops everything at once, then leaves the admin a moment to read why before the session closes.</summary>
    void Stop(string kind, string why, string code = "") {
        stopping = true; InUse = false; wake.Set(); Halt(); agent.Tell(); try { Say(new { t = kind, message = why }); } catch { }
        Task.Delay(kind == "bad" ? 10000 : 3000).ContinueWith(t => agent.Finish(this, code));
    }
    void Halt() { if (control != null) control.Dispose(); if (files != null) files.Dispose(); }

    void Stream() {
        try {
            while (!closed && !stopping) {
                if (Volatile.Read(ref inFlight) >= 2) { wake.WaitOne(1000); continue; }
                var began = Environment.TickCount; var f = screen.Next();
                if (f != null) { Interlocked.Increment(ref inFlight); Send(f); }
                Thread.Sleep(Math.Max(5, screen.Gap - (Environment.TickCount - began)));
            }
        } catch (Exception e) { Trace.WriteLine("Screen: " + e.GetBaseException().Message); if (!closed && !stopping) agent.Finish(this); }
        finally { screen.Dispose(); }
    }
    static void Clip(Action a) {
        Exception x = null; var t = new Thread(() => { try { a(); } catch (Exception e) { x = e; } }); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(3000); if (x != null) Trace.WriteLine(x.Message);
    }
    static bool SasEvent() { try { EventWaitHandle e; if (!EventWaitHandle.TryOpenExisting(Service.SasName, out e)) return false; using (e) return e.Set(); } catch (UnauthorizedAccessException) { return false; } }
    public void Dispose() { closed = true; InUse = false; wake.Set(); Halt(); }
}
