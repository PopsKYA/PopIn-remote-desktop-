using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

/// <summary>Copies one monitor and returns only the parts that changed, as JPEGs.</summary>
sealed class ScreenReader : IDisposable {
    const int Tile = 64;
    static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
    readonly EncoderParameters quality = new EncoderParameters(1);
    readonly ShownDesktop desktop = new ShownDesktop();
    IntPtr dc, bmp, old, bits, last; int w, h; bool fresh; Native.Rect area;
    public volatile int Gap = 50; volatile int wanted = 65; int using_ = 65;
    public int Monitor; public volatile bool Pointer = true; public static Native.Rect Area;

    public ScreenReader() { quality.Param[0] = new EncoderParameter(Encoder.Quality, 65L); }

    public static List<Native.Rect> Monitors() {
        var l = new List<Native.Rect>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr m, IntPtr d, ref Native.Rect r, IntPtr p) { l.Add(r); return true; }, IntPtr.Zero);
        return l.OrderBy(r => r.L == 0 && r.T == 0 ? 0 : 1).ThenBy(r => r.L).ToList();
    }
    public void Refresh() { fresh = true; }
    /// <summary>Data saver: fewer, more compressed pictures.</summary>
    public void Saver(bool on) { wanted = on ? 40 : 65; Gap = on ? 150 : 50; fresh = true; }

    void Resize(int nw, int nh) {
        Free(); w = nw; h = nh;
        var bi = new Native.BitmapInfo { Size = 40, W = w, H = -h, Planes = 1, Bits = 32 };
        dc = Native.CreateCompatibleDC(IntPtr.Zero); bmp = Native.CreateDIBSection(dc, ref bi, 0, out bits, IntPtr.Zero, 0);
        if (bmp == IntPtr.Zero) throw new Exception("Could not allocate a screen buffer");
        old = Native.SelectObject(dc, bmp); last = System.Runtime.InteropServices.Marshal.AllocHGlobal(w * h * 4); fresh = true;
    }

    /// <summary>Returns the frame message, or null when nothing changed or the screen cannot be read right now.</summary>
    public byte[] Next() {
        if (!desktop.Follow()) return null;
        if (using_ != wanted) { using_ = wanted; quality.Param[0].Dispose(); quality.Param[0] = new EncoderParameter(Encoder.Quality, (long)using_); }
        var mons = Monitors(); if (mons.Count == 0) return null;
        var a = mons[Monitor < mons.Count ? Monitor : 0]; Area = a;
        if (a.R - a.L != w || a.B - a.T != h) Resize(a.R - a.L, a.B - a.T);
        if (a.L != area.L || a.T != area.T) fresh = true;
        area = a;
        var screen = Native.GetDC(IntPtr.Zero); bool ok;
        try { ok = Native.BitBlt(dc, 0, 0, w, h, screen, a.L, a.T, 0x40CC0020); } finally { Native.ReleaseDC(IntPtr.Zero, screen); }
        if (!ok) return null;
        if (Pointer) DrawPointer(a); Native.GdiFlush();
        var rects = fresh ? new List<Rectangle> { new Rectangle(0, 0, w, h) } : Changed();
        if (rects.Count == 0) return null;
        fresh = false; Native.memcpy(last, bits, (UIntPtr)(uint)(w * h * 4));
        using (var ms = new MemoryStream()) {
            ms.WriteByte(1); U16(ms, w); U16(ms, h); U16(ms, rects.Count);
            foreach (var r in rects) using (var part = new MemoryStream()) {
                using (var b = new Bitmap(r.Width, r.Height, w * 4, PixelFormat.Format32bppRgb, IntPtr.Add(bits, (r.Y * w + r.X) * 4))) b.Save(part, Jpeg, quality);
                U16(ms, r.X); U16(ms, r.Y); U16(ms, r.Width); U16(ms, r.Height); U16(ms, (int)(part.Length >> 16)); U16(ms, (int)(part.Length & 0xffff)); part.WriteTo(ms);
            }
            return ms.ToArray();
        }
    }
    static void U16(Stream s, int v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }

    void DrawPointer(Native.Rect a) {
        var c = new Native.CursorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.CursorInfo)) }; Native.IconInfo i;
        if (!Native.GetCursorInfo(ref c) || c.Flags != 1 || !Native.GetIconInfo(c.Cursor, out i)) return;
        Native.DrawIconEx(dc, c.Pos.X - a.L - i.X, c.Pos.Y - a.T - i.Y, c.Cursor, 0, 0, 0, IntPtr.Zero, 3);
        if (i.Mask != IntPtr.Zero) Native.DeleteObject(i.Mask); if (i.Color != IntPtr.Zero) Native.DeleteObject(i.Color);
    }

    List<Rectangle> Changed() {
        var found = new List<Rectangle>();
        for (int y = 0; y < h; y += Tile) {
            int th = Math.Min(Tile, h - y), from = -1, to = 0;
            for (int x = 0; x < w; x += Tile) {
                int tw = Math.Min(Tile, w - x);
                for (int r = 0; r < th; r++) {
                    int off = ((y + r) * w + x) * 4;
                    if (Native.memcmp(IntPtr.Add(bits, off), IntPtr.Add(last, off), (UIntPtr)(uint)(tw * 4)) != 0) { if (from < 0) from = x; to = x + tw; break; }
                }
            }
            if (from < 0) continue;
            var n = found.Count - 1;
            if (n >= 0 && found[n].Bottom == y && found[n].X == from && found[n].Right == to) found[n] = new Rectangle(from, found[n].Y, to - from, found[n].Height + th);
            else found.Add(new Rectangle(from, y, to - from, th));
        }
        return found;
    }
    void Free() {
        if (dc != IntPtr.Zero) { Native.SelectObject(dc, old); Native.DeleteObject(bmp); Native.DeleteDC(dc); dc = IntPtr.Zero; }
        if (last != IntPtr.Zero) { System.Runtime.InteropServices.Marshal.FreeHGlobal(last); last = IntPtr.Zero; }
    }
    public void Dispose() { Free(); quality.Dispose(); }
}
