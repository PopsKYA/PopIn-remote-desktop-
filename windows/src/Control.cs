using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>Plays the admin's mouse and keyboard on this PC, on one dedicated thread.</summary>
sealed class Control : IDisposable {
    readonly BlockingCollection<Action> work = new BlockingCollection<Action>(2000);
    readonly ShownDesktop desktop = new ShownDesktop();
    readonly HashSet<string> keys = new HashSet<string>(); readonly HashSet<int> buttons = new HashSet<int>();

    // Physical key positions, named the way browsers name them. 0xE0xx marks extended keys.
    static readonly Dictionary<string, int> Scan = Build();
    static Dictionary<string, int> Build() {
        var d = new Dictionary<string, int>();
        Action<string, int> row = (names, start) => { foreach (var n in names.Split(' ')) d[n] = start++; };
        row("Escape Digit1 Digit2 Digit3 Digit4 Digit5 Digit6 Digit7 Digit8 Digit9 Digit0 Minus Equal Backspace Tab KeyQ KeyW KeyE KeyR KeyT KeyY KeyU KeyI KeyO KeyP BracketLeft BracketRight Enter ControlLeft KeyA KeyS KeyD KeyF KeyG KeyH KeyJ KeyK KeyL Semicolon Quote Backquote ShiftLeft Backslash KeyZ KeyX KeyC KeyV KeyB KeyN KeyM Comma Period Slash ShiftRight NumpadMultiply AltLeft Space CapsLock F1 F2 F3 F4 F5 F6 F7 F8 F9 F10", 1);
        row("ScrollLock Numpad7 Numpad8 Numpad9 NumpadSubtract Numpad4 Numpad5 Numpad6 NumpadAdd Numpad1 Numpad2 Numpad3 Numpad0 NumpadDecimal", 0x46);
        d["IntlBackslash"] = 0x56; d["F11"] = 0x57; d["F12"] = 0x58; d["NumLock"] = 0xE045; d["NumpadEnter"] = 0xE01C; d["ControlRight"] = 0xE01D; d["NumpadDivide"] = 0xE035; d["PrintScreen"] = 0xE037; d["AltRight"] = 0xE038;
        d["Home"] = 0xE047; d["ArrowUp"] = 0xE048; d["PageUp"] = 0xE049; d["ArrowLeft"] = 0xE04B; d["ArrowRight"] = 0xE04D; d["End"] = 0xE04F; d["ArrowDown"] = 0xE050; d["PageDown"] = 0xE051; d["Insert"] = 0xE052; d["Delete"] = 0xE053;
        d["MetaLeft"] = 0xE05B; d["MetaRight"] = 0xE05C; d["ContextMenu"] = 0xE05D;
        return d;
    }

    public Control() {
        new Thread(() => { foreach (var a in work.GetConsumingEnumerable()) { try { desktop.Follow(); a(); } catch { } } }) { IsBackground = true, Name = "input" }.Start();
    }

    public bool Handle(Dictionary<string, object> m) {
        switch (m.Str("t")) {
            case "m": { double x = m.Num("x"), y = m.Num("y"); Do(() => { var a = ScreenReader.Area; MoveTo(a.L + x * (a.R - a.L), a.T + y * (a.B - a.T)); }); return true; }
            case "r": { double x = m.Num("x"), y = m.Num("y"); Do(() => { var c = new Native.CursorInfo { Size = Marshal.SizeOf(typeof(Native.CursorInfo)) }; Native.GetCursorInfo(ref c); MoveTo(c.Pos.X + x, c.Pos.Y + y); }); return true; }
            case "b": { int b = (int)m.Num("b"); bool d = m.Flag("d"); Do(() => Button(b, d)); return true; }
            case "w": { int x = Clamp(m.Num("x")), y = Clamp(m.Num("y")); Do(() => { if (y != 0) Mouse(0, 0, 0x800, y); if (x != 0) Mouse(0, 0, 0x1000, x); }); return true; }
            case "k": { var c = m.Str("c"); bool d = m.Flag("d"); Do(() => Key(c, d)); return true; }
            case "text": { var s = m.Str("s"); if (s.Length <= 2000) Do(() => Type(s)); return true; }
            case "up": ReleaseAll(); return true;
        }
        return false;
    }
    static int Clamp(double v) { return (int)Math.Max(-2400, Math.Min(2400, v)); }
    void Do(Action a) { if (!work.IsAddingCompleted) work.TryAdd(a, 200); }
    public void ReleaseAll() { Do(() => { foreach (var k in new List<string>(keys)) Key(k, false); foreach (var b in new List<int>(buttons)) Button(b, false); }); }

    static void MoveTo(double x, double y) {
        int l = Native.GetSystemMetrics(76), t = Native.GetSystemMetrics(77), w = Native.GetSystemMetrics(78), h = Native.GetSystemMetrics(79); if (w < 2 || h < 2) return;
        x = Math.Max(l, Math.Min(l + w - 1, x)); y = Math.Max(t, Math.Min(t + h - 1, y));
        Mouse((int)Math.Round((x - l) * 65535 / (w - 1)), (int)Math.Round((y - t) * 65535 / (h - 1)), 0xC001, 0);
    }
    void Button(int b, bool down) {
        if (b < 0 || b > 2 || down == buttons.Contains(b)) return;
        if (down) buttons.Add(b); else buttons.Remove(b);
        Mouse(0, 0, b == 0 ? (down ? 2u : 4u) : b == 1 ? (down ? 0x20u : 0x40u) : (down ? 8u : 0x10u), 0);
    }
    void Key(string code, bool down) {
        int s; if (!Scan.TryGetValue(code, out s) || (!down && !keys.Contains(code))) return;
        if (down) keys.Add(code); else keys.Remove(code);
        Send(new Native.KeyInput { Scan = (ushort)(s & 0xff), Flags = 8u | (s > 0xff ? 1u : 0) | (down ? 0 : 2u) });
    }
    static void Type(string s) {
        foreach (var c in s.Replace("\r\n", "\n")) {
            if (c == '\n') { Send(new Native.KeyInput { Scan = 0x1C, Flags = 8 }); Send(new Native.KeyInput { Scan = 0x1C, Flags = 10 }); continue; }
            Send(new Native.KeyInput { Scan = c, Flags = 4 }); Send(new Native.KeyInput { Scan = c, Flags = 6 });
        }
    }
    static void Mouse(int x, int y, uint flags, int data) { Send(new Native.Input { Type = 0, U = new Native.InputUnion { M = new Native.MouseInput { X = x, Y = y, Flags = flags, Data = data } } }); }
    static void Send(Native.KeyInput k) { Send(new Native.Input { Type = 1, U = new Native.InputUnion { K = k } }); }
    static void Send(Native.Input i) { Native.SendInput(1, new[] { i }, Marshal.SizeOf(typeof(Native.Input))); }
    public void Dispose() { ReleaseAll(); work.CompleteAdding(); }
}
