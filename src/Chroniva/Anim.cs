using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Chroniva
{
    public enum ClockFont { Modern, Classic, Din, Condensed, Mono, Serif, Handwritten }
    public enum TextWeight { Light, Regular, Semibold, Bold }
    public enum DigitAnimation { None, SlideDown, SlideUp, Fade, Flip, Pop }
    public enum AnimSpeed { Fast, Normal, Slow }
    public enum DoneEffect { None, Pulse, Blink, Shake }
    public enum PillCorners { Round, Soft, Square }
    public enum Thickness { Thin, Normal, Bold }
    public enum PillSpacing { Tight, Normal, Relaxed, Wide }

    /// <summary>A font family plus style, chosen from fonts that ship with Windows 11.</summary>
    public sealed class FontSpec
    {
        public readonly string Family;
        public readonly FontStyle Style;

        public FontSpec(string family, FontStyle style) { Family = family; Style = style; }

        public Font Make(float px) { return new Font(Family, Math.Max(1f, px), Style, GraphicsUnit.Pixel); }

        private static readonly Dictionary<string, FontFamily> _families = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The family object, cached for the life of the app (outline text is built every frame).</summary>
        public FontFamily FamilyObject
        {
            get
            {
                lock (_families)
                {
                    FontFamily f;
                    if (!_families.TryGetValue(Family, out f))
                    {
                        try { f = new FontFamily(Family); } catch { f = new FontFamily(Fonts.Display); }
                        _families[Family] = f;
                    }
                    return f;
                }
            }
        }

        private static HashSet<string> _installed;

        private static bool Has(string family)
        {
            if (_installed == null)
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var fonts = new InstalledFontCollection())
                    foreach (var f in fonts.Families) set.Add(f.Name);
                _installed = set;
            }
            return _installed.Contains(family);
        }

        public static readonly string[] Names = { "Modern", "Classic", "DIN", "Narrow", "Mono", "Serif", "Hand" };

        public static FontSpec For(ClockFont face, TextWeight weight)
        {
            int w = (int)weight;
            string[] families;
            switch (face)
            {
                case ClockFont.Classic: families = new[] { "Segoe UI Light", "Segoe UI", "Segoe UI Semibold", "Segoe UI" }; break;
                case ClockFont.Din: families = new[] { "Bahnschrift Light", "Bahnschrift", "Bahnschrift SemiBold", "Bahnschrift" }; break;
                case ClockFont.Condensed: families = new[] { "Bahnschrift Light Condensed", "Bahnschrift Condensed", "Bahnschrift SemiBold Condensed", "Bahnschrift Condensed" }; break;
                case ClockFont.Mono:
                    families = Has("Cascadia Mono")
                        ? new[] { "Cascadia Mono Light", "Cascadia Mono", "Cascadia Mono SemiBold", "Cascadia Mono" }
                        : new[] { "Consolas", "Consolas", "Consolas", "Consolas" };
                    break;
                case ClockFont.Serif:
                    families = Has("Sitka Display")
                        ? new[] { "Sitka Display", "Sitka Display", "Sitka Display Semibold", "Sitka Display Semibold" }
                        : new[] { "Georgia", "Georgia", "Georgia", "Georgia" };
                    break;
                case ClockFont.Handwritten: families = new[] { "Ink Free", "Ink Free", "Ink Free", "Ink Free" }; break;
                default: families = new[] { "Segoe UI Variable Display Light", "Segoe UI Variable Display", "Segoe UI Variable Display Semib", "Segoe UI Variable Display" }; break;
            }
            string family = families[w];
            bool bold = weight == TextWeight.Bold || (weight == TextWeight.Semibold && (face == ClockFont.Handwritten || (face == ClockFont.Serif && !Has("Sitka Display")) || (face == ClockFont.Mono && !Has("Cascadia Mono"))));
            if (!Has(family)) { family = weight >= TextWeight.Semibold ? Fonts.DisplaySemibold : Fonts.Display; bold = weight == TextWeight.Bold; }
            return new FontSpec(family, bold ? FontStyle.Bold : FontStyle.Regular);
        }
    }

    /// <summary>
    /// Draws a short text (the time) and animates the characters that change. Text is drawn as outlines, so
    /// digits can be bent around a wheel or folded like a split-flap card without rendering artefacts.
    /// Keep one per place the time is drawn; call <see cref="Draw"/> every frame while <see cref="Busy"/>.
    /// </summary>
    public sealed class TextAnimator
    {
        private string _cur, _prev;
        private int _start;
        public int Duration = 380;

        public static int Ms(AnimSpeed s) { return s == AnimSpeed.Fast ? 240 : s == AnimSpeed.Slow ? 750 : 450; }

        public bool Busy { get { return _prev != null && unchecked(Environment.TickCount - _start) < Duration; } }

        private void Set(string text, bool animate)
        {
            if (text == _cur) { if (!animate) _prev = null; return; }
            _prev = animate && _cur != null ? _cur : null;
            _cur = text;
            _start = Environment.TickCount;
        }

        /// <summary>Maps a point of a glyph outline (relative to the text's centre) to where it is drawn.</summary>
        private delegate PointF Mapper(PointF p);

        private sealed class Ctx
        {
            public Graphics G;
            public FontSpec Font;
            public float Px;
            public RectangleF Box;
            public Color Color;
            public bool DimColon;
        }

        /// <param name="dimColon">Draws ':' faintly (the blinking colon).</param>
        /// <param name="dx">Horizontal offset, for the "shake" effect.</param>
        public void Draw(Graphics g, string text, RectangleF box, FontSpec font, float maxPx, Color color, DigitAnimation anim, int durationMs, bool dimColon, float dx)
        {
            Duration = Math.Max(1, durationMs);
            text = text ?? "";
            Set(text, anim != DigitAnimation.None);
            float p = Busy ? unchecked(Environment.TickCount - _start) / (float)Duration : 1f;
            if (p >= 1f) _prev = null;

            float px = FitSize(g, text, box, font, maxPx);
            if (_prev != null) px = Math.Min(px, FitSize(g, _prev, box, font, maxPx));
            var x = new Ctx { G = g, Font = font, Px = px, Box = box, Color = color, DimColon = dimColon };
            var saved = g.Save();
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.SetClip(new RectangleF(box.X - px, box.Y, box.Width + 2 * px, box.Height), CombineMode.Intersect);
            if (dx != 0) g.TranslateTransform(dx, 0);
            using (var f = font.Make(px))
            using (var sf = Format())
            {
                if (_prev == null) DrawRun(x, f, sf, text);
                else if (_prev.Length != text.Length)
                {
                    // Different length (10:00 → 9:59): the whole text changes as one piece.
                    float ow = Width(g, _prev, f, sf), nw = Width(g, text, f, sf);
                    Transition(x, _prev, text, box.X + (box.Width - ow) / 2f, ow, box.X + (box.Width - nw) / 2f, nw, anim, p);
                }
                else
                {
                    float[] ox, ow, nx, nw;
                    Layout(g, _prev, f, sf, box, out ox, out ow);
                    Layout(g, text, f, sf, box, out nx, out nw);
                    int changed = 0;
                    for (int i = 0; i < text.Length; i++) if (text[i] != _prev[i]) changed++;
                    float step = changed > 1 ? Math.Min(0.14f, 0.45f / (changed - 1)) : 0f;
                    float span = 1f - step * Math.Max(0, changed - 1);
                    int rank = 0;
                    for (int i = text.Length - 1; i >= 0; i--)
                    {
                        string n = text[i].ToString();
                        if (text[i] == _prev[i]) { Glyphs(x, n, nx[i], nw[i], 1f, null); continue; }
                        // Changed digits ripple from right to left, a few milliseconds apart.
                        float q = Clamp((p - rank * step) / span);
                        rank++;
                        Transition(x, _prev[i].ToString(), n, ox[i], ow[i], nx[i], nw[i], anim, q);
                    }
                }
            }
            g.SmoothingMode = mode;
            g.Restore(saved);
        }

        private static void Transition(Ctx x, string old, string neu, float ox, float ow, float nx, float nw, DigitAnimation anim, float q)
        {
            float h = x.Box.Height;
            switch (anim)
            {
                case DigitAnimation.SlideDown:
                case DigitAnimation.SlideUp:
                {
                    // A number wheel: the new digit rolls in from above, tilted away, and straightens as it
                    // reaches the middle; the old one rolls on round the drum and out of sight.
                    float dir = anim == DigitAnimation.SlideDown ? 1f : -1f;
                    const float step = 1.45f;                     // radians between two digits on the drum
                    float e = EaseOutBack(q, 0.9f);
                    float r = h * 0.50f;
                    float to = dir * step * e, tn = -dir * step * (1f - e);
                    // Turning away from you, a digit darkens and disappears over the edge of the drum.
                    Glyphs(x, old, ox, ow, Facing(to), Drum(r, to));
                    Glyphs(x, neu, nx, nw, Facing(tn), Drum(r, tn));
                    break;
                }
                case DigitAnimation.Fade:
                    Glyphs(x, old, ox, ow, 1f - EaseOut(q), null);
                    Glyphs(x, neu, nx, nw, EaseOut(q), null);
                    break;
                case DigitAnimation.Flip:
                {
                    // A split-flap card hinged across the middle: the old top half folds down towards you,
                    // then the new bottom half falls into place. Never two halves on top of each other.
                    float d = h * 3f;
                    if (q < 0.5f)
                    {
                        float t = q * 2f;
                        double a = t * t * Math.PI / 2;
                        Half(x, old, ox, ow, false, 1f, null);
                        if (Math.Cos(a) > 0.06) Half(x, old, ox, ow, true, 1f - 0.4f * (float)Math.Sin(a), Fold(a, d));
                    }
                    else
                    {
                        double a = (1 - EaseOut((q - 0.5f) * 2f)) * Math.PI / 2;
                        Half(x, neu, nx, nw, true, 1f, null);
                        if (Math.Cos(a) > 0.06) Half(x, neu, nx, nw, false, 1f - 0.4f * (float)Math.Sin(a), Fold(a, d));
                    }
                    break;
                }
                case DigitAnimation.Pop:
                {
                    float s = 0.45f + 0.55f * EaseOutBack(q, 1.70158f);
                    float so = 1f - 0.3f * q;
                    Glyphs(x, old, ox, ow, Math.Max(0f, 1f - q * 3f), pt => new PointF(pt.X * so, pt.Y * so));
                    Glyphs(x, neu, nx, nw, Math.Min(1f, q * 2.5f), pt => new PointF(pt.X * s, pt.Y * s));
                    break;
                }
                default:
                    Glyphs(x, neu, nx, nw, 1f, null);
                    break;
            }
        }

        private static float Facing(float theta)
        {
            double c = Math.Cos(theta);
            return c <= 0 ? 0f : (float)Math.Pow(c, 1.6);
        }

        /// <summary>A digit printed on a drum of radius <paramref name="r"/>, turned by <paramref name="theta"/> (0 = facing you).</summary>
        private static Mapper Drum(float r, float theta)
        {
            float d = r * 4f;   // viewing distance: the perspective that makes it look tilted
            return pt =>
            {
                double phi = theta + pt.Y / r;
                if (phi > Math.PI / 2) phi = Math.PI / 2;
                if (phi < -Math.PI / 2) phi = -Math.PI / 2;
                double y = r * Math.Sin(phi), z = r * (Math.Cos(phi) - 1);
                double k = d / (d - z);
                return new PointF((float)(pt.X * k), (float)(y * k));
            };
        }

        /// <summary>Half a card turned by <paramref name="a"/> about the horizontal middle line, its free edge towards you.</summary>
        private static Mapper Fold(double a, float d)
        {
            double c = Math.Cos(a), s = Math.Sin(a);
            return pt =>
            {
                double z = Math.Abs(pt.Y) * s;
                double k = d / (d - z);
                return new PointF((float)(pt.X * k), (float)(pt.Y * c * k));
            };
        }

        /// <summary>The top (or bottom) half of a glyph, clipped at the middle line.</summary>
        private static void Half(Ctx x, string s, float left, float w, bool top, float alpha, Mapper map)
        {
            var g = x.G;
            var state = g.Save();
            float cy = x.Box.Y + x.Box.Height / 2f;
            var clip = top ? new RectangleF(left - x.Px, x.Box.Y - x.Px, w + 2 * x.Px, cy - x.Box.Y + x.Px)
                           : new RectangleF(left - x.Px, cy, w + 2 * x.Px, x.Box.Bottom - cy + x.Px);
            g.SetClip(clip, CombineMode.Intersect);
            Glyphs(x, s, left, w, alpha, map);
            g.Restore(state);
        }

        /// <summary>Fills the outline of <paramref name="s"/>, centred in the slot at <paramref name="left"/>.</summary>
        private static void Glyphs(Ctx x, string s, float left, float w, float alpha, Mapper map)
        {
            if (alpha <= 0.01f || string.IsNullOrEmpty(s)) return;
            Color c = x.DimColon && s == ":" ? Gfx.A(x.Color, x.Color.A * 30 / 100) : x.Color;
            c = Gfx.A(c, (int)(c.A * Math.Min(1f, alpha)));
            float h = x.Box.Height;
            using (var path = new GraphicsPath())
            using (var sf = Format())
            {
                path.AddString(s, x.Font.FamilyObject, (int)x.Font.Style, x.Px, new RectangleF(-w / 2f - x.Px, -h / 2f + x.Px * 0.02f, w + 2 * x.Px, h), sf);
                if (path.PointCount == 0) return;
                GraphicsPath shape = path;
                if (map != null)
                {
                    path.Flatten(null, 0.15f);
                    var pts = path.PathPoints;
                    var types = path.PathTypes;
                    for (int i = 0; i < pts.Length; i++) pts[i] = map(pts[i]);
                    shape = new GraphicsPath(pts, types, path.FillMode);
                }
                var state = x.G.Save();
                x.G.TranslateTransform(left + w / 2f, x.Box.Y + h / 2f);
                using (var b = new SolidBrush(c)) x.G.FillPath(b, shape);
                x.G.Restore(state);
                if (shape != path) shape.Dispose();
            }
        }

        private static void DrawRun(Ctx x, Font f, StringFormat sf, string s)
        {
            if (!x.DimColon || s.IndexOf(':') < 0)
            {
                float w = Width(x.G, s, f, sf);
                Glyphs(x, s, x.Box.X + (x.Box.Width - w) / 2f, w, 1f, null);
                return;
            }
            float[] xs, ws;
            Layout(x.G, s, f, sf, x.Box, out xs, out ws);
            for (int i = 0; i < s.Length; i++) Glyphs(x, s[i].ToString(), xs[i], ws[i], 1f, null);
        }

        private static void Layout(Graphics g, string s, Font f, StringFormat sf, RectangleF box, out float[] xs, out float[] ws)
        {
            xs = new float[s.Length];
            ws = new float[s.Length];
            float total = 0;
            for (int i = 0; i < s.Length; i++) { ws[i] = Width(g, s[i].ToString(), f, sf); total += ws[i]; }
            float x = box.X + (box.Width - total) / 2f;
            for (int i = 0; i < s.Length; i++) { xs[i] = x; x += ws[i]; }
        }

        private static float Width(Graphics g, string s, Font f, StringFormat sf)
        {
            return g.MeasureString(s, f, new PointF(0, 0), sf).Width;
        }

        public static float FitSize(Graphics g, string text, RectangleF box, FontSpec font, float maxPx)
        {
            float px = maxPx;
            using (var sf = Format())
                for (int i = 0; i < 24 && px > 4; i++)
                {
                    using (var f = font.Make(px))
                        if (g.MeasureString(text, f, new PointF(0, 0), sf).Width <= box.Width) break;
                    px *= 0.92f;
                }
            return px;
        }

        public static float MeasureWidth(Graphics g, string text, FontSpec font, float px)
        {
            using (var f = font.Make(px))
            using (var sf = Format())
                return g.MeasureString(text, f, new PointF(0, 0), sf).Width;
        }

        private static StringFormat Format()
        {
            var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            sf.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoClip;
            return sf;
        }

        private static float Clamp(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
        private static float EaseOut(float t) { t = Clamp(t); float u = 1 - t; return 1 - u * u * u; }
        private static float EaseOutBack(float t, float c1)
        {
            t = Clamp(t);
            float c3 = c1 + 1f, u = t - 1f;
            return 1f + c3 * u * u * u + c1 * u * u;
        }
    }
}
