using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace Chroniva
{
    /// <summary>
    /// The panel that opens above the pill: mode tabs, a big ring that is also the time picker (drag it like a
    /// kitchen timer, scroll it, or just type), the main controls and quick starts. It behaves like a Windows
    /// flyout: it closes when you click elsewhere or press Esc. Optionally on Windows 11's Acrylic glass.
    /// </summary>
    public sealed class Flyout : Form
    {
        private readonly App _app;
        private readonly Canvas _c = new Canvas();
        private readonly Timer _anim = new Timer { Interval = 15 };
        private int _animStep, _finalTop;
        private readonly TextAnimator _ringText = new TextAnimator();
        private readonly Timer _frames = new Timer { Interval = 16 };
        private Rectangle _ringBounds;
        private RingWidget _ring;
        private bool _glass;
        public DateTime HiddenAt = DateTime.MinValue;

        // Typing a length or an end time ("130", "1:30", "1h30"), and when the last key came.
        private string _typed = "";
        private int _typedAt;

        // Dragging the ring.
        private bool _dragging;
        private double _dragTotal, _dragLast;

        public Flyout(App app)
        {
            _app = app;
            Text = App.Name;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            _c.Dock = DockStyle.Fill;
            _c.PaletteSource = () => _app.AppPalette;
            _c.Background = Surface;
            Controls.Add(_c);
            _anim.Tick += delegate { Animate(); };
            _frames.Tick += delegate
            {
                if (!_ringText.Busy || !Visible) _frames.Stop();
                _c.Invalidate(new Rectangle(_ringBounds.X, _ringBounds.Y - _c.ScrollY, _ringBounds.Width, _ringBounds.Height));
            };
            _watch.Tick += delegate { WatchFocus(); };
        }

        /// <summary>The panel's background: solid, or a light tint over the Acrylic glass (for contrast).</summary>
        private Color Surface(Palette p)
        {
            if (_glass) return p.Dark ? Color.FromArgb(0x30, 20, 20, 20) : Color.FromArgb(0x40, 250, 250, 250);
            return p.Dark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(249, 249, 249);
        }

        // Opened from a shortcut or a link, Windows may not let the panel take focus, so it would never get a
        // Deactivate. Watch the foreground window instead: once the user works somewhere else, close.
        private readonly Timer _watch = new Timer { Interval = 250 };
        private IntPtr _fgAtOpen;
        private bool _hadFocus;

        private void WatchFocus()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == Handle) { _hadFocus = true; return; }
            if (_hadFocus || fg != _fgAtOpen) HideFlyout();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // A resizable frame (hidden below) gets Windows 11's rounded corners and shadow for free.
                cp.Style |= Native.WS_THICKFRAME;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_NCCALCSIZE && m.WParam != IntPtr.Zero) { m.Result = IntPtr.Zero; return; } // no visible frame
            if (m.Msg == Native.WM_NCHITTEST) { m.Result = (IntPtr)Native.HTCLIENT; return; }                     // and no resizing
            // Focus moved: let Windows record active/inactive (Acrylic only shows while active), but with
            // lParam -1 it doesn't paint a classic caption over the panel.
            if (m.Msg == Native.WM_NCACTIVATE) { m.LParam = new IntPtr(-1); base.WndProc(ref m); return; }
            if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }                                  // we lay out per monitor ourselves
            base.WndProc(ref m);
        }

        private void ApplyFrame()
        {
            var p = _app.AppPalette;
            int dark = p.Dark ? 1 : 0;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
            int round = Native.DWMWCP_ROUND;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
            Color b = p.Dark ? Color.FromArgb(70, 70, 70) : Color.FromArgb(210, 210, 210);
            int colorref = b.R | (b.G << 8) | (b.B << 16);
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_BORDER_COLOR, ref colorref, 4);
            if (Native.BackdropSupported) Native.SetAcrylic(Handle, _glass);
            _c.Glass = _glass;
        }

        public void Refresh2() { if (Visible) _c.Invalidate(); }

        public void Rebuild()
        {
            if (!Visible) return;
            if (_glass != _app.GlassPanels) { _glass = _app.GlassPanels; ApplyFrame(); }
            int bottom = _finalTop + Height;
            BuildFitted();
            if (!_taskbarOnTop) { _finalTop = bottom - Height; if (!_anim.Enabled) Top = _finalTop; }
        }

        private bool _taskbarOnTop;
        private int _maxHeight = int.MaxValue;   // the screen's free height, minus the gaps
        private int _ringShrink;                 // device pixels taken off the ring on short screens

        /// <summary>
        /// Builds the panel no taller than the screen: a short screen first gets a smaller ring; if that's not
        /// enough, the panel stops at the screen's height and the rest scrolls.
        /// </summary>
        private void BuildFitted()
        {
            _ringShrink = 0;
            Build();
            int over = ClientSize.Height - _maxHeight;
            if (over <= 0) return;
            _ringShrink = Math.Min(over, _c.Px(40));
            Build();
            if (ClientSize.Height > _maxHeight) ClientSize = new Size(ClientSize.Width, _maxHeight);
        }

        /// <summary>Opens above <paramref name="anchor"/> (the pill), on the taskbar's monitor.</summary>
        public void ShowAt(Rectangle anchor, Rectangle taskbar, uint dpi)
        {
            _c.S = Math.Max(1f, dpi / 96f);
            _typed = "";
            _glass = _app.GlassPanels;
            _c.Glass = _glass;   // before building: glass measures text its own way
            var screen = Screen.FromRectangle(anchor.IsEmpty ? taskbar : anchor);
            var wa = screen.WorkingArea;
            int gap = _c.Px(12);
            _maxHeight = wa.Height - 2 * gap;
            BuildFitted();
            int x = anchor.IsEmpty ? wa.Right - Width - gap : anchor.X + anchor.Width / 2 - Width / 2;
            x = Math.Max(wa.Left + gap, Math.Min(wa.Right - Width - gap, x));
            bool taskbarOnTop = !taskbar.IsEmpty && taskbar.Top <= screen.Bounds.Top + 2;
            int y = taskbarOnTop ? wa.Top + gap : wa.Bottom - Height - gap;
            _taskbarOnTop = taskbarOnTop;

            _finalTop = y;
            _animStep = 0;
            // Glass slides in without fading: fading makes the window layered, and layered windows get no Acrylic.
            Opacity = _glass ? 1 : 0;
            Location = new Point(x, y + (taskbarOnTop ? -_c.Px(18) : _c.Px(18)));
            Show();
            Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED); // no classic frame on first show
            ApplyFrame();
            Activate();
            Native.SetForegroundWindow(Handle);
            _c.Focus();
            _anim.Start();
            _hadFocus = GetForegroundWindow() == Handle;
            _fgAtOpen = GetForegroundWindow();
            _watch.Start();
        }

        private void Animate()
        {
            _animStep++;
            double t = Math.Min(1.0, _animStep / 9.0);
            double ease = 1 - Math.Pow(1 - t, 3);
            int start = _finalTop + (Top < _finalTop ? -_c.Px(18) : _c.Px(18));
            Top = (int)Math.Round(start + (_finalTop - start) * ease);
            if (!_glass) Opacity = Math.Min(1.0, t * 1.4);
            if (t >= 1) { _anim.Stop(); Top = _finalTop; if (!_glass) Opacity = 1; }
        }

        public void HideFlyout()
        {
            if (!Visible) return;
            _anim.Stop();
            _watch.Stop();
            Hide();
            HiddenAt = DateTime.UtcNow;
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            HideFlyout();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideFlyout(); return; }
            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------------ setting the time

        /// <summary>Timer mode with "Until a time" chosen: the ring is a clock face and sets the end time.</summary>
        private bool Until { get { return _app.Snap.Mode == TimerMode.Timer && _app.Settings.PickerUntil; } }

        /// <summary>Nothing is counting, so the ring and the keyboard set the time.</summary>
        private bool Settable
        {
            get
            {
                var s = _app.Snap;
                return s.Mode != TimerMode.Stopwatch && (s.State == TimerState.Idle || s.State == TimerState.Finished);
            }
        }

        /// <summary>"Time's up" is cleared before a new time is set.</summary>
        private void EnsureIdle()
        {
            if (_app.Snap.State == TimerState.Finished) _app.Act(_app.Engine.Reset);
        }

        /// <summary>Start (the end time chosen, or the length on the ring), pause, resume or go again.</summary>
        private void StartOrToggle()
        {
            _typed = "";
            if (Until && _app.Snap.State == TimerState.Idle) { int m = _app.UntilMinute; _app.Act(() => _app.Engine.StartUntil(m)); }
            else _app.Act(_app.Engine.Primary);
        }

        private void RingClick()
        {
            if (_app.Snap.State == TimerState.Finished) { _app.Act(_app.Engine.Reset); return; }
            StartOrToggle();
        }

        /// <summary>Scrolling the ring: one minute at a time before starting; while running, ±1 minute.</summary>
        private bool RingWheel(int dir)
        {
            var s = _app.Snap;
            if (s.Mode != TimerMode.Stopwatch && s.State == TimerState.Idle)
            {
                _typed = "";
                if (Until) _app.UntilMinute = ((_app.UntilMinute + dir) % 1440 + 1440) % 1440;
                else _app.Engine.SetIdleMinutes(s.TotalMinutes + dir);
                return true;
            }
            _app.Wheel(dir);
            return true;
        }

        /// <summary>The pointer's angle on the ring, from 12 o'clock clockwise, as 0..<paramref name="perTurn"/>.</summary>
        private double AngleMinutes(Point p, int perTurn, out bool nearCentre)
        {
            var r = _ringBounds;
            double dx = p.X - (r.X + r.Width / 2.0), dy = p.Y - (r.Y + r.Height / 2.0);
            nearCentre = dx * dx + dy * dy < Math.Pow(r.Width * 0.12, 2);   // the angle is meaningless there
            double a = Math.Atan2(dx, -dy);
            if (a < 0) a += 2 * Math.PI;
            return a / (2 * Math.PI) * perTurn;
        }

        private void BeginDrag(Point p)
        {
            _typed = "";
            EnsureIdle();
            _dragging = true;
            bool centre;
            double m = AngleMinutes(p, 60, out centre);
            // Like a dial: the value jumps to where you grabbed (keeping whole hours), then follows round and round.
            int cur = _app.Snap.TotalMinutes;
            _dragTotal = Math.Max(0, (cur - 1) / 60) * 60 + m;
            _dragLast = m;
            DragTo(p);
        }

        private void DragTo(Point p)
        {
            bool centre;
            if (Until)
            {
                // A clock face: point at the end time. It's the next time the clock reads that, within 12 hours.
                double m12 = AngleMinutes(p, 720, out centre);
                if (centre) return;
                int snapped = (int)Math.Round(m12 / 5) * 5 % 720;
                int now = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
                int best = snapped, bestDiff = int.MaxValue;
                foreach (int cand in new[] { snapped, snapped + 720 })
                {
                    int diff = ((cand - now) % 1440 + 1440) % 1440;
                    if (diff == 0) diff = 1440;
                    if (diff < bestDiff) { bestDiff = diff; best = cand; }
                }
                _app.UntilMinute = best % 1440;
                return;
            }
            double m = AngleMinutes(p, 60, out centre);
            if (centre) return;
            double d = m - _dragLast;
            if (d > 30) d -= 60; else if (d < -30) d += 60;   // crossed 12 o'clock: next or previous hour
            _dragLast = m;
            _dragTotal = Math.Max(0, Math.Min(600, _dragTotal + d));
            int v = Math.Max(5, (int)Math.Round(_dragTotal / 5) * 5);   // 5-minute steps; scroll for single minutes
            _app.Engine.SetIdleMinutes(v);
        }

        // ---- typing

        /// <summary>A digit or a separator (":" "." "," "h") typed for the time; '\0' for other keys.</summary>
        private static char TypedChar(KeyEventArgs e)
        {
            if ((e.Modifiers & (Keys.Control | Keys.Alt)) != 0) return '\0';
            var k = e.KeyCode;
            if (k >= Keys.D0 && k <= Keys.D9 && (e.Modifiers & Keys.Shift) == 0) return (char)('0' + (k - Keys.D0));
            if (k >= Keys.NumPad0 && k <= Keys.NumPad9) return (char)('0' + (k - Keys.NumPad0));
            if (k == Keys.OemPeriod || k == Keys.Oemcomma || k == Keys.Decimal || k == Keys.OemSemicolon || k == Keys.H) return ':';
            return '\0';
        }

        private void Type(char ch)
        {
            string t = _typed;
            if (unchecked(Environment.TickCount - _typedAt) > 6000) t = "";   // a fresh start after a pause
            int colon = t.IndexOf(':');
            if (ch == ':')
            {
                if (colon >= 0) return;
                t = (t.Length == 0 ? "0" : t) + ":";
            }
            else
            {
                if (colon >= 0 ? t.Length - colon - 1 >= 2 : t.Length >= 4) return;
                t += ch;
            }
            SetTyped(t);
        }

        private void SetTyped(string t)
        {
            _typed = t;
            _typedAt = Environment.TickCount;
            bool ok;
            int v = ParseTyped(t, out ok);
            if (!ok) return;
            EnsureIdle();
            if (Until) _app.UntilMinute = v;
            else _app.Engine.SetIdleMinutes(v);
        }

        /// <summary>
        /// Minutes for what was typed. A length: "45" or "130" are minutes, "1:30" or "0130" hours and minutes
        /// (up to 10 hours). An end time: "9", "930", "0930" or "9:30".
        /// </summary>
        private int ParseTyped(string t, out bool ok)
        {
            ok = false;
            if (string.IsNullOrEmpty(t)) return 0;
            int h, m, colon = t.IndexOf(':');
            if (colon >= 0)
            {
                string hs = t.Substring(0, colon), ms = t.Substring(colon + 1);
                h = hs.Length == 0 ? 0 : int.Parse(hs, CultureInfo.InvariantCulture);
                m = ms.Length == 0 ? 0 : int.Parse(ms, CultureInfo.InvariantCulture);
            }
            else
            {
                int n = int.Parse(t, CultureInfo.InvariantCulture);
                if (Until) { if (t.Length <= 2) { h = n; m = 0; } else { h = n / 100; m = n % 100; } }
                else if (t.Length <= 3) { if (n < 1 || n > 600) return 0; ok = true; return n; }
                else { h = n / 100; m = n % 100; }
            }
            if (m > 59) return 0;
            if (Until) { if (h > 23) return 0; }
            else if (h * 60 + m < 1 || h * 60 + m > 600) return 0;
            ok = true;
            return h * 60 + m;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            char ch = Settable ? TypedChar(e) : '\0';
            if (ch != '\0') { Type(ch); _c.Invalidate(); e.Handled = e.SuppressKeyPress = true; return; }
            if (_typed.Length > 0)
            {
                if (e.KeyCode == Keys.Back) { SetTyped(_typed.Substring(0, _typed.Length - 1)); _c.Invalidate(); e.Handled = e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.Escape) { _typed = ""; _c.Invalidate(); e.Handled = true; return; }
            }
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { StartOrToggle(); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Escape) HideFlyout();
            else if (e.KeyCode == Keys.R && e.Modifiers == Keys.None) _app.Act(_app.Engine.Reset);
        }

        // ------------------------------------------------------------------ layout

        private void Build()
        {
            var c = _c;
            c.Clear();
            var s = _app.Settings;
            var mode = _app.Snap.Mode;
            int W = c.Px(360), pad = c.Px(20), y = c.Px(14);
            Func<bool> idleOrDone = () => _app.Snap.State == TimerState.Idle || _app.Snap.State == TimerState.Finished;
            if (_app.UntilMinute < 0) _app.UntilMinute = App.SuggestedUntil();

            c.Add(new CustomWidget
            {
                Bounds = new Rectangle(pad, y, c.Px(220), c.Px(32)),
                OnPaint = (cv, g, r) =>
                {
                    float d = cv.Px(20);
                    g.DrawImage(HeaderIcon((int)Math.Round(d)), r.X, r.Y + (r.Height - d) / 2f, d, d);
                    cv.DrawText(g, App.Name, cv.GetFont(Fonts.TextSemibold, 14), new Rectangle(r.X + (int)d + cv.Px(10), r.Y, r.Width, r.Height), cv.P.Text, TextFormatFlags.Left);
                },
            });
            c.Add(new ButtonWidget
            {
                Kind = ButtonKind.Subtle, Glyph = () => Glyph.Settings, GlyphSize = 15,
                Bounds = new Rectangle(W - pad - c.Px(32) + c.Px(6), y, c.Px(32), c.Px(32)),
                OnClick = () => { HideFlyout(); _app.OpenSettings(); },
            });
            y += c.Px(42);

            // Mode: Timer · Pomodoro · Stopwatch
            c.Add(new SegmentedWidget
            {
                Options = new[] { "Timer", "Pomodoro", "Stopwatch" },
                Get = () => (int)_app.Snap.Mode,
                Set = i => _app.SetMode((TimerMode)i),
                EnabledIf = idleOrDone,
                FontSize = 13,
                Bounds = new Rectangle(pad, y, W - 2 * pad, c.Px(34)),
            });
            y += c.Px(34) + c.Px(8);

            // Under the modes: Pomodoro's phases, or how a Timer's ring sets the time.
            var sub = new Rectangle(pad + c.Px(30), y, W - 2 * pad - c.Px(60), c.Px(28));
            if (mode == TimerMode.Pomodoro)
                c.Add(new SegmentedWidget
                {
                    Options = new[] { "Focus", "Short break", "Long break" },
                    Get = () => (int)_app.Snap.Phase,
                    Set = i => _app.Act(() => _app.Engine.SelectPhase((Phase)i)),
                    EnabledIf = idleOrDone, FontSize = 12, Bounds = sub,
                });
            else if (mode == TimerMode.Timer)
                c.Add(new SegmentedWidget
                {
                    Options = new[] { "For how long", "Until a time" },
                    Get = () => _app.Settings.PickerUntil ? 1 : 0,
                    Set = i => { _app.Settings.PickerUntil = i == 1; _app.Settings.Save(); _typed = ""; _c.Invalidate(); },
                    EnabledIf = idleOrDone, FontSize = 12, Bounds = sub,
                });
            if (mode != TimerMode.Stopwatch) y += c.Px(28) + c.Px(6);
            y += c.Px(8);

            int d0 = c.Px(196) - _ringShrink;
            _ringBounds = new Rectangle((W - d0) / 2, y, d0, d0);
            _ring = c.Add(new RingWidget(this) { Bounds = _ringBounds });
            y += d0 + c.Px(18);

            // Reset · −N · Start/Pause · +N · Skip (Pomodoro)
            int bh = c.Px(40), gap = c.Px(10), pw = c.Px(136), aw = c.Px(48);
            bool countdown = mode != TimerMode.Stopwatch, pomodoro = mode == TimerMode.Pomodoro;
            int total = bh + gap + pw + (countdown ? 2 * (gap + aw) : 0) + (pomodoro ? gap + bh : 0);
            int x = (W - total) / 2;
            Func<bool> running = () => _app.Snap.State == TimerState.Running || _app.Snap.State == TimerState.Paused;
            c.Add(new ButtonWidget
            {
                Glyph = () => Glyph.Reset, Radius = -1, GlyphSize = 15,
                EnabledIf = () => _app.Snap.State != TimerState.Idle,
                Bounds = new Rectangle(x, y, bh, bh),
                OnClick = () => _app.Act(_app.Engine.Reset),
            });
            x += bh + gap;
            if (countdown)
            {
                c.Add(new ButtonWidget
                {
                    Text = () => "−" + _app.Settings.AddMinutes, Radius = -1, FontSize = 14, Family = Fonts.TextSemibold,
                    EnabledIf = running,
                    Bounds = new Rectangle(x, y, aw, bh),
                    OnClick = () => _app.Act(() => _app.Engine.Adjust(-_app.Settings.AddMinutes)),
                });
                x += aw + gap;
            }
            c.Add(new ButtonWidget
            {
                Kind = ButtonKind.Accent, Radius = -1, FontSize = 15, Family = Fonts.TextSemibold,
                Text = () => App.PrimaryLabel(_app.Snap, _app.Engine),
                Glyph = () => _app.Snap.State == TimerState.Running ? Glyph.Pause : Glyph.Play,
                Bounds = new Rectangle(x, y, pw, bh),
                OnClick = StartOrToggle,
            });
            x += pw + gap;
            if (countdown)
            {
                c.Add(new ButtonWidget
                {
                    Text = () => "+" + _app.Settings.AddMinutes, Radius = -1, FontSize = 14, Family = Fonts.TextSemibold,
                    Bounds = new Rectangle(x, y, aw, bh),
                    OnClick = () => _app.Act(() => _app.Engine.Add(_app.Settings.AddMinutes)),
                });
                x += aw + gap;
            }
            if (pomodoro)
                c.Add(new ButtonWidget
                {
                    Glyph = () => Glyph.Next, Radius = -1, GlyphSize = 15,
                    Bounds = new Rectangle(x, y, bh, bh),
                    OnClick = () => _app.Act(_app.Engine.Skip),
                });
            y += bh + c.Px(22);

            if (countdown)
            {
                Divider(y, W);
                y += c.Px(16);
                c.Add(new TextWidget { Text = () => pomodoro ? "Focus for (minutes)" : "Quick start (minutes)", Size = 12, Fore = p => p.Muted, Bounds = new Rectangle(pad, y, W - 2 * pad, c.Px(18)) });
                y += c.Px(24);
                int chipGap = c.Px(8);
                int chipW = (W - 2 * pad - chipGap * 4) / 5;
                for (int i = 0; i < 5; i++)
                {
                    int idx = i;
                    c.Add(new ButtonWidget
                    {
                        Kind = ButtonKind.Chip, FontSize = 14, Family = Fonts.TextSemibold,
                        Text = () => s.Presets[idx].ToString(CultureInfo.CurrentCulture),
                        Selected = () => _app.Snap.Phase == Phase.Focus && running() && _app.Snap.TotalMinutes == s.Presets[idx],
                        Bounds = new Rectangle(pad + i * (chipW + chipGap), y, chipW, c.Px(32)),
                        OnClick = () => _app.Act(() => _app.Engine.StartMinutes(s.Presets[idx])),
                    });
                }
                y += c.Px(32) + c.Px(12);

                // How to set any other time, or what was typed.
                c.Add(new TextWidget
                {
                    Text = () => Hint(), Size = 12,
                    Fore = p => HintValid() ? p.Muted : p.Danger,
                    Bounds = new Rectangle(pad, y, W - 2 * pad, c.Px(18)),
                });
                y += c.Px(18);
            }
            y += c.Px(16);

            ClientSize = new Size(W, y);
            c.ContentHeight = y;
            c.Invalidate();
        }

        /// <summary>The panel as an image, drawn off screen at <paramref name="scale"/> (README screenshots).</summary>
        internal Bitmap RenderForScreenshot(float scale)
        {
            _c.S = scale;
            _glass = false;
            _c.Glass = false;
            _maxHeight = int.MaxValue;
            _typed = "";
            BuildFitted();
            _c.Size = ClientSize;
            var bmp = new Bitmap(ClientSize.Width, ClientSize.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) _c.RenderTo(g);
            return bmp;
        }

        private string Hint()
        {
            if (!Settable) return "Scroll the ring to add or take a minute · Space pauses";
            if (_typed.Length > 0)
                return HintValid() ? "Typed " + _typed + " · Enter to start" : "“" + _typed + "” isn't a " + (Until ? "time" : "length (up to 10 hours)");
            return Until ? "Drag the ring to the end time, scroll, or type it (14:30)" : "Drag the ring, scroll, or type a length (45, 130, 1:30)";
        }

        private bool HintValid()
        {
            if (_typed.Length == 0) return true;
            bool ok;
            ParseTyped(_typed, out ok);
            return ok;
        }

        private Bitmap _icon;
        private Bitmap HeaderIcon(int size)
        {
            if (_icon == null || _icon.Width != size) { if (_icon != null) _icon.Dispose(); _icon = Gfx.AppIcon(size, App.Brand); }
            return _icon;
        }

        private void Divider(int y, int W)
        {
            _c.Add(new CustomWidget
            {
                Bounds = new Rectangle(0, y, W, 1),
                OnPaint = (cv, g, r) => { using (var b = new SolidBrush(cv.P.Divider)) g.FillRectangle(b, r); },
            });
        }

        private static string Length(int m)
        {
            if (m < 60) return m + " min";
            return m / 60 + " h" + (m % 60 > 0 ? " " + (m % 60).ToString("00") + " min" : "");
        }

        /// <summary>The big ring: shows the time, and is the picker while nothing runs (drag, scroll, click to start).</summary>
        private sealed class RingWidget : Widget
        {
            private readonly Flyout _f;
            public RingWidget(Flyout f) { _f = f; }

            public override bool Interactive { get { return true; } }
            public override bool TracksMouse { get { return true; } }
            public override bool CanDrag { get { return _f.Settable; } }
            public override void DragStart(Canvas c, Point p) { _f.BeginDrag(p); }
            public override void DragMove(Canvas c, Point p) { _f.DragTo(p); }
            public override void DragEnd(Canvas c) { _f._dragging = false; }
            public override void Paint(Canvas c, Graphics g) { _f.PaintRing(c, g, Bounds); }
            public override void Click(Canvas c, Point p) { _f.RingClick(); }
            public override bool Wheel(Canvas c, int dir) { return _f.RingWheel(dir); }
        }

        // ------------------------------------------------------------------ painting the ring

        private void PaintRing(Canvas c, Graphics g, Rectangle r)
        {
            var p = c.P;
            var snap = _app.Snap;
            bool idle = snap.State == TimerState.Idle;
            bool dial = idle && snap.Mode != TimerMode.Stopwatch;   // the ring is a picker now
            bool until = dial && Until;
            bool hot = c.Hover == _ring || _dragging;
            float stroke = c.Px(10);
            var ring = new RectangleF(r.X + stroke / 2f + 1, r.Y + stroke / 2f + 1, r.Width - stroke - 2, r.Height - stroke - 2);
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            if (hot && !dial)
                Gfx.FillCircle(g, RectangleF.Inflate(ring, -stroke / 2f, -stroke / 2f), Gfx.A(p.Text, 0x08));

            using (var track = new Pen(p.Track, stroke)) g.DrawEllipse(track, ring);
            Color col = p.PhaseColor(snap);
            var now = DateTime.Now;
            int nowMin = now.Hour * 60 + now.Minute;
            int untilDiff = ((_app.UntilMinute - nowMin) % 1440 + 1440) % 1440;
            if (untilDiff == 0) untilDiff = 1440;

            if (until)
            {
                // A clock face: twelve hour marks, the arc from now to the end time, and a knob on the end time.
                using (var tick = new Pen(Gfx.A(p.Text, 0x55), Math.Max(1f, c.Px(1.5f))))
                    for (int i = 0; i < 12; i++)
                    {
                        double a = i * Math.PI / 6;
                        float r1 = ring.Width / 2f - stroke * 0.95f, r2 = r1 - c.Px(i % 3 == 0 ? 6 : 3);
                        g.DrawLine(tick, cx + (float)Math.Sin(a) * r1, cy - (float)Math.Cos(a) * r1, cx + (float)Math.Sin(a) * r2, cy - (float)Math.Cos(a) * r2);
                    }
                float start = (nowMin % 720) / 720f * 360f - 90f;
                float sweep = Math.Min(359.9f, untilDiff / 720f * 360f);
                using (var arc = new Pen(Gfx.A(col, 0xB0), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(arc, ring, start, sweep);
                Knob(g, ring, start + sweep, stroke, col, hot, p);
            }
            else if (dial)
            {
                int m = snap.TotalMinutes;
                float frac = m % 60 == 0 ? 1f : (m % 60) / 60f;
                using (var arc = new Pen(Gfx.A(col, 0xB0), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(arc, ring, -90, Math.Min(359.9f, 360 * frac));
                Knob(g, ring, -90 + 360 * frac, stroke, col, hot, p);
            }
            else
            {
                double frac = snap.State == TimerState.Finished ? 1.0 : snap.Fraction;
                if (!idle && frac > 0.001)
                    using (var arc = new Pen(col, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawArc(arc, ring, -90, (float)(360 * frac));
            }

            string top = until ? "UNTIL" : snap.PhaseName.ToUpperInvariant();
            if (!until && snap.Mode == TimerMode.Pomodoro && snap.Phase == Phase.Focus) top += "  ·  " + snap.SessionNumber + " OF " + snap.CycleLength;
            c.DrawText(g, top, c.GetFont(Fonts.TextSemibold, 11), new Rectangle(r.X, (int)(cy - c.Px(54)), r.Width, c.Px(18)), idle ? p.Muted : col, TextFormatFlags.HorizontalCenter);

            string time = until ? DateTime.Today.AddMinutes(_app.UntilMinute).ToString("t", CultureInfo.CurrentCulture)
                        : snap.State == TimerState.Finished && !snap.CountingOvertime ? "Done" : snap.ClockText;
            var box = new RectangleF(r.X + c.Px(24), cy - c.Px(34), r.Width - c.Px(48), c.Px(64));
            var oldHint = g.TextRenderingHint;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            var st = _app.Settings;
            // While dragging, the digits follow the pointer directly instead of rolling.
            var anim = _dragging ? DigitAnimation.None : st.Animation;
            _ringText.Draw(g, time, box, _app.TimeFont, c.Px(46), idle && !dial ? p.Muted : p.Text, anim, TextAnimator.Ms(st.AnimationSpeed), _app.DimColon(snap), 0);
            g.TextRenderingHint = oldHint;
            if (_ringText.Busy && !_frames.Enabled) _frames.Start();

            string sub;
            switch (snap.State)
            {
                case TimerState.Running: sub = snap.IsStopwatch ? "Running" : "Ends at " + snap.EndsAtLocal.ToString("t", CultureInfo.CurrentCulture); break;
                case TimerState.Paused: sub = "Paused"; break;
                case TimerState.Finished: sub = snap.CountingOvertime ? "Over time · click to clear" : "Time's up · click to clear"; break;
                default:
                    if (snap.IsStopwatch) sub = "Press Start to count up";
                    else if (until) sub = "in " + Length(untilDiff);
                    else sub = "ends " + now.AddMinutes(snap.TotalMinutes).ToString("t", CultureInfo.CurrentCulture);
                    break;
            }
            c.DrawText(g, sub, c.GetFont(Fonts.Text, 13), new Rectangle(r.X, (int)(cy + c.Px(30)), r.Width, c.Px(20)), p.Muted, TextFormatFlags.HorizontalCenter);
        }

        /// <summary>The round handle at the end of the arc, which you drag.</summary>
        private static void Knob(Graphics g, RectangleF ring, float angleDeg, float stroke, Color col, bool hot, Palette p)
        {
            double a = angleDeg * Math.PI / 180;
            float kx = ring.X + ring.Width / 2f + (float)Math.Cos(a) * ring.Width / 2f;
            float ky = ring.Y + ring.Height / 2f + (float)Math.Sin(a) * ring.Height / 2f;
            float d = stroke * (hot ? 1.9f : 1.6f);
            Gfx.FillCircle(g, new RectangleF(kx - d / 2f, ky - d / 2f, d, d), col);
            float dot = d * 0.36f;
            Gfx.FillCircle(g, new RectangleF(kx - dot / 2f, ky - dot / 2f, dot, dot), Gfx.OnColor(col));
        }
    }
}
