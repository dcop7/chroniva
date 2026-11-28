using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Chroniva
{
    /// <summary>
    /// A tiny retained-mode UI: a double-buffered control that paints a list of widgets in the Windows 11 style
    /// (both themes), with hover/press states, wheel input and keyboard capture for shortcut boxes.
    /// </summary>
    public sealed class Canvas : Control
    {
        public readonly List<Widget> Widgets = new List<Widget>();
        public Func<Palette> PaletteSource;
        public Func<Palette, Color> Background;
        public float S = 1f;
        public int ContentHeight;
        public Widget Hover, Pressed, KeyTarget;
        public Point Mouse = new Point(-1, -1);   // content coordinates
        /// <summary>False for windows that must never take the keyboard (the quick pop-up).</summary>
        public bool TakesFocus = true;
        private int _scrollY;
        private bool _glass;
        private Point _downAt;
        private bool _dragging;

        /// <summary>
        /// Paints with real transparency, so a Windows backdrop (Acrylic) shows through wherever nothing is drawn.
        /// Everything goes into a 32-bit buffer that keeps its alpha; text is drawn with GDI+, because GDI text
        /// would come out see-through on glass.
        /// </summary>
        public bool Glass
        {
            get { return _glass; }
            set
            {
                if (value == _glass) return;
                _glass = value;
                SetStyle(ControlStyles.OptimizedDoubleBuffer, !value);   // glass has its own buffer
                Invalidate();
            }
        }

        private IntPtr _dib, _dibDc, _dibBits;
        private int _dibW, _dibH;
        private readonly Dictionary<string, Font> _fonts = new Dictionary<string, Font>();
        private float _fontScale;

        public Canvas()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
        }

        public Palette P { get { return PaletteSource(); } }
        public int Px(float logical) { return (int)Math.Round(logical * S); }

        public int ScrollY
        {
            get { return _scrollY; }
            set
            {
                int v = Math.Max(0, Math.Min(Math.Max(0, ContentHeight - Height), value));
                if (v != _scrollY) { _scrollY = v; Invalidate(); }
            }
        }

        public void Clear()
        {
            Widgets.Clear();
            Hover = Pressed = KeyTarget = null;
            _scrollY = 0;
        }

        public T Add<T>(T w) where T : Widget { Widgets.Add(w); return w; }

        public Font GetFont(string family, float logicalPx)
        {
            if (_fontScale != S)
            {
                foreach (var f in _fonts.Values) f.Dispose();
                _fonts.Clear();
                _fontScale = S;
            }
            string key = family + "|" + logicalPx;
            Font font;
            if (!_fonts.TryGetValue(key, out font))
                _fonts[key] = font = new Font(family, Math.Max(1f, logicalPx * S), FontStyle.Regular, GraphicsUnit.Pixel);
            return font;
        }

        private const TextFormatFlags Base = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
                                             TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping;

        public void DrawText(Graphics g, string text, Font font, Rectangle r, Color c, TextFormatFlags align)
        {
            if (string.IsNullOrEmpty(text) || c.A == 0) return;
            if (_glass) { DrawTextPlus(g, text, font, r, c, align, false); return; }
            TextRenderer.DrawText(g, text, font, r, c, Base | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | align);
        }

        public void Wrapped(Graphics g, string text, Font font, Rectangle r, Color c)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (_glass) { DrawTextPlus(g, text, font, r, c, TextFormatFlags.Left, true); return; }
            TextRenderer.DrawText(g, text, font, r, c, TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding |
                                                       TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);
        }

        public Size Measure(string text, Font font)
        {
            if (_glass)
            {
                if (string.IsNullOrEmpty(text)) return new Size(0, (int)Math.Ceiling(font.GetHeight()));
                lock (MeasureBitmap)
                    using (var g = Graphics.FromImage(MeasureBitmap))
                    using (var sf = PlusFormat(TextFormatFlags.Left, false))
                    {
                        var s = g.MeasureString(text, font, new PointF(0, 0), sf);
                        return new Size((int)Math.Ceiling(s.Width), (int)Math.Ceiling(Math.Max(s.Height, font.GetHeight())));
                    }
            }
            return TextRenderer.MeasureText(text ?? "", font, new Size(int.MaxValue, int.MaxValue), Base);
        }

        public int WrappedHeight(string text, Font font, int width)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            if (_glass)
                lock (MeasureBitmap)
                    using (var g = Graphics.FromImage(MeasureBitmap))
                    using (var sf = PlusFormat(TextFormatFlags.Left, true))
                        return (int)Math.Ceiling(g.MeasureString(text, font, width, sf).Height);
            return TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height;
        }

        private static readonly Bitmap MeasureBitmap = new Bitmap(1, 1);

        private static StringFormat PlusFormat(TextFormatFlags align, bool wrap)
        {
            var sf = new StringFormat(StringFormat.GenericTypographic);
            sf.Alignment = (align & TextFormatFlags.HorizontalCenter) != 0 ? StringAlignment.Center : (align & TextFormatFlags.Right) != 0 ? StringAlignment.Far : StringAlignment.Near;
            sf.LineAlignment = wrap ? StringAlignment.Near : StringAlignment.Center;
            sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
            if (!wrap) { sf.FormatFlags |= StringFormatFlags.NoWrap; sf.Trimming = StringTrimming.EllipsisCharacter; }
            return sf;
        }

        /// <summary>Text for glass surfaces: GDI+ keeps the alpha channel intact (grayscale anti-aliasing).</summary>
        private static void DrawTextPlus(Graphics g, string text, Font font, Rectangle r, Color c, TextFormatFlags align, bool wrap)
        {
            var old = g.TextRenderingHint;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using (var b = new SolidBrush(c))
            using (var sf = PlusFormat(align, wrap))
                g.DrawString(text, font, b, new RectangleF(r.X, r.Y, r.Width, r.Height), sf);
            g.TextRenderingHint = old;
        }

        public void DrawGlyph(Graphics g, char glyph, Rectangle r, Color c, float logicalPx)
        {
            DrawText(g, glyph.ToString(), GetFont(Fonts.Icon, logicalPx), r, c, TextFormatFlags.HorizontalCenter);
        }

        // ---------------------------------------------------------------- painting

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_glass) { PaintGlass(e); return; }
            PaintContent(e.Graphics, e.ClipRectangle);
        }

        /// <summary>Paints everything onto <paramref name="g"/>, without the canvas being on screen (README screenshots).</summary>
        public void RenderTo(Graphics g) { PaintContent(g, new Rectangle(0, 0, Width, Height)); }

        private void PaintGlass(PaintEventArgs e)
        {
            int w = Math.Max(1, Width), h = Math.Max(1, Height);
            if (_dib == IntPtr.Zero || w != _dibW || h != _dibH)
            {
                FreeDib();
                IntPtr screen = Native.GetDC(IntPtr.Zero);
                var bi = new Native.BITMAPINFOHEADER
                {
                    biSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER)),
                    biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32,
                };
                _dib = Native.CreateDIBSection(screen, ref bi, 0, out _dibBits, IntPtr.Zero, 0);
                _dibDc = Native.CreateCompatibleDC(screen);
                Native.SelectObject(_dibDc, _dib);
                Native.ReleaseDC(IntPtr.Zero, screen);
                _dibW = w; _dibH = h;
            }
            var clip = Rectangle.Intersect(e.ClipRectangle, new Rectangle(0, 0, w, h));
            if (clip.IsEmpty) return;
            // The buffer persists, so only the invalidated part is redrawn (the ring animates in a small area).
            using (var bmp = new Bitmap(w, h, w * 4, System.Drawing.Imaging.PixelFormat.Format32bppPArgb, _dibBits))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SetClip(clip);
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;   // replace, don't blend: a see-through tint
                using (var b = new SolidBrush(Background != null ? Background(P) : Color.Transparent)) g.FillRectangle(b, clip);
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
                PaintContent(g, clip, false);
            }
            IntPtr hdc = e.Graphics.GetHdc();
            try { Native.BitBlt(hdc, clip.X, clip.Y, clip.Width, clip.Height, _dibDc, clip.X, clip.Y, Native.SRCCOPY); }
            finally { e.Graphics.ReleaseHdc(hdc); }
        }

        private void FreeDib()
        {
            if (_dibDc != IntPtr.Zero) { Native.DeleteDC(_dibDc); _dibDc = IntPtr.Zero; }
            if (_dib != IntPtr.Zero) { Native.DeleteObject(_dib); _dib = IntPtr.Zero; }
        }

        private void PaintContent(Graphics g, Rectangle clipRect, bool clear = true)
        {
            var p = P;
            if (clear) g.Clear(Background != null ? Background(p) : p.Bg);
            Gfx.Prepare(g);
            g.TranslateTransform(0, -_scrollY);
            var clip = clipRect;
            clip.Offset(0, _scrollY);
            foreach (var w in Widgets)
            {
                if (!w.IsVisible) continue;
                if (w.Bounds.Bottom < _scrollY || w.Bounds.Top > _scrollY + Height) continue;
                if (!w.Bounds.IntersectsWith(clip)) continue;   // animations repaint small areas often
                try { w.Paint(this, g); } catch { }
            }
            g.ResetTransform();
            if (ContentHeight > Height)
            {
                float track = Height - Px(8);
                float thumb = Math.Max(Px(32), track * Height / ContentHeight);
                float y = Px(4) + (track - thumb) * _scrollY / Math.Max(1, ContentHeight - Height);
                Gfx.FillRound(g, new RectangleF(Width - Px(7), y, Px(3), thumb), Px(1.5f), Gfx.A(p.Text, 0x50));
            }
        }

        // ---------------------------------------------------------------- input

        private Widget HitTest(Point content)
        {
            for (int i = Widgets.Count - 1; i >= 0; i--)
            {
                var w = Widgets[i];
                if (w.Interactive && w.IsVisible && w.Bounds.Contains(content)) return w;
            }
            return null;
        }

        private Point ToContent(Point p) { return new Point(p.X, p.Y + _scrollY); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Mouse = ToContent(e.Location);
            // Dragging (the panel's ring): starts once the mouse has moved a few pixels with the button down.
            if (Pressed != null && Pressed.CanDrag && (e.Button & MouseButtons.Left) != 0)
            {
                if (!_dragging && (Math.Abs(Mouse.X - _downAt.X) >= Px(4) || Math.Abs(Mouse.Y - _downAt.Y) >= Px(4)))
                {
                    _dragging = true;
                    Pressed.DragStart(this, _downAt);
                }
                if (_dragging) { Pressed.DragMove(this, Mouse); Invalidate(); return; }
            }
            var hit = HitTest(Mouse);
            if (hit != Hover) { Hover = hit; Invalidate(); }
            else if (hit != null && hit.TracksMouse) Invalidate();
            Cursor = hit != null && hit.Enabled ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Mouse = new Point(-1, -1);
            if (Hover != null) { Hover = null; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (TakesFocus) Focus();
            if (e.Button != MouseButtons.Left) return;
            var hit = HitTest(ToContent(e.Location));
            if (KeyTarget != null && KeyTarget != hit) { var k = KeyTarget; KeyTarget = null; k.Leave(this); }
            Pressed = hit != null && hit.Enabled ? hit : null;
            _downAt = ToContent(e.Location);
            _dragging = false;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            var pt = ToContent(e.Location);
            var hit = HitTest(pt);
            var pressed = Pressed;
            Pressed = null;
            if (_dragging)
            {
                // A drag is not a click.
                _dragging = false;
                if (pressed != null) try { pressed.DragEnd(this); } catch (Exception ex) { App.Log(ex); }
                Invalidate();
                return;
            }
            if (pressed != null && hit == pressed && e.Button == MouseButtons.Left)
            {
                try { pressed.Click(this, pt); } catch (Exception ex) { App.Log(ex); }
            }
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            var hit = HitTest(ToContent(e.Location));
            int dir = Math.Sign(e.Delta);
            if (hit != null && hit.Enabled && hit.Wheel(this, dir)) { Invalidate(); return; }
            ScrollY -= dir * Px(48);
            OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, e.X, e.Y, 0));
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (KeyTarget != null && KeyTarget.Key(this, keyData)) { Invalidate(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            if (KeyTarget != null) { var k = KeyTarget; KeyTarget = null; k.Leave(this); Invalidate(); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) foreach (var f in _fonts.Values) f.Dispose();
            FreeDib();
            base.Dispose(disposing);
        }
    }

    public abstract class Widget
    {
        public Rectangle Bounds;
        public bool Visible = true;
        public Func<bool> VisibleIf, EnabledIf;

        public bool IsVisible { get { return Visible && (VisibleIf == null || VisibleIf()); } }
        public bool Enabled { get { return EnabledIf == null || EnabledIf(); } }
        public virtual bool Interactive { get { return false; } }
        public virtual bool TracksMouse { get { return false; } }
        /// <summary>True when pressing and moving drags it (see DragStart/DragMove/DragEnd); a drag never clicks.</summary>
        public virtual bool CanDrag { get { return false; } }
        public virtual void DragStart(Canvas c, Point p) { }
        public virtual void DragMove(Canvas c, Point p) { }
        public virtual void DragEnd(Canvas c) { }

        /// <summary>Preferred size in device pixels.</summary>
        public virtual Size Measure(Canvas c) { return Bounds.Size; }
        public abstract void Paint(Canvas c, Graphics g);
        public virtual void Click(Canvas c, Point p) { }
        public virtual bool Wheel(Canvas c, int dir) { return false; }
        public virtual bool Key(Canvas c, Keys k) { return false; }
        public virtual void Leave(Canvas c) { }

        protected bool Hot(Canvas c) { return c.Hover == this && Enabled; }
        protected bool Down(Canvas c) { return c.Pressed == this && c.Hover == this; }
    }

    public sealed class TextWidget : Widget
    {
        public Func<string> Text;
        public string Family = Fonts.Text;
        public float Size = 14;
        public Func<Palette, Color> Fore = p => p.Text;
        public TextFormatFlags Align = TextFormatFlags.Left;
        public bool Wrap;

        public override Size Measure(Canvas c) { return c.Measure(Text(), c.GetFont(Family, Size)); }

        public override void Paint(Canvas c, Graphics g)
        {
            var f = c.GetFont(Family, Size);
            if (Wrap) c.Wrapped(g, Text(), f, Bounds, Fore(c.P));
            else c.DrawText(g, Text(), f, Bounds, Fore(c.P), Align);
        }
    }

    public enum ButtonKind { Standard, Accent, Subtle, Chip }

    public sealed class ButtonWidget : Widget
    {
        public Func<string> Text = () => "";
        public Func<char> Glyph = () => '\0';
        public ButtonKind Kind = ButtonKind.Standard;
        public Func<bool> Selected;
        public Action OnClick;
        public float Radius = 6;     // logical; -1 = fully round
        public float FontSize = 14;
        public float GlyphSize = 16;
        public Func<Palette, Color> TextColor;
        public string Family = Fonts.Text;
        public int MinWidth = 0;     // logical

        public override bool Interactive { get { return true; } }

        public override Size Measure(Canvas c)
        {
            string t = Text();
            int w = string.IsNullOrEmpty(t) ? 0 : c.Measure(t, c.GetFont(Family, FontSize)).Width;
            if (Glyph() != '\0') w += c.Px(GlyphSize) + (w > 0 ? c.Px(8) : 0);
            return new Size(Math.Max(c.Px(MinWidth), w + c.Px(24)), c.Px(32));
        }

        public override void Paint(Canvas c, Graphics g)
        {
            var p = c.P;
            bool hot = Hot(c), down = Down(c), en = Enabled;
            bool sel = Selected != null && Selected();
            Color fill, border = Color.Transparent, fg = p.Text;
            switch (Kind)
            {
                case ButtonKind.Accent:
                    fill = !en ? p.Control : down ? Gfx.Mix(p.Accent, p.Bg, 0.2f) : hot ? p.AccentHover : p.Accent;
                    fg = en ? p.OnAccent : p.Faint;
                    break;
                case ButtonKind.Subtle:
                    fill = down ? Gfx.A(p.Text, 0x0A) : hot ? Gfx.A(p.Text, 0x10) : Color.Transparent;
                    break;
                default:
                    if (sel)
                    {
                        fill = hot ? p.AccentHover : p.Accent;
                        fg = p.OnAccent;
                    }
                    else
                    {
                        fill = down ? p.ControlPressed : hot ? p.ControlHover : p.Control;
                        border = p.ControlBorder;
                    }
                    break;
            }
            if (!en && Kind != ButtonKind.Accent) fg = p.Faint;
            if (TextColor != null && en && !sel && Kind != ButtonKind.Accent) fg = TextColor(p);

            float radius = Radius < 0 ? Bounds.Height / 2f : c.Px(Radius);
            var r = new RectangleF(Bounds.X + 0.5f, Bounds.Y + 0.5f, Bounds.Width - 1, Bounds.Height - 1);
            Gfx.FillRound(g, r, radius, fill);
            Gfx.StrokeRound(g, r, radius, border, 1f);

            string t = Text();
            char gl = Glyph();
            var font = c.GetFont(Family, FontSize);
            int tw = string.IsNullOrEmpty(t) ? 0 : c.Measure(t, font).Width;
            int gw = gl == '\0' ? 0 : c.Px(GlyphSize);
            int gap = gw > 0 && tw > 0 ? c.Px(8) : 0;
            int x = Bounds.X + (Bounds.Width - (tw + gw + gap)) / 2;
            if (gw > 0) c.DrawGlyph(g, gl, new Rectangle(x - c.Px(4), Bounds.Y, gw + c.Px(8), Bounds.Height), fg, GlyphSize); // room so the icon is never cut to "…"
            if (tw > 0) c.DrawText(g, t, font, new Rectangle(x + gw + gap, Bounds.Y, tw + 2, Bounds.Height), fg, TextFormatFlags.Left);
        }

        public override void Click(Canvas c, Point p) { if (OnClick != null) OnClick(); }
    }

    /// <summary>The Windows 11 on/off switch, with "On"/"Off" to its left.</summary>
    public sealed class ToggleWidget : Widget
    {
        public Func<bool> Get;
        public Action<bool> Set;

        public override bool Interactive { get { return true; } }
        public override Size Measure(Canvas c) { return new Size(c.Px(84), c.Px(32)); }

        public override void Paint(Canvas c, Graphics g)
        {
            var p = c.P;
            bool on = Get(), hot = Hot(c), en = Enabled;
            float w = c.Px(40), h = c.Px(20);
            var sw = new RectangleF(Bounds.Right - w - 0.5f, Bounds.Y + (Bounds.Height - h) / 2f, w, h);
            if (on)
            {
                Gfx.FillRound(g, sw, h / 2f, en ? (hot ? p.AccentHover : p.Accent) : p.Faint);
            }
            else
            {
                Gfx.FillRound(g, sw, h / 2f, hot ? Gfx.A(p.Text, 0x10) : Color.Transparent);
                Gfx.StrokeRound(g, sw, h / 2f, en ? p.Muted : p.Faint, 1f);
            }
            float k = c.Px(hot ? 14 : 12);
            float kx = on ? sw.Right - c.Px(4) - k : sw.X + c.Px(4);
            if (hot) kx += on ? c.Px(1) : -c.Px(1);
            Gfx.FillCircle(g, new RectangleF(kx, sw.Y + (h - k) / 2f, k, k), on ? p.OnAccent : (en ? p.Muted : p.Faint));
            c.DrawText(g, on ? "On" : "Off", c.GetFont(Fonts.Text, 14), new Rectangle(Bounds.X, Bounds.Y, (int)(sw.X - Bounds.X) - c.Px(10), Bounds.Height), en ? p.Text : p.Faint, TextFormatFlags.Right);
        }

        public override void Click(Canvas c, Point pt) { Set(!Get()); }
    }

    /// <summary>A row of mutually exclusive choices.</summary>
    public sealed class SegmentedWidget : Widget
    {
        public string[] Options;
        public Func<int> Get;
        public Action<int> Set;
        public float FontSize = 13;

        public override bool Interactive { get { return true; } }
        public override bool TracksMouse { get { return true; } }

        private int[] Widths(Canvas c)
        {
            var f = c.GetFont(Fonts.Text, FontSize);
            var w = new int[Options.Length];
            for (int i = 0; i < w.Length; i++) w[i] = Math.Max(c.Px(44), c.Measure(Options[i], f).Width + c.Px(22));
            return w;
        }

        public override Size Measure(Canvas c)
        {
            int sum = c.Px(4);
            foreach (int w in Widths(c)) sum += w;
            return new Size(sum, c.Px(32));
        }

        private int IndexAt(Canvas c, Point pt)
        {
            var w = Widths(c);
            int total = 0;
            foreach (int x in w) total += x;
            float k = (Bounds.Width - c.Px(4)) / (float)total;
            float pos = Bounds.X + c.Px(2);
            for (int i = 0; i < w.Length; i++)
            {
                float next = pos + w[i] * k;
                if (pt.X < next) return i;
                pos = next;
            }
            return w.Length - 1;
        }

        public override void Paint(Canvas c, Graphics g)
        {
            var p = c.P;
            var outer = new RectangleF(Bounds.X + 0.5f, Bounds.Y + 0.5f, Bounds.Width - 1, Bounds.Height - 1);
            Gfx.FillRound(g, outer, c.Px(6), p.Control);
            Gfx.StrokeRound(g, outer, c.Px(6), p.ControlBorder, 1f);

            var w = Widths(c);
            int total = 0;
            foreach (int x in w) total += x;
            float k = (Bounds.Width - c.Px(4)) / (float)total;
            int sel = Get();
            int hover = Hot(c) ? IndexAt(c, c.Mouse) : -1;
            var font = c.GetFont(Fonts.Text, FontSize);
            float pos = Bounds.X + c.Px(2);
            for (int i = 0; i < w.Length; i++)
            {
                float sw = w[i] * k;
                var seg = new RectangleF(pos + 1, Bounds.Y + c.Px(3), sw - 2, Bounds.Height - c.Px(6));
                Color fg = Enabled ? p.Text : p.Faint;
                if (i == sel)
                {
                    Gfx.FillRound(g, seg, c.Px(4), Enabled ? p.Accent : p.Faint);
                    fg = p.OnAccent;
                }
                else if (i == hover) Gfx.FillRound(g, seg, c.Px(4), Gfx.A(p.Text, 0x10));
                c.DrawText(g, Options[i], font, Rectangle.Round(seg), fg, TextFormatFlags.HorizontalCenter);
                pos += sw;
            }
        }

        public override void Click(Canvas c, Point pt) { Set(IndexAt(c, pt)); }
    }

    /// <summary>[ − ] value [ + ], also driven by the scroll wheel.</summary>
    public sealed class StepperWidget : Widget
    {
        public Func<int> Get;
        public Action<int> Set;
        public int Min = 1, Max = 600;
        public Func<int, int, int> Step = (v, dir) => v + dir;
        public Func<int, string> Format = v => v.ToString();
        public float ValueWidth = 76, ButtonWidth = 32;

        public override bool Interactive { get { return true; } }
        public override bool TracksMouse { get { return true; } }
        public override Size Measure(Canvas c) { return new Size(c.Px(ValueWidth + ButtonWidth * 2), c.Px(32)); }

        private int ZoneAt(Canvas c, Point pt)
        {
            int bw = c.Px(ButtonWidth);
            if (pt.X < Bounds.X + bw) return -1;
            if (pt.X >= Bounds.Right - bw) return 1;
            return 0;
        }

        public override void Paint(Canvas c, Graphics g)
        {
            var p = c.P;
            var outer = new RectangleF(Bounds.X + 0.5f, Bounds.Y + 0.5f, Bounds.Width - 1, Bounds.Height - 1);
            Gfx.FillRound(g, outer, c.Px(6), p.Control);
            Gfx.StrokeRound(g, outer, c.Px(6), p.ControlBorder, 1f);
            int bw = c.Px(ButtonWidth);
            int zone = Hot(c) ? ZoneAt(c, c.Mouse) : 99;
            int v = Get();
            for (int side = -1; side <= 1; side += 2)
            {
                var r = side < 0 ? new Rectangle(Bounds.X, Bounds.Y, bw, Bounds.Height) : new Rectangle(Bounds.Right - bw, Bounds.Y, bw, Bounds.Height);
                bool can = Enabled && (side < 0 ? v > Min : v < Max);
                if (zone == side && can)
                    Gfx.FillRound(g, RectangleF.Inflate(r, -c.Px(3), -c.Px(3)), c.Px(4), Gfx.A(p.Text, c.Pressed == this ? 0x0A : 0x12));
                c.DrawGlyph(g, side < 0 ? Glyph.Remove : Glyph.Add, r, can ? p.Text : p.Faint, 12);
            }
            c.DrawText(g, Format(v), c.GetFont(Fonts.TextSemibold, 14), new Rectangle(Bounds.X + bw, Bounds.Y, Bounds.Width - 2 * bw, Bounds.Height), Enabled ? p.Text : p.Faint, TextFormatFlags.HorizontalCenter);
        }

        private void Change(int dir)
        {
            int v = Get();
            int n = Math.Max(Min, Math.Min(Max, Step(v, dir)));
            if (n != v) Set(n);
        }

        public override void Click(Canvas c, Point pt)
        {
            int z = ZoneAt(c, pt);
            if (z != 0) Change(z);
        }

        public override bool Wheel(Canvas c, int dir) { Change(dir); return true; }
    }

    /// <summary>Colour choices. Colour.Empty draws as the "automatic" swatch (Windows accent / default).</summary>
    public sealed class SwatchesWidget : Widget
    {
        public Color[] Colors;
        public Func<Color> AutoColor;
        public Func<int> Get;
        public Action<int> Set;

        public override bool Interactive { get { return true; } }
        public override bool TracksMouse { get { return true; } }
        public override Size Measure(Canvas c) { return new Size(Colors.Length * c.Px(34), c.Px(34)); }

        private int IndexAt(Canvas c, Point pt) { return Math.Max(0, Math.Min(Colors.Length - 1, (pt.X - Bounds.X) / c.Px(34))); }

        public override void Paint(Canvas c, Graphics g)
        {
            var p = c.P;
            int sel = Get();
            int hover = Hot(c) ? IndexAt(c, c.Mouse) : -1;
            for (int i = 0; i < Colors.Length; i++)
            {
                float d = c.Px(24);
                float x = Bounds.X + i * c.Px(34) + (c.Px(34) - d) / 2f, y = Bounds.Y + (Bounds.Height - d) / 2f;
                var r = new RectangleF(x, y, d, d);
                Color col = Colors[i].IsEmpty ? AutoColor() : Colors[i];
                if (i == hover) r.Inflate(c.Px(1), c.Px(1));
                Gfx.FillCircle(g, r, col);
                if (Colors[i].IsEmpty)
                    c.DrawText(g, "A", c.GetFont(Fonts.TextSemibold, 11), Rectangle.Round(r), Gfx.OnColor(col), TextFormatFlags.HorizontalCenter);
                if (i == sel)
                    using (var pen = new Pen(p.Text, c.Px(2)))
                        g.DrawEllipse(pen, RectangleF.Inflate(r, c.Px(3.5f), c.Px(3.5f)));
            }
        }

        public override void Click(Canvas c, Point pt) { Set(IndexAt(c, pt)); }
    }

    /// <summary>Records a global shortcut: click, then press the keys. Backspace clears; Esc cancels.</summary>
    public sealed class HotkeyWidget : Widget
    {
        public Func<int> Get;
        public Action<int> Set;
        public Action<bool> Capturing;

        public override bool Interactive { get { return true; } }
        public override Size Measure(Canvas c) { return new Size(c.Px(196), c.Px(32)); }

        public override void Paint(Canvas c, Graphics g)
        {
            var p = c.P;
            bool cap = c.KeyTarget == this;
            var r = new RectangleF(Bounds.X + 0.5f, Bounds.Y + 0.5f, Bounds.Width - 1, Bounds.Height - 1);
            Gfx.FillRound(g, r, c.Px(6), cap ? p.Bg : Hot(c) ? p.ControlHover : p.Control);
            Gfx.StrokeRound(g, r, c.Px(6), cap ? p.Accent : p.ControlBorder, cap ? c.Px(2) : 1f);
            int v = Get();
            string t = cap ? "Press a shortcut…" : v == 0 ? "Not set" : Hotkeys.Describe((Keys)v);
            c.DrawText(g, t, c.GetFont(cap || v == 0 ? Fonts.Text : Fonts.TextSemibold, 13), Bounds, cap || v == 0 ? p.Muted : p.Text, TextFormatFlags.HorizontalCenter);
        }

        public override void Click(Canvas c, Point pt)
        {
            if (c.KeyTarget == this) return;
            c.KeyTarget = this;
            if (Capturing != null) Capturing(true);
        }

        public override bool Key(Canvas c, Keys k)
        {
            Keys code = k & Keys.KeyCode;
            Keys mods = k & Keys.Modifiers;
            if (code == Keys.Escape && mods == Keys.None) { Release(c); return true; }
            if ((code == Keys.Back || code == Keys.Delete) && mods == Keys.None) { Set(0); Release(c); return true; }
            if (code == Keys.ControlKey || code == Keys.ShiftKey || code == Keys.Menu || code == Keys.LWin || code == Keys.RWin) return true;
            bool fkey = code >= Keys.F1 && code <= Keys.F24;
            if ((mods & (Keys.Control | Keys.Alt)) == 0 && !fkey) return true; // needs Ctrl or Alt, so normal typing isn't stolen
            Set((int)k);
            Release(c);
            return true;
        }

        private void Release(Canvas c)
        {
            c.KeyTarget = null;
            if (Capturing != null) Capturing(false);
        }

        public override void Leave(Canvas c) { if (Capturing != null) Capturing(false); }
    }

    /// <summary>A settings row: a card with title and description on the left and a control on the right (or below).</summary>
    public sealed class CardWidget : Widget
    {
        public string Title;
        public Func<string> Description;
        public Func<Palette, Color> DescriptionColor;
        public char Icon = '\0';

        public override void Paint(Canvas c, Graphics g)
        {
            var p = c.P;
            var r = new RectangleF(Bounds.X + 0.5f, Bounds.Y + 0.5f, Bounds.Width - 1, Bounds.Height - 1);
            Gfx.FillRound(g, r, c.Px(6), p.Card);
            Gfx.StrokeRound(g, r, c.Px(6), p.CardBorder, 1f);
        }
    }

    public sealed class CustomWidget : Widget
    {
        public Action<Canvas, Graphics, Rectangle> OnPaint;
        public Action<Canvas, Point> OnClick;
        public Func<int, bool> OnWheel;
        public bool IsInteractive;

        public override bool Interactive { get { return IsInteractive; } }
        public override void Paint(Canvas c, Graphics g) { if (OnPaint != null) OnPaint(c, g, Bounds); }
        public override void Click(Canvas c, Point p) { if (OnClick != null) OnClick(c, p); }
        public override bool Wheel(Canvas c, int dir) { return OnWheel != null && OnWheel(dir); }
    }

    public sealed class NavWidget : Widget
    {
        public string Text;
        public char Icon;
        public Func<bool> Selected;
        public Action OnClick;

        public override bool Interactive { get { return true; } }

        public override void Paint(Canvas c, Graphics g)
        {
            var p = c.P;
            bool sel = Selected(), hot = Hot(c);
            var r = new RectangleF(Bounds.X, Bounds.Y + c.Px(2), Bounds.Width, Bounds.Height - c.Px(4));
            if (sel || hot) Gfx.FillRound(g, r, c.Px(5), Gfx.A(p.Text, sel ? 0x0F : 0x0A));
            if (sel)
            {
                float bh = c.Px(16);
                Gfx.FillRound(g, new RectangleF(r.X, r.Y + (r.Height - bh) / 2f, c.Px(3), bh), c.Px(1.5f), p.Accent);
            }
            c.DrawGlyph(g, Icon, new Rectangle(Bounds.X + c.Px(12), Bounds.Y, c.Px(20), Bounds.Height), p.Text, 16);
            c.DrawText(g, Text, c.GetFont(Fonts.Text, 14), new Rectangle(Bounds.X + c.Px(44), Bounds.Y, Bounds.Width - c.Px(48), Bounds.Height), p.Text, TextFormatFlags.Left);
        }

        public override void Click(Canvas c, Point pt) { OnClick(); }
    }

    /// <summary>Lays settings cards out top to bottom.</summary>
    public sealed class CardLayout
    {
        private readonly Canvas _c;
        private readonly int _x, _width;
        public int Y;

        public CardLayout(Canvas c, int x, int y, int width) { _c = c; _x = x; Y = y; _width = width; }

        public void Header(string text)
        {
            Y += _c.Px(14);
            _c.Add(new TextWidget { Text = () => text, Family = Fonts.TextSemibold, Size = 14, Bounds = new Rectangle(_x + _c.Px(2), Y, _width, _c.Px(22)) });
            Y += _c.Px(30);
        }

        public void Space(int logical) { Y += _c.Px(logical); }

        /// <summary>Adds a card. Controls too wide to sit beside the text go underneath it.</summary>
        public CardWidget Row(char icon, string title, Func<string> desc, Widget control)
        {
            int pad = _c.Px(16);
            int textX = _x + pad + (icon != '\0' ? _c.Px(36) : 0);
            var size = control == null ? Size.Empty : control.Measure(_c);
            bool stack = control != null && size.Width > _width * 0.5;
            int textW = stack || control == null ? _width - (textX - _x) - pad : _width - (textX - _x) - pad - size.Width - _c.Px(16);

            var titleFont = _c.GetFont(Fonts.Text, 14);
            var descFont = _c.GetFont(Fonts.Text, 12);
            int titleH = _c.Measure("Ag", titleFont).Height;
            string d0 = desc == null ? null : desc();
            int descH = string.IsNullOrEmpty(d0) ? 0 : Math.Max(_c.WrappedHeight(d0, descFont, textW), _c.Measure("Ag", descFont).Height);
            if (desc != null && descH == 0) descH = _c.Measure("Ag", descFont).Height; // dynamic text may appear later
            int textH = titleH + (descH > 0 ? _c.Px(2) + descH : 0);

            int h = stack ? pad + textH + _c.Px(12) + size.Height + pad : Math.Max(_c.Px(64), Math.Max(textH, size.Height) + 2 * _c.Px(14));
            var card = _c.Add(new CardWidget { Title = title, Description = desc, Icon = icon, Bounds = new Rectangle(_x, Y, _width, h) });

            int textTop = stack ? Y + pad : Y + (h - textH) / 2;
            if (icon != '\0')
            {
                var ic = icon;
                _c.Add(new CustomWidget
                {
                    Bounds = new Rectangle(_x + pad, stack ? Y + pad : Y, _c.Px(20), stack ? titleH : h),
                    OnPaint = (c, g, r) => c.DrawGlyph(g, ic, r, c.P.Text, 16),
                });
            }
            _c.Add(new TextWidget { Text = () => title, Size = 14, Bounds = new Rectangle(textX, textTop, textW, titleH) });
            if (desc != null)
                _c.Add(new TextWidget
                {
                    Text = desc, Size = 12, Wrap = true,
                    Fore = p => card.DescriptionColor != null ? card.DescriptionColor(p) : p.Muted,
                    Bounds = new Rectangle(textX, textTop + titleH + _c.Px(2), textW, Math.Max(descH, h - (textTop - Y) - titleH - _c.Px(4))),
                });

            if (control != null)
            {
                control.Bounds = stack
                    ? new Rectangle(textX, Y + pad + textH + _c.Px(12), Math.Min(size.Width, _width - (textX - _x) - pad), size.Height)
                    : new Rectangle(_x + _width - pad - size.Width, Y + (h - size.Height) / 2, size.Width, size.Height);
                _c.Add(control);
            }
            Y += h + _c.Px(4);
            return card;
        }
    }
}
