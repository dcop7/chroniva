using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using Microsoft.Win32;

namespace Chroniva
{
    /// <summary>Segoe Fluent glyphs used across the UI.</summary>
    public static class Glyph
    {
        public const char Play = '', Pause = '', Reset = '', Add = '', Remove = '',
            Check = '', Next = '', Settings = '', Stopwatch = '', Bell = '',
            Palette = '', Keyboard = '', Info = '', Taskbar = '', Close = '',
            Power = '', Chart = '', Folder = '', Clock = '', Cycle = '',
            Coffee = '', Panel = '', Font = '', Display = '',
            Link = '', Download = '';
    }

    public static class Fonts
    {
        private static string _icon, _display, _displaySemibold, _text, _textSemibold;

        private static void Init()
        {
            if (_icon != null) return;
            _icon = "Segoe MDL2 Assets";
            _display = _text = "Segoe UI";
            _displaySemibold = _textSemibold = "Segoe UI Semibold";
            using (var fonts = new InstalledFontCollection())
                foreach (var f in fonts.Families)
                {
                    switch (f.Name)
                    {
                        case "Segoe Fluent Icons": _icon = f.Name; break;
                        case "Segoe UI Variable Display": _display = f.Name; break;
                        case "Segoe UI Variable Display Semib": _displaySemibold = f.Name; break;
                        case "Segoe UI Variable Text": _text = f.Name; break;
                        case "Segoe UI Variable Text Semibold": _textSemibold = f.Name; break;
                    }
                }
        }

        public static string Icon { get { Init(); return _icon; } }
        public static string Display { get { Init(); return _display; } }
        public static string DisplaySemibold { get { Init(); return _displaySemibold; } }
        public static string Text { get { Init(); return _text; } }
        public static string TextSemibold { get { Init(); return _textSemibold; } }
    }

    public static class Gfx
    {
        public static Graphics Prepare(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            return g;
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, RectangleF r, float radius, Color c)
        {
            if (c.A == 0) return;
            using (var p = Round(r, radius))
            using (var b = new SolidBrush(c))
                g.FillPath(b, p);
        }

        public static void StrokeRound(Graphics g, RectangleF r, float radius, Color c, float width)
        {
            if (c.A == 0) return;
            using (var p = Round(r, radius))
            using (var pen = new Pen(c, width))
                g.DrawPath(pen, p);
        }

        public static void FillCircle(Graphics g, RectangleF r, Color c)
        {
            if (c.A == 0) return;
            using (var b = new SolidBrush(c)) g.FillEllipse(b, r);
        }

        /// <summary>Draws one icon-font glyph centred in a box.</summary>
        public static void DrawGlyph(Graphics g, char glyph, RectangleF box, Color c, float px)
        {
            using (var f = new Font(Fonts.Icon, Math.Max(1f, px), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var b = new SolidBrush(c))
            using (var sf = Centered())
                g.DrawString(glyph.ToString(), f, b, new RectangleF(box.X, box.Y + px * 0.04f, box.Width, box.Height), sf);
        }

        public static StringFormat Centered()
        {
            var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            sf.FormatFlags |= StringFormatFlags.NoWrap;
            return sf;
        }

        /// <summary>Draws text as large as fits (up to <paramref name="maxPx"/>), centred. Returns the size used.</summary>
        public static float DrawFitted(Graphics g, string text, RectangleF box, Color color, string family, float maxPx, StringAlignment align)
        {
            float px = FitSize(g, text, box, family, maxPx);
            using (var f = new Font(family, px, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var b = new SolidBrush(color))
            using (var sf = Centered())
            {
                sf.Alignment = align;
                g.DrawString(text, f, b, new RectangleF(box.X, box.Y + px * 0.02f, box.Width, box.Height), sf);
            }
            return px;
        }

        public static float FitSize(Graphics g, string text, RectangleF box, string family, float maxPx)
        {
            float px = maxPx;
            using (var sf = Centered())
                for (int i = 0; i < 24 && px > 4; i++)
                {
                    using (var f = new Font(family, px, FontStyle.Regular, GraphicsUnit.Pixel))
                        if (g.MeasureString(text, f, int.MaxValue, sf).Width <= box.Width) break;
                    px *= 0.92f;
                }
            return px;
        }

        public static float MeasureWidth(Graphics g, string text, string family, float px)
        {
            using (var f = new Font(family, px, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var sf = Centered())
                return g.MeasureString(text, f, int.MaxValue, sf).Width;
        }

        // ---- colours

        public static Color A(Color c, int alpha) { return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), c.R, c.G, c.B); }

        public static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static double Luminance(Color c)
        {
            Func<double, double> lin = v => { v /= 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); };
            return 0.2126 * lin(c.R) + 0.7152 * lin(c.G) + 0.0722 * lin(c.B);
        }

