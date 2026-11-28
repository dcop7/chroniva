using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace Chroniva
{
    /// <summary>
    /// The quick pop-up above the pill's round button: −/+ amounts, and Pause, Reset and Panel. It never takes focus, so whatever you were
    /// typing in keeps the keyboard, and it closes on its own once the mouse moves away.
    /// </summary>
    public sealed class AdjustPopup : Form
    {
        private readonly App _app;
        private readonly Canvas _c = new Canvas { TakesFocus = false };
        private readonly Timer _showDelay = new Timer { Interval = 450 };   // long enough that just clicking the button doesn't pop it up
        private readonly Timer _watch = new Timer { Interval = 100 };
        private readonly Timer _fade = new Timer { Interval = 15 };
        private int _fadeStep, _finalTop, _rise;
        private Rectangle _anchor;   // the pill's round button on screen
        private int _away;

        public AdjustPopup(App app)
        {
            _app = app;
            Text = App.Name;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            _c.Dock = DockStyle.Fill;
            _c.PaletteSource = () => _app.AppPalette;
            _c.Background = p => _c.Glass ? (p.Dark ? Color.FromArgb(0x30, 20, 20, 20) : Color.FromArgb(0x40, 250, 250, 250))
                                          : p.Dark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(249, 249, 249);
            Controls.Add(_c);
            _showDelay.Tick += delegate
            {
                _showDelay.Stop();
                if (Inflate(_anchor, 2).Contains(Cursor.Position)) Open();
            };
            _watch.Tick += delegate { Watch(); };
            _fade.Tick += delegate
            {
                _fadeStep++;
                double t = Math.Min(1.0, _fadeStep / 8.0), e = 1 - Math.Pow(1 - t, 3);
                if (!_c.Glass) Opacity = t;   // glass only slides: a fading (layered) window gets no Acrylic
                Top = _finalTop + (int)Math.Round(_rise * (1 - e));
                if (t >= 1) { _fade.Stop(); if (!_c.Glass) Opacity = 1; Top = _finalTop; }
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= Native.WS_THICKFRAME;   // Windows 11 rounded corners and shadow
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_NCCALCSIZE && m.WParam != IntPtr.Zero) { m.Result = IntPtr.Zero; return; }
            if (m.Msg == Native.WM_NCHITTEST) { m.Result = (IntPtr)Native.HTCLIENT; return; }
            // Always drawn as "active" (Acrylic only shows on active windows), though it never takes the keyboard;
            // lParam -1: no classic caption painted over the content.
            if (m.Msg == Native.WM_NCACTIVATE) { m.WParam = (IntPtr)1; m.LParam = new IntPtr(-1); base.WndProc(ref m); m.Result = (IntPtr)1; return; }
            if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = (IntPtr)Native.MA_NOACTIVATE; return; }
            if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }

        private static Rectangle Inflate(Rectangle r, int by) { r.Inflate(by, by); return r; }

        /// <summary>The mouse is over the round button: open after a short pause (or at once).</summary>
        public void Hovered(Rectangle anchor, uint dpi, bool now)
        {
            _anchor = anchor;
            _c.S = Math.Max(1f, dpi / 96f);
            if (Visible) { _away = 0; return; }
            if (now) { _showDelay.Stop(); Open(); return; }
            _showDelay.Stop();
            _showDelay.Start();
        }

        /// <summary>Forgets a hover that hasn't opened the pop-up yet (the button was clicked instead).</summary>
        public void CancelPending() { _showDelay.Stop(); }

        public void Refresh2() { if (Visible) _c.Invalidate(); }

        public void Close2()
        {
            _showDelay.Stop();
            _watch.Stop();
            _fade.Stop();
            if (Visible) Hide();
        }

        private void Open()
        {
            var s = _app.Snap;
            if (s.IsStopwatch) return;
            _c.Glass = _app.GlassPanels;   // before Build: glass measures text its own way
            Build();
            var screen = Screen.FromRectangle(_anchor);
            int gap = _c.Px(8);
            int x = _anchor.X + _anchor.Width / 2 - Width / 2;
            x = Math.Max(screen.Bounds.Left + gap, Math.Min(screen.Bounds.Right - Width - gap, x));
            bool below = _anchor.Top < screen.Bounds.Top + screen.Bounds.Height / 2;   // taskbar at the top
            int y = below ? _anchor.Bottom + gap + _c.Px(6) : _anchor.Top - Height - gap - _c.Px(6);
            _finalTop = y;
            _rise = below ? -_c.Px(6) : _c.Px(6);
            _fadeStep = 0;
            Opacity = _c.Glass ? 1 : 0;
            Location = new Point(x, y + _rise);
            Show();
            Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED); // no classic frame on first show
            var p = _app.AppPalette;
            int dark = p.Dark ? 1 : 0;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
            int round = Native.DWMWCP_ROUND;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
            if (Native.BackdropSupported) Native.SetAcrylic(Handle, _c.Glass);
            if (_c.Glass) Native.SendMessage(Handle, Native.WM_NCACTIVATE, (IntPtr)1, new IntPtr(-1));   // look active, stay unfocused
            _away = 0;
            _watch.Start();
            _fade.Start();
        }

        private void Watch()
        {
            var pt = Cursor.Position;
            // Keep it open while the mouse is on the button, on the pop-up, or crossing the gap between them.
            var bridge = Rectangle.Union(_anchor, Bounds);
            bridge.Inflate(-Math.Max(0, (bridge.Width - Math.Max(_anchor.Width, Width)) / 2), 0);
            bool near = Inflate(_anchor, 4).Contains(pt) || Inflate(Bounds, 6).Contains(pt) || bridge.Contains(pt);
            var s = _app.Snap;
            if (s.IsStopwatch) near = false;
            _away = near ? 0 : _away + 1;
            if (_away >= 4) Close2();
        }

        private void Build()
        {
            var c = _c;
            c.Clear();
            var amounts = Settings.CleanSteps(_app.Settings.PopupSteps);
            int n = amounts.Length;
            int pad = c.Px(8), ch = c.Px(34), gap = c.Px(4), mid = c.Px(10);
            int W = Math.Max(c.Px(250), pad * 2 + c.Px(40) * 2 * n + gap * (2 * n - 2) + mid);
            int cw = (W - pad * 2 - gap * (2 * n - 2) - mid) / (2 * n);
            int y = pad;

            // What the buttons will change: time left and when it ends, live.
            c.Add(new CustomWidget
            {
                Bounds = new Rectangle(pad + c.Px(4), y, W - 2 * pad - c.Px(8), c.Px(28)),
                OnPaint = (cv, g, r) =>
                {
                    var p = cv.P;
                    var s = _app.Snap;
                    string big, small, right;
                    if (s.State == TimerState.Finished) { big = "Time's up"; small = ""; right = "add more time"; }
                    else if (s.State == TimerState.Idle) { big = s.ClockText; small = "to start"; right = "set the length"; }
                    else
                    {
                        big = s.ClockText;
                        small = s.State == TimerState.Paused ? "paused" : "left";
                        right = s.State == TimerState.Running ? "ends " + s.EndsAtLocal.ToString("t", CultureInfo.CurrentCulture) : "";
                    }
                    var bf = cv.GetFont(Fonts.DisplaySemibold, 17);
                    int bw = cv.Measure(big, bf).Width;
                    cv.DrawText(g, big, bf, new Rectangle(r.X, r.Y, bw + 2, r.Height), p.Text, TextFormatFlags.Left);
                    cv.DrawText(g, small, cv.GetFont(Fonts.Text, 12), new Rectangle(r.X + bw + cv.Px(6), r.Y + cv.Px(2), cv.Px(80), r.Height), p.Muted, TextFormatFlags.Left);
                    cv.DrawText(g, right, cv.GetFont(Fonts.Text, 12), new Rectangle(r.X, r.Y + cv.Px(2), r.Width, r.Height), p.Muted, TextFormatFlags.Right);
                },
            });
            y += c.Px(28) + c.Px(6);

            // e.g. −10 −5 −1 | +1 +5 +10 (chosen in Settings › Taskbar)
            var steps = new int[2 * n];
            for (int i = 0; i < n; i++) { steps[i] = -amounts[n - 1 - i]; steps[n + i] = amounts[i]; }
            int x = pad;
            for (int i = 0; i < steps.Length; i++)
            {
                if (i == n) x += mid - gap;
                c.Add(new StepChip(_app, steps[i]) { Bounds = new Rectangle(x, y, cw, ch) });
                x += cw + gap;
            }
            y += ch + c.Px(8);
            if (!_app.Settings.PopupActions)
            {
                ClientSize = new Size(W, y);
                c.ContentHeight = y;
                c.Invalidate();
                return;
            }

            c.Add(new CustomWidget
            {
                Bounds = new Rectangle(pad, y, W - 2 * pad, 1),
                OnPaint = (cv, g, r) => { using (var b = new SolidBrush(cv.P.Divider)) g.FillRectangle(b, r); },
            });
            y += c.Px(6);

            // Pause/Resume · Reset · Panel
            int aw = (W - 2 * pad - 2 * gap) / 3, ah = c.Px(30);
            c.Add(new ButtonWidget
            {
                Kind = ButtonKind.Subtle, FontSize = 12, GlyphSize = 13, Radius = 5,
                Glyph = () => _app.Snap.State == TimerState.Running ? Glyph.Pause : Glyph.Play,
                Text = () => App.PrimaryLabel(_app.Snap, _app.Engine),   // Pause, Resume, Start, Again, or Focus/Break in Pomodoro
                Bounds = new Rectangle(pad, y, aw, ah),
                OnClick = () => _app.Act(_app.Engine.Primary),
            });
            c.Add(new ButtonWidget
            {
                Kind = ButtonKind.Subtle, FontSize = 12, GlyphSize = 13, Radius = 5,
                Glyph = () => Glyph.Reset, Text = () => "Reset",
                Bounds = new Rectangle(pad + aw + gap, y, aw, ah),
                EnabledIf = () => _app.Snap.State != TimerState.Idle,
                OnClick = () => { Close2(); _app.Act(_app.Engine.Reset); },
            });
            c.Add(new ButtonWidget
            {
                Kind = ButtonKind.Subtle, FontSize = 12, GlyphSize = 13, Radius = 5,
                Glyph = () => Glyph.Panel, Text = () => "Panel",
                Bounds = new Rectangle(pad + 2 * (aw + gap), y, aw, ah),
                OnClick = () => { Close2(); _app.OpenFlyout(); },
            });
            y += ah + pad;

            ClientSize = new Size(W, y);
            c.ContentHeight = y;
            c.Invalidate();
        }

        /// <summary>The pop-up as an image, drawn off screen at <paramref name="scale"/> (README screenshots).</summary>
        internal Bitmap RenderForScreenshot(float scale)
        {
            _c.S = scale;
            _c.Glass = false;
            Build();
            _c.Size = ClientSize;
            var bmp = new Bitmap(ClientSize.Width, ClientSize.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) _c.RenderTo(g);
            return bmp;
        }

        /// <summary>One "−5" / "+5" chip: plus chips are tinted with the accent colour.</summary>
        private sealed class StepChip : Widget
        {
            private readonly App _app;
            private readonly int _minutes;

            public StepChip(App app, int minutes)
            {
                _app = app;
                _minutes = minutes;
                // Removing time works while it runs or before it starts; after time's up, only adding does.
                EnabledIf = () => minutes > 0 || _app.Snap.State != TimerState.Finished;
            }

            public override bool Interactive { get { return true; } }

            public override void Paint(Canvas c, Graphics g)
            {
                var p = c.P;
                bool hot = Hot(c), down = Down(c), en = Enabled, plus = _minutes > 0;
                Color fill = plus ? Gfx.A(p.Accent, down ? 0x40 : hot ? 0x5C : 0x30) : Gfx.A(p.Text, down ? 0x0A : hot ? 0x1C : 0x0C);
                if (!en) fill = Gfx.A(p.Text, 0x06);
                Color fg = !en ? p.Faint : plus ? (p.Dark ? Gfx.Mix(p.Accent, Color.White, 0.35f) : Gfx.Mix(p.Accent, Color.Black, 0.25f)) : p.Text;
                var r = new RectangleF(Bounds.X + 0.5f, Bounds.Y + 0.5f, Bounds.Width - 1, Bounds.Height - 1);
                Gfx.FillRound(g, r, c.Px(6), fill);
                string t = (plus ? "+" : "−") + Math.Abs(_minutes);
                c.DrawText(g, t, c.GetFont(Fonts.TextSemibold, 13), Bounds, fg, TextFormatFlags.HorizontalCenter);
            }

            public override void Click(Canvas c, Point pt)
            {
                int m = _minutes;
                if (_app.Snap.State == TimerState.Idle) _app.Act(() => _app.Engine.AdjustIdle(m));   // changes the length, doesn't start
                else if (m > 0) _app.Act(() => _app.Engine.Add(m));
                else _app.Act(() => _app.Engine.Adjust(m));
            }
        }
    }
}
