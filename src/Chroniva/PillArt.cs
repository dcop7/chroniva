using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Chroniva
{
    public enum PillZone { None, Button, Body }

    /// <summary>Everything needed to draw the pill once. Built on the UI thread, drawn on the pill thread.</summary>
    public sealed class PillModel
    {
        public TimerState State;
        public Phase Phase;
        public double Fraction = 1;
        public string Text = "";
        public string HoverText;
        /// <summary>Text the pill's width must leave room for (the end time shown on hover), also while paused.</summary>
        public string ReserveText;
        public string Label = "";
        public bool IconOnly, ShowLabel;
        public DateTime PulseUntilUtc;
        public PillStyle Style;
        public ProgressStyle Progress;
        public Color PhaseColor;
        public Palette P;
        public FontSpec Font;
        public DigitAnimation Anim = DigitAnimation.None;
        public int AnimMs = 380;
        public bool DimColon;
        public DoneEffect DoneFx = DoneEffect.Pulse;
        public PillCorners Corners;
        public Thickness Weight = Thickness.Normal;
        public PillSpacing Spacing = PillSpacing.Normal;

        /// <summary>True while the time's-up effect plays (it needs animation frames).</summary>
        public bool Pulsing { get { return State == TimerState.Finished && DoneFx != DoneEffect.None && DateTime.UtcNow < PulseUntilUtc; } }

        public float Radius(int h)
        {
            return Corners == PillCorners.Square ? h * 0.16f : Corners == PillCorners.Soft ? h * 0.30f : h / 2f;
        }
    }

    /// <summary>Draws the taskbar pill. Shared by the real pill and the live preview in Settings.</summary>
    public static class PillArt
    {
        /// <summary>The round start/pause button at the left of the pill.</summary>
        public static RectangleF ButtonRect(int w, int h, bool iconOnly)
        {
            float d = h * 0.66f;
            if (iconOnly) return new RectangleF((w - d) / 2f, (h - d) / 2f, d, d);
            float pad = (h - d) / 2f;
            return new RectangleF(pad, pad, d, d);
        }

        // Horizontal layout, shared with the width calculation in App.
        /// <summary>Extra room on each side of the time, as chosen in Settings › Taskbar › Spacing.</summary>
        public static float Gap(float h, PillSpacing s)
        {
            return h * (s == PillSpacing.Tight ? 0f : s == PillSpacing.Relaxed ? 0.30f : s == PillSpacing.Wide ? 0.48f : 0.16f);
        }
        public static float TextLeft(float h, PillSpacing s) { return h * 0.17f + h * 0.66f + h * 0.10f + Gap(h, s); }   // pad + button + gap
        public static float EndSpace(float h, PillSpacing s) { return h * 0.28f + Gap(h, s); }

        /// <summary>Which part of the pill is under <paramref name="pt"/> (the mouse is over the pill).</summary>
        public static PillZone HitTest(int w, int h, PillModel m, Point pt)
        {
            if (pt.X < 0 || pt.Y < 0 || pt.X >= w || pt.Y >= h) return PillZone.None;
            if (m == null) return PillZone.Body;
            if (m.IconOnly) return PillZone.Button;
            var b = ButtonRect(w, h, false);
            return pt.X <= b.Right + h * 0.08f ? PillZone.Button : PillZone.Body;
        }

        private static float StrokeFactor(Thickness t) { return t == Thickness.Thin ? 0.085f : t == Thickness.Bold ? 0.18f : 0.13f; }

        /// <param name="text">Animates the time; may be null (no animation).</param>
        public static void Draw(Graphics g, int w, int h, PillModel m, PillZone hover, TextAnimator text)
        {
            Gfx.Prepare(g);
            g.TextRenderingHint = TextRenderingHint.AntiAlias; // grayscale: the pill is drawn with per-pixel alpha
            var P = m.P;
            bool dark = P.Dark;
            bool active = m.State == TimerState.Running || m.State == TimerState.Paused;
            bool finished = m.State == TimerState.Finished;
            bool hot = hover != PillZone.None;
            var font = m.Font ?? new FontSpec(Fonts.DisplaySemibold, FontStyle.Regular);

            Color white = Color.White, black = Color.Black;
            Color fg = dark ? white : Color.FromArgb(26, 26, 26);
            Color glass = dark ? Gfx.A(white, hot ? 0x24 : 0x14) : Gfx.A(black, hot ? 0x12 : 0x09);
            Color border = dark ? Gfx.A(white, 0x1C) : Gfx.A(black, 0x14);
            Color fill;
            Color phase = m.PhaseColor;

            switch (m.Style)
            {
                case PillStyle.Solid:
                    if (active || finished)
                    {
                        fill = hot ? Gfx.Mix(phase, dark ? white : black, 0.10f) : phase;
                        fg = Gfx.OnColor(fill);
                        border = Color.Transparent;
                    }
                    else fill = glass;
                    break;
                case PillStyle.Minimal:
                    fill = hot ? glass : Color.FromArgb(1, 0, 0, 0); // alpha 1 keeps the pill clickable
                    border = hot ? border : Color.Transparent;
                    break;
                default:
                    fill = glass;
                    break;
            }

            float shake = 0;
            if (finished)
            {
                // Time's up: "Done" on green, with a short effect.
                int alpha = m.Style == PillStyle.Minimal && !hot ? 0 : 230;
                if (m.Pulsing)
                {
                    int t = Environment.TickCount;
                    switch (m.DoneFx)
                    {
                        case DoneEffect.Pulse: alpha = (int)(150 + 105 * (0.5 + 0.5 * Math.Cos((t % 1400) / 1400.0 * 2 * Math.PI))); break;
                        case DoneEffect.Blink: alpha = (t / 450) % 2 == 0 ? 235 : 70; break;
                        case DoneEffect.Shake:
                        {
                            alpha = 230;
                            int c = t % 1800;
                            if (c < 600) shake = (float)(Math.Sin(c * 0.06) * h * 0.09 * (1 - c / 600.0));
                            break;
                        }
                    }
                }
                if (alpha > 0)
                {
                    fill = Gfx.A(P.Done, alpha);
                    fg = Gfx.OnColor(P.Done);
                    border = Color.Transparent;
                }
                else fg = P.Done;
            }

            var full = new RectangleF(0.5f, 0.5f, w - 1f, h - 1f);
            float radius = Math.Min(m.Radius(h), (w - 1f) / 2f);
            g.Clear(Color.Transparent);
            Gfx.FillRound(g, full, radius, fill);

            // "Fill" progress: the pill itself drains from right to left.
            if (m.Progress == ProgressStyle.Fill && active && !m.IconOnly)
            {
                using (var clip = Gfx.Round(full, radius))
                {
                    var saved = g.Clip;
                    g.SetClip(clip);
                    using (var b = new SolidBrush(Gfx.A(m.Style == PillStyle.Solid ? fg : phase, m.Style == PillStyle.Solid ? 0x30 : 0x55)))
                        g.FillRectangle(b, 0, 0, (float)(w * m.Fraction), h);
                    g.Clip = saved;
                }
            }
            Gfx.StrokeRound(g, full, radius, border, 1f);

            DrawButton(g, w, h, m, hover, fg, phase, active, finished);
            if (m.IconOnly) return;

            var btn = ButtonRect(w, h, false);
            bool bar = m.Progress == ProgressStyle.Bar && active;
            float left = TextLeft(h, m.Spacing), right = w - EndSpace(h, m.Spacing);
            var box = new RectangleF(left, 0, Math.Max(4, right - left), bar ? h * 0.88f : h);

            string s = hover == PillZone.Body && m.HoverText != null ? m.HoverText : m.Text;
            Color textColor = finished && m.Style == PillStyle.Minimal && !hot && fill.A < 10 ? P.Done : fg;
            if (m.State == TimerState.Idle) textColor = Gfx.A(fg, hot ? 0xB0 : 0x80);   // grey: nothing is counting yet
            var anim = text ?? new TextAnimator();
            if (m.ShowLabel && !string.IsNullOrEmpty(m.Label) && s == m.Text)
                DrawLabelled(g, m, anim, font, m.Label, s, box, textColor, h, shake);
            else
                anim.Draw(g, s, box, font, h * 0.44f, textColor, m.Anim, m.AnimMs, m.DimColon, shake);

            if (bar)
            {
                float th = Math.Max(2f, h * 0.075f * StrokeFactor(m.Weight) / 0.13f);
                float y = h * 0.80f - th / 2f;
                var track = new RectangleF(left + h * 0.04f, y, right - left - h * 0.08f, th);
                Gfx.FillRound(g, track, th / 2f, Gfx.A(fg, 0x33));
                var done = new RectangleF(track.X, y, Math.Max(th, (float)(track.Width * m.Fraction)), th);
                Gfx.FillRound(g, done, th / 2f, m.Style == PillStyle.Solid ? fg : phase);
            }
        }

        private static void DrawLabelled(Graphics g, PillModel m, TextAnimator anim, FontSpec font, string label, string time, RectangleF box, Color fg, int h, float shake)
        {
            float timePx = h * 0.44f, labelPx = h * 0.32f;
            float tw = TextAnimator.MeasureWidth(g, time, font, timePx);
            float lw = Gfx.MeasureWidth(g, label, Fonts.Text, labelPx);
            float gap = h * 0.16f;
            float scale = Math.Min(1f, box.Width / (tw + gap + lw));
            timePx *= scale; labelPx *= scale; tw *= scale; lw *= scale; gap *= scale;
            float x = box.X + (box.Width - (tw + gap + lw)) / 2f + shake;
            using (var lf = new Font(Fonts.Text, labelPx, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var lb = new SolidBrush(Gfx.A(fg, 0xC0)))
            using (var sf = Gfx.Centered())
            {
                sf.Alignment = StringAlignment.Near;
                g.DrawString(label, lf, lb, new RectangleF(x, box.Y + h * 0.015f, lw + 4, box.Height), sf);
            }
            anim.Draw(g, time, new RectangleF(x + lw + gap, box.Y, tw + 2, box.Height), font, timePx, fg, m.Anim, m.AnimMs, m.DimColon, 0);
        }

        private static void DrawButton(Graphics g, int w, int h, PillModel m, PillZone hover, Color fg, Color phase, bool active, bool finished)
        {
            var b = ButtonRect(w, h, m.IconOnly);
            bool hot = hover == PillZone.Button;
            bool solid = m.Style == PillStyle.Solid && (active || finished);
            Color ringColor = solid ? fg : phase;

            char glyph = '\0';
            if (hot) glyph = m.State == TimerState.Running ? Glyph.Pause : finished ? Glyph.Check : Glyph.Play;
            else if (m.State == TimerState.Idle) glyph = Glyph.Play;
            else if (m.State == TimerState.Paused) glyph = Glyph.Pause;
            else if (finished) glyph = Glyph.Check;

            if (hot) Gfx.FillCircle(g, b, Gfx.A(fg, 0x26));

            if (m.Progress == ProgressStyle.Ring && !finished && !m.IconOnly)
            {
                float stroke = Math.Max(1.5f, b.Width * StrokeFactor(m.Weight));
                var ring = RectangleF.Inflate(b, -stroke / 2f, -stroke / 2f);
                using (var tp = new Pen(Gfx.A(fg, solid ? 0x45 : 0x3A), stroke)) g.DrawEllipse(tp, ring);
                if (active && m.Fraction > 0.002)
                    using (var ap = new Pen(ringColor, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawArc(ap, ring, -90, (float)(360 * m.Fraction));
            }
            else if (!finished && !hot)
            {
                // Without a ring: a soft disc in the phase colour.
                Gfx.FillCircle(g, b, Gfx.A(solid ? fg : phase, solid ? 0x30 : (m.State == TimerState.Idle ? 0x2A : 0x40)));
                if (m.State == TimerState.Running)
                {
                    float d = b.Width * 0.30f;
                    Gfx.FillCircle(g, new RectangleF(b.X + (b.Width - d) / 2, b.Y + (b.Height - d) / 2, d, d), ringColor);
                }
            }

            if (glyph == Glyph.Pause)
            {
                Color gc = hot ? fg : (solid ? fg : phase);
                PauseBars(g, b, gc);
            }
            else if (glyph != '\0')
            {
                Color gc = finished || hot || m.State == TimerState.Idle ? fg : (solid ? fg : phase);
                Gfx.DrawGlyph(g, glyph, b, gc, b.Width * (finished && !hot ? 0.50f : 0.42f));
            }
        }

        /// <summary>Solid pause bars (the outline glyph reads as "00" at taskbar sizes).</summary>
        public static void PauseBars(Graphics g, RectangleF b, Color c)
        {
            float bw = Math.Max(1.5f, b.Width * 0.11f), bh = b.Height * 0.36f, gap = b.Width * 0.09f;
            float cx = b.X + b.Width / 2f, cy = b.Y + b.Height / 2f;
            Gfx.FillRound(g, new RectangleF(cx - gap / 2f - bw, cy - bh / 2f, bw, bh), bw / 2.5f, c);
            Gfx.FillRound(g, new RectangleF(cx + gap / 2f, cy - bh / 2f, bw, bh), bw / 2.5f, c);
        }
    }
}