        /// <summary>Black or white, whichever reads better on <paramref name="bg"/>.</summary>
        public static Color OnColor(Color bg) { return Luminance(bg) > 0.36 ? Color.FromArgb(20, 20, 20) : Color.White; }

        // ---- app icon

        /// <summary>Icon gradient: violet at the top left to electric blue at the bottom right.</summary>
        public static readonly Color IconFrom = Color.FromArgb(132, 94, 255), IconTo = Color.FromArgb(24, 160, 255);

        /// <summary>
        /// The app icon: a stopwatch on a gradient tile. A bold progress arc runs from 12 o'clock with a bright
        /// knob at its leading end, under a small crown. Small sizes drop the details so it stays crisp.
        /// </summary>
        public static Bitmap AppIcon(int size, Color accent)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Prepare(Graphics.FromImage(bmp)))
            {
                float s = size;
                bool small = size <= 24;
                var tile = new RectangleF(0, 0, s, s);
                using (var path = Round(tile, s * 0.27f))
                {
                    using (var b = new LinearGradientBrush(tile, IconFrom, IconTo, 45f))
                        g.FillPath(b, path);
                    if (!small)
                    {
                        // Soft light from the top left, and a faint edge, for depth.
                        using (var glow = new GraphicsPath())
                        {
                            glow.AddEllipse(-s * 0.35f, -s * 0.45f, s * 1.1f, s * 0.95f);
                            using (var pb = new PathGradientBrush(glow) { CenterColor = Color.FromArgb(70, 255, 255, 255), SurroundColors = new[] { Color.FromArgb(0, 255, 255, 255) } })
                            {
                                var saved = g.Clip;
                                g.SetClip(path);
                                g.FillPath(pb, glow);
                                g.Clip = saved;
                            }
                        }
                        using (var edge = new Pen(Color.FromArgb(50, 255, 255, 255), Math.Max(1f, s / 64f)))
                        using (var inner = Round(RectangleF.Inflate(tile, -s / 128f - 0.5f, -s / 128f - 0.5f), s * 0.265f))
                            g.DrawPath(edge, inner);
                    }
                }

                float cx = s * 0.5f, cy = s * 0.555f;
                float r = s * (small ? 0.285f : 0.265f);
                float w = Math.Max(2f, s * (small ? 0.13f : 0.105f));
                var ring = new RectangleF(cx - r, cy - r, 2 * r, 2 * r);

                // Crown (and a side button at larger sizes): reads as a stopwatch.
                float crownW = s * 0.15f, crownH = Math.Max(1.5f, s * 0.075f);
                FillRound(g, new RectangleF(cx - crownW / 2f, cy - r - w / 2f - crownH - s * 0.035f, crownW, crownH), crownH / 2f, Color.White);
                if (!small)
                {
                    var m = new Matrix();
                    m.RotateAt(45, new PointF(cx, cy));
                    var state = g.Save();
                    g.Transform = m;
                    float bw = s * 0.075f, bh = s * 0.06f;
                    FillRound(g, new RectangleF(cx - bw / 2f, cy - r - w / 2f - bh - s * 0.02f, bw, bh), bh / 2.5f, Color.FromArgb(220, 255, 255, 255));
                    g.Restore(state);
                }

                using (var track = new Pen(Color.FromArgb(small ? 80 : 64, 255, 255, 255), w))
                    g.DrawEllipse(track, ring);
                using (var pen = new Pen(Color.White, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(pen, ring, -90, 250);

                if (!small)
                {
                    // Knob at the arc's leading end, and a hand pointing at it.
                    double a = (-90 + 250) * Math.PI / 180;
                    float kx = cx + (float)Math.Cos(a) * r, ky = cy + (float)Math.Sin(a) * r;
                    float kd = w * 1.55f;
                    FillCircle(g, new RectangleF(kx - kd / 2f, ky - kd / 2f, kd, kd), Color.White);
                    FillCircle(g, new RectangleF(kx - kd * 0.22f, ky - kd * 0.22f, kd * 0.44f, kd * 0.44f), IconTo);
                    using (var hand = new Pen(Color.White, Math.Max(1.5f, s * 0.05f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLine(hand, cx, cy, cx + (float)Math.Cos(a) * r * 0.52f, cy + (float)Math.Sin(a) * r * 0.52f);
                    float hub = s * 0.085f;
                    FillCircle(g, new RectangleF(cx - hub / 2f, cy - hub / 2f, hub, hub), Color.White);
                }
            }
            return bmp;
        }

        /// <summary>Writes a multi-size .ico (32-bit DIB frames, PNG for 256 px); build.ps1 embeds it.</summary>
        public static void WriteIco(string path, Color accent)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
            var frames = new byte[sizes.Length][];
            for (int i = 0; i < sizes.Length; i++)
                using (var bmp = AppIcon(sizes[i], accent))
                    frames[i] = sizes[i] >= 256 ? PngBytes(bmp) : DibBytes(bmp);

            using (var fs = new FileStream(path, FileMode.Create))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0);
                    w.Write((ushort)1); w.Write((ushort)32);
                    w.Write(frames[i].Length); w.Write(offset);
                    offset += frames[i].Length;
                }
                foreach (var f in frames) w.Write(f);
            }
        }

