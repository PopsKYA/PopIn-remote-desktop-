using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

static class Native {
    public const uint GenericAll = 0x10000000;
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public Point Pos; }
    [StructLayout(LayoutKind.Sequential)] public struct IconInfo { public bool Icon; public int X, Y; public IntPtr Mask, Color; }
    [StructLayout(LayoutKind.Sequential)] public struct BitmapInfo { public int Size, W, H; public short Planes, Bits; public int Compression, ImageSize, Xp, Yp, Used, Important, Pad; }
    [StructLayout(LayoutKind.Sequential)] public struct MouseInput { public int X, Y, Data; public uint Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] public struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public MouseInput M; [FieldOffset(0)] public KeyInput K; }
    [StructLayout(LayoutKind.Sequential)] public struct Input { public int Type; public InputUnion U; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct StartupInfo {
        public int Size; public string Reserved, Desktop, Title; public int X, Y, Xs, Ys, Xc, Yc, Fill, Flags; public short Show, R2; public IntPtr R3, In, Out, Err; }
    [StructLayout(LayoutKind.Sequential)] public struct ProcessInfo { public IntPtr Process, Thread; public int Pid, Tid; }
    public delegate bool MonitorProc(IntPtr m, IntPtr dc, ref Rect r, IntPtr p);

    [DllImport("user32", SetLastError = true)] public static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32", SetLastError = true)] public static extern bool SetThreadDesktop(IntPtr d);
    [DllImport("user32")] public static extern bool CloseDesktop(IntPtr d);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder s, int len, out int need);
    [DllImport("user32")] public static extern IntPtr GetDC(IntPtr w);
    [DllImport("user32")] public static extern int ReleaseDC(IntPtr w, IntPtr dc);
    [DllImport("user32")] public static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc p, IntPtr data);
    [DllImport("user32")] public static extern int GetSystemMetrics(int i);
    [DllImport("user32")] public static extern bool GetCursorInfo(ref CursorInfo c);
    [DllImport("user32")] public static extern bool GetIconInfo(IntPtr i, out IconInfo info);
    [DllImport("user32")] public static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);
    [DllImport("user32", SetLastError = true)] public static extern uint SendInput(int n, Input[] i, int size);
    [DllImport("user32")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
    [DllImport("gdi32")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] public static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32")] public static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo bi, int use, out IntPtr bits, IntPtr section, int off);
    [DllImport("gdi32")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32")] public static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32", SetLastError = true)] public static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, uint op);
    [DllImport("gdi32")] public static extern bool GdiFlush();
    [DllImport("msvcrt", CallingConvention = CallingConvention.Cdecl)] public static extern int memcmp(IntPtr a, IntPtr b, UIntPtr n);
    [DllImport("msvcrt", CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr memcpy(IntPtr a, IntPtr b, UIntPtr n);
    [DllImport("kernel32")] public static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("kernel32")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("wtsapi32", SetLastError = true)] public static extern bool WTSQueryUserToken(uint session, out IntPtr token);
    [DllImport("advapi32", SetLastError = true)] public static extern bool OpenProcessToken(IntPtr p, uint access, out IntPtr token);
    [DllImport("advapi32", SetLastError = true)] public static extern bool DuplicateTokenEx(IntPtr t, uint access, IntPtr attr, int level, int type, out IntPtr copy);
    [DllImport("advapi32", SetLastError = true)] public static extern bool SetTokenInformation(IntPtr t, int cls, ref uint v, int len);
    [DllImport("userenv", SetLastError = true)] public static extern bool CreateEnvironmentBlock(out IntPtr env, IntPtr token, bool inherit);
    [DllImport("userenv")] public static extern bool DestroyEnvironmentBlock(IntPtr env);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool CreateProcessAsUser(IntPtr token, string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref StartupInfo si, out ProcessInfo pi);
    [DllImport("shell32")] public static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    [DllImport("sas")] public static extern void SendSAS(bool asUser);

    public static void Check(bool ok) { if (!ok) throw new Win32Exception(); }
}

/// <summary>Keeps the calling thread on whichever desktop is showing: the normal one, the lock screen, or the sign-in screen.</summary>
sealed class ShownDesktop {
    IntPtr current; string name;
    public bool Follow() {
        var d = Native.OpenInputDesktop(0, false, Native.GenericAll);
        if (d == IntPtr.Zero) return false;
        var sb = new StringBuilder(256); int need; Native.GetUserObjectInformation(d, 2, sb, 512, out need);
        if (sb.ToString() == name) { Native.CloseDesktop(d); return true; }
        if (!Native.SetThreadDesktop(d)) { Native.CloseDesktop(d); return false; }
        if (current != IntPtr.Zero) Native.CloseDesktop(current);
        current = d; name = sb.ToString(); return true;
    }
}