        private static byte[] PngBytes(Bitmap bmp)
        {
            using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }
        }

        private static byte[] DibBytes(Bitmap bmp)
        {
            int n = bmp.Width;
            int maskStride = ((n + 31) / 32) * 4;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(40); w.Write(n); w.Write(n * 2); w.Write((ushort)1); w.Write((ushort)32);
                w.Write(0); w.Write(n * n * 4 + maskStride * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                for (int y = n - 1; y >= 0; y--)
                    for (int x = 0; x < n; x++)
                    {
                        Color c = bmp.GetPixel(x, y);
                        w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
                    }
                w.Write(new byte[maskStride * n]);
                return ms.ToArray();
            }
        }
    }

    /// <summary>Reads the Windows theme and accent from the registry.</summary>
    public static class WinTheme
    {
        private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        /// <summary>The taskbar and Start follow this one.</summary>
        public static bool SystemDark { get { return ReadDword(Personalize, "SystemUsesLightTheme", 1) == 0; } }
        public static bool AppsDark { get { return ReadDword(Personalize, "AppsUseLightTheme", 1) == 0; } }

        public static int ReadDword(string key, string name, int fallback)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(key))
                {
                    object v = k == null ? null : k.GetValue(name);
                    return v is int ? (int)v : fallback;
                }
            }
            catch { return fallback; }
        }

        /// <summary>
        /// One shade of the Windows accent: 0 lightest … 3 the accent itself … 6 darkest. Windows uses the light
        /// shades on dark backgrounds and the dark shades on light ones.
        /// </summary>
        /// <summary>False for the README screenshots: they show the fallback colours, not this PC's accent.</summary>
        public static bool UseSystemAccent = true;

        public static Color AccentShade(int index, Color fallback)
        {
            if (!UseSystemAccent) return fallback;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                {
                    var bytes = k == null ? null : k.GetValue("AccentPalette") as byte[];
                    if (bytes != null && bytes.Length >= 32)
                    {
                        int o = Math.Max(0, Math.Min(7, index)) * 4;
                        return Color.FromArgb(255, bytes[o], bytes[o + 1], bytes[o + 2]);
                    }
                }
            }
            catch { }
            return fallback;
        }
    }

    /// <summary>Resolved colours for one surface (light or dark).</summary>
    public sealed class Palette
    {
        public static readonly Color[] Swatches =
        {
            Color.FromArgb(0, 120, 212), Color.FromArgb(135, 100, 184), Color.FromArgb(227, 0, 140), Color.FromArgb(232, 17, 35),
            Color.FromArgb(247, 99, 12), Color.FromArgb(255, 185, 0), Color.FromArgb(16, 137, 62), Color.FromArgb(0, 183, 195),
            Color.FromArgb(122, 117, 116),
        };

        public bool Dark;
        public Color Bg, Card, CardBorder, Text, Muted, Faint, Control, ControlHover, ControlPressed, ControlBorder,
            Accent, AccentHover, OnAccent, Divider, Track, Break, Paused, Done, Warning, Danger;

        /// <summary>Colours for Chroniva's own windows (panel, settings), following the chosen app theme.</summary>
        public static Palette ForApp(Settings s)
        {
            bool dark = s.Theme == ThemeMode.Dark || (s.Theme == ThemeMode.System && WinTheme.AppsDark);
            return Build(dark, s);
        }

        /// <summary>Colours for the pill, which must match the taskbar (Windows mode, not app mode).</summary>
        public static Palette ForTaskbar(Settings s) { return Build(WinTheme.SystemDark, s); }

        public static Palette Build(bool dark, Settings s)
        {
            var p = new Palette { Dark = dark };
            if (dark)
            {
                p.Bg = Color.FromArgb(32, 32, 32);
                p.Card = Color.FromArgb(43, 43, 43);
                p.CardBorder = Color.FromArgb(29, 29, 29);
                p.Text = Color.White;
                p.Muted = Color.FromArgb(200, 200, 200);
                p.Faint = Color.FromArgb(140, 140, 140);
                p.Control = Color.FromArgb(55, 55, 55);
                p.ControlHover = Color.FromArgb(62, 62, 62);
                p.ControlPressed = Color.FromArgb(50, 50, 50);
                p.ControlBorder = Color.FromArgb(68, 68, 68);
                p.Divider = Color.FromArgb(58, 58, 58);
                p.Track = Color.FromArgb(70, 70, 70);
                p.Paused = Color.FromArgb(252, 200, 60);
                p.Done = Color.FromArgb(108, 203, 95);
                p.Warning = Color.FromArgb(252, 200, 60);
                p.Danger = Color.FromArgb(255, 153, 164);
            }
            else
            {
                p.Bg = Color.FromArgb(243, 243, 243);
                p.Card = Color.FromArgb(251, 251, 251);
                p.CardBorder = Color.FromArgb(229, 229, 229);
                p.Text = Color.FromArgb(26, 26, 26);
                p.Muted = Color.FromArgb(92, 92, 92);
                p.Faint = Color.FromArgb(138, 138, 138);
                p.Control = Color.White;
                p.ControlHover = Color.FromArgb(246, 246, 246);
                p.ControlPressed = Color.FromArgb(240, 240, 240);
                p.ControlBorder = Color.FromArgb(222, 222, 222);
                p.Divider = Color.FromArgb(229, 229, 229);
                p.Track = Color.FromArgb(218, 218, 218);
                p.Paused = Color.FromArgb(196, 120, 0);
                p.Done = Color.FromArgb(16, 124, 16);
                p.Warning = Color.FromArgb(157, 93, 0);
                p.Danger = Color.FromArgb(196, 43, 28);
            }

            Color baseAccent = Palette.Swatches[0];
            if (s.AccentArgb == 0) p.Accent = WinTheme.AccentShade(dark ? 1 : 4, dark ? Color.FromArgb(96, 205, 255) : Color.FromArgb(0, 95, 184));
            else
            {
                baseAccent = Color.FromArgb(s.AccentArgb | unchecked((int)0xFF000000));
                p.Accent = dark ? Gfx.Mix(baseAccent, Color.White, 0.30f) : Gfx.Mix(baseAccent, Color.Black, 0.08f);
            }
            p.AccentHover = dark ? Gfx.Mix(p.Accent, Color.Black, 0.10f) : Gfx.Mix(p.Accent, Color.White, 0.12f);
            p.OnAccent = Gfx.OnColor(p.Accent);

            if (s.BreakArgb == 0) p.Break = p.Done;
            else
            {
                var b = Color.FromArgb(s.BreakArgb | unchecked((int)0xFF000000));
                p.Break = dark ? Gfx.Mix(b, Color.White, 0.30f) : Gfx.Mix(b, Color.Black, 0.08f);
            }
            if (s.DoneArgb != 0)
            {
                var d = Color.FromArgb(s.DoneArgb | unchecked((int)0xFF000000));
                p.Done = dark ? Gfx.Mix(d, Color.White, 0.20f) : d;
            }
            return p;
        }

        public Color PhaseColor(Snapshot s)
        {
            if (s.State == TimerState.Paused) return Paused;
            if (s.State == TimerState.Finished) return Done;
            return s.Phase == Phase.Focus ? Accent : Break;
        }
    }
}
