using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Windows.Forms;

namespace Chroniva
{
    /// <summary>Settings, laid out like Windows 11 Settings: navigation on the left, cards on the right.</summary>
    public sealed class SettingsWindow : Form
    {
        private static readonly string[] PageNames = { "Timer", "Taskbar", "Appearance", "Notifications", "Shortcuts", "General" };
        private static readonly char[] PageIcons = { Glyph.Stopwatch, Glyph.Taskbar, Glyph.Palette, Glyph.Bell, Glyph.Keyboard, Glyph.Settings };

        private readonly App _app;
        private readonly Canvas _nav = new Canvas();
        private readonly Canvas _page = new Canvas();
        private int _pageIndex;
        private float _builtScale = -1;
        private int _builtWidth = -1;

        public SettingsWindow(App app)
        {
            _app = app;
            Text = App.Name + " settings";
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            ShowIcon = true;
            try { Icon = Icon.ExtractAssociatedIcon(App.Exe); } catch { }
            Func<Palette> pal = () => _app.AppPalette;
            _nav.PaletteSource = pal;
            _page.PaletteSource = pal;
            _nav.Dock = DockStyle.Left;
            _page.Dock = DockStyle.Fill;
            Controls.Add(_page);
            Controls.Add(_nav);
            // The preview runs: its timer ticks, so animations and the time's-up effect can be seen.
            _previewTick.Tick += delegate
            {
                if (!Visible || WindowState == FormWindowState.Minimized || (_pageIndex != 1 && _pageIndex != 2) || _previewRect.IsEmpty) return;
                _page.Invalidate(new Rectangle(_previewRect.X, _previewRect.Y - _page.ScrollY, _previewRect.Width, _previewRect.Height));
            };
            _previewTick.Start();
        }

        private float _scaleOverride;   // README screenshots: draw at this scale, off screen

        /// <summary>The sidebar and one page as an image, drawn off screen (README screenshots).</summary>
        internal Bitmap RenderForScreenshot(int page, float scale, int widthLogical, int heightLogical, bool bottom)
        {
            _scaleOverride = scale;
            _pageIndex = page;
            int w = (int)Math.Round(widthLogical * scale), h = (int)Math.Round(heightLogical * scale);
            _nav.Dock = DockStyle.None;   // never laid out on screen: placed by hand
            _page.Dock = DockStyle.None;
            BuildNav();
            _nav.Bounds = new Rectangle(0, 0, _nav.Width, h);
            _page.Bounds = new Rectangle(_nav.Width, 0, w - _nav.Width, h);
            BuildPage();
            if (bottom) _page.ScrollY = Math.Max(0, _page.ContentHeight - h);
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                using (var nav = new Bitmap(_nav.Width, h))
                {
                    using (var ng = Graphics.FromImage(nav)) _nav.RenderTo(ng);
                    g.DrawImageUnscaled(nav, 0, 0);
                }
                using (var pg = new Bitmap(_page.Width, h))
                {
                    using (var gg = Graphics.FromImage(pg)) _page.RenderTo(gg);
                    g.DrawImageUnscaled(pg, _nav.Width, 0);
                }
            }
            return bmp;
        }

        private float UiScale
        {
            get
            {
                if (_scaleOverride > 0) return _scaleOverride;
                uint dpi = IsHandleCreated ? Native.GetDpiForWindow(Handle) : 0;
                return (dpi > 0 ? dpi : (uint)DeviceDpi) / 96f;
            }
        }
        private int Px(float v) { return (int)Math.Round(v * UiScale); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyTheme();
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(Px(900), wa.Width - Px(40)), Math.Min(Px(700), wa.Height - Px(80)));
            MinimumSize = SizeFromClientSize(new Size(Px(720), Px(420)));
            Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2);
        }

        public void ApplyTheme()
        {
            if (!IsHandleCreated) return;
            var p = _app.AppPalette;
            BackColor = p.Bg;
            int dark = p.Dark ? 1 : 0;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
            _nav.Invalidate();
            _page.Invalidate();
        }

        public void ShowPage(int index)
        {
            if (index >= 0) _pageIndex = index;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            Native.SetForegroundWindow(Handle);
            Rebuild(true);
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Rebuild(true); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); if (Visible) Rebuild(false); }
        protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); Rebuild(true); }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); _app.SuspendHotkeys(false); return; }
            base.OnFormClosing(e);
        }

        /// <summary>Repaints dynamic text (status lines, preview) without rebuilding.</summary>
        public void Refresh2() { if (Visible) { _page.Invalidate(); _nav.Invalidate(); } }

        private void Rebuild(bool force)
        {
            if (!IsHandleCreated || WindowState == FormWindowState.Minimized) return;
            if (!force && _builtScale == UiScale && _builtWidth == _page.Width) return;
            _builtScale = UiScale;
            _builtWidth = _page.Width;
            BuildNav();
            int scroll = force ? 0 : _page.ScrollY;
            BuildPage();
            _page.ScrollY = scroll;
        }

        // ------------------------------------------------------------------ navigation

        private void BuildNav()
        {
            var c = _nav;
            c.S = UiScale;
            c.Clear();
            c.Width = Px(250);
            c.Background = p => p.Bg;
            int y = Px(18), x = Px(14), w = Px(250) - 2 * x;
            c.Add(new CustomWidget
            {
                Bounds = new Rectangle(x + Px(6), y, w, Px(40)),
                OnPaint = (cv, g, r) =>
                {
                    float d = cv.Px(28);
                    using (var icon = Gfx.AppIcon((int)d, App.Brand)) g.DrawImage(icon, r.X, r.Y + (r.Height - d) / 2f, d, d);
                    cv.DrawText(g, App.Name, cv.GetFont(Fonts.DisplaySemibold, 18), new Rectangle(r.X + (int)d + cv.Px(12), r.Y, r.Width, r.Height), cv.P.Text, TextFormatFlags.Left);
                },
            });
            y += Px(58);
            for (int i = 0; i < PageNames.Length; i++)
            {
                int idx = i;
                c.Add(new NavWidget
                {
                    Text = PageNames[i], Icon = PageIcons[i],
                    Selected = () => _pageIndex == idx,
                    OnClick = () => { _pageIndex = idx; _page.ScrollY = 0; BuildPage(); _nav.Invalidate(); },
                    Bounds = new Rectangle(x, y, w, Px(40)),
                });
                y += Px(42);
            }
            c.ContentHeight = y;
            c.Invalidate();
        }

        // ------------------------------------------------------------------ pages

        private Settings S { get { return _app.Settings; } }
        private void Commit() { S.Commit(); }

        private void BuildPage()
        {
            var c = _page;
            c.S = UiScale;
            c.Clear();
            _previewRect = Rectangle.Empty;
            int pad = Px(32);
            int width = Math.Min(c.Width - pad - Px(24), Px(820));
            c.Add(new TextWidget { Text = () => PageNames[_pageIndex], Family = Fonts.DisplaySemibold, Size = 28, Bounds = new Rectangle(pad, Px(22), width, Px(44)) });
            var L = new CardLayout(c, pad, Px(80), width);
            switch (_pageIndex)
            {
                case 0: TimerPage(L); break;
                case 1: TaskbarPage(L, c, pad, width); break;
                case 2: AppearancePage(L, c, pad, width); break;
                case 3: NotificationsPage(L); break;
                case 4: ShortcutsPage(L); break;
                default: GeneralPage(L); break;
            }
            c.ContentHeight = L.Y + Px(28);
            c.Invalidate();
        }

        private static string Min(int v) { return v + " min"; }

        private StepperWidget Minutes(Func<int> get, Action<int> set, int min, int max)
        {
            return new StepperWidget { Get = get, Set = v => { set(v); Commit(); }, Min = min, Max = max, Step = App.StepMinutes, Format = Min };
        }

        private ToggleWidget Toggle(Func<bool> get, Action<bool> set)
        {
            return new ToggleWidget { Get = get, Set = v => { set(v); Commit(); } };
        }

        private SegmentedWidget Choice(string[] options, Func<int> get, Action<int> set)
        {
            return new SegmentedWidget { Options = options, Get = get, Set = v => { set(v); Commit(); } };
        }

        private void TimerPage(CardLayout L)
        {
            L.Header("Mode");
            L.Row(Glyph.Clock, "How Chroniva counts", () => "Timer: one countdown. Pomodoro: focus sessions with breaks in between. Stopwatch: counts up. You can also switch at the top of the panel.",
                Choice(new[] { "Timer", "Pomodoro", "Stopwatch" }, () => (int)S.Mode, v => S.Mode = (TimerMode)v));

            L.Header("Timer");
            L.Row(Glyph.Stopwatch, "Default length", () => "What the pill shows before you start. Scroll over it to change it, or use the panel's quick starts and time picker.",
                Minutes(() => S.TimerMinutes, v => S.TimerMinutes = v, 1, 600));

            L.Header("Pomodoro");
            L.Row(Glyph.Cycle, "Focus", () => "How long one focus session lasts", Minutes(() => S.FocusMinutes, v => S.FocusMinutes = v, 1, 600));
            L.Row('\0', "Short break", null, Minutes(() => S.ShortBreakMinutes, v => S.ShortBreakMinutes = v, 1, 120));
            L.Row('\0', "Long break", null, Minutes(() => S.LongBreakMinutes, v => S.LongBreakMinutes = v, 1, 180));
            L.Row('\0', "Long break after", () => "Every this many focus sessions, the break is a long one",
                new StepperWidget { Get = () => S.LongBreakEvery, Set = v => { S.LongBreakEvery = v; Commit(); }, Min = 2, Max = 12, Format = v => v + " sessions", ValueWidth = 96 });
            L.Row('\0', "Start breaks automatically", () => "When a focus session ends, the break starts by itself", Toggle(() => S.AutoStartBreaks, v => S.AutoStartBreaks = v));
            L.Row('\0', "Start focus automatically after a break", null, Toggle(() => S.AutoStartFocus, v => S.AutoStartFocus = v));

            L.Header("When time is up");
            L.Row(Glyph.Check, "The pill turns \"Done\"", () => "Click the pill to clear it, or let it clear itself",
                Choice(new[] { "Until I click it", "For a while" }, () => (int)S.DoneDismiss, v => S.DoneDismiss = (DoneBehavior)v));
            L.Row('\0', "Clear \"Done\" after", () => "Used with \"For a while\"",
                new StepperWidget
                {
                    Get = () => S.DoneSeconds, Set = v => { S.DoneSeconds = v; Commit(); }, Min = 3, Max = 600,
                    Step = (v, d) => d > 0 ? (v < 10 ? v + 1 : v < 60 ? (v / 5 + 1) * 5 : (v / 30 + 1) * 30) : (v <= 10 ? v - 1 : v <= 60 ? (v - 1) / 5 * 5 : (v - 1) / 30 * 30),
                    Format = v => v < 60 ? v + " s" : v % 60 == 0 ? v / 60 + " min" : v / 60 + " min " + v % 60 + " s",
                    ValueWidth = 96, EnabledIf = () => S.DoneDismiss == DoneBehavior.AfterTimeout,
                });
            L.Row('\0', "Keep counting", () => "Instead of \"Done\", show how far over you went, as +MM:SS. That time counts toward today.",
                Choice(new[] { "No", "Yes" }, () => (int)S.WhenDone, v => S.WhenDone = (WhenDone)v));

            L.Header("General");
            L.Row('\0', "Pause when I lock my PC", () => "Resumes when you unlock", Toggle(() => S.PauseOnLock, v => S.PauseOnLock = v));
            L.Row('\0', "Keep the timer running when Chroniva restarts", () => "Restores a running or paused timer after a restart or sign-in", Toggle(() => S.RestoreTimer, v => S.RestoreTimer = v));
            var presets = new PresetsWidget(this);
            L.Row('\0', "Quick durations (minutes)", () => "The five buttons in the panel", presets);
            L.Row(Glyph.Add, "Add or remove", () => "How much the panel's \u2212 and + buttons and the notification buttons change the time",
                Choice(new[] { "1 min", "5 min", "10 min", "15 min" }, () => Array.IndexOf(new[] { 1, 5, 10, 15 }, S.AddMinutes), v => S.AddMinutes = new[] { 1, 5, 10, 15 }[v]));
        }

        private void TaskbarPage(CardLayout L, Canvas c, int pad, int width)
        {
            AddPreview(L, c, pad, width);

            L.Header("Position");
            var pos = L.Row(Glyph.Taskbar, "Where the timer sits", () => _app.PlacementStatus,
                Choice(new[] { "Auto", "Next to tray", "After apps", "Left side", "Search box" }, () => (int)S.Placement, v => S.Placement = (PlaceMode)v));
            pos.DescriptionColor = p => _app.PlacementOk ? p.Muted : p.Warning;

            // Displays, numbered left to right as Windows arranges them.
            var screens = new List<Screen>(Screen.AllScreens);
            screens.Sort((x, y) => x.Bounds.X != y.Bounds.X ? x.Bounds.X.CompareTo(y.Bounds.X) : x.Bounds.Y.CompareTo(y.Bounds.Y));
            L.Row(Glyph.Display, "Displays", () => screens.Count > 1
                    ? "With more than one display, Windows must show the taskbar on all of them (Settings › Personalization › Taskbar › Taskbar behaviors)."
                    : "Only one display is connected right now. These choices apply when you connect more.",
                Choice(new[] { "Main display", "All displays", "One display" }, () => (int)S.Monitors, v => S.Monitors = (MonitorMode)v));
            if (screens.Count > 1)
            {
                var names = new string[screens.Count];
                for (int i = 0; i < screens.Count; i++) names[i] = (i + 1) + (screens[i].Primary ? " (main)" : "");
                L.Row('\0', "Which display", () => "Used with \"One display\". If it's disconnected, the pill moves to the main display.",
                    new SegmentedWidget
                    {
                        Options = names,
                        Get = () =>
                        {
                            int at = screens.FindIndex(x => string.Equals(x.DeviceName, S.MonitorName, StringComparison.OrdinalIgnoreCase));
                            return at >= 0 ? at : screens.FindIndex(x => x.Primary);
                        },
                        Set = i => { S.MonitorName = screens[i].DeviceName; Commit(); },
                        EnabledIf = () => S.Monitors == MonitorMode.One,
                    });
            }
            L.Row('\0', "Nudge", () => "Fine-tunes the horizontal position",
                new StepperWidget { Get = () => S.Offset, Set = v => { S.Offset = v; Commit(); }, Min = -600, Max = 600, Step = (v, d) => v + d * 4, Format = v => (v > 0 ? "+" : "") + v + " px", ValueWidth = 84 });

            L.Header("Look");
            L.Row('\0', "Size", null, Choice(new[] { "Compact", "Normal", "Large" }, () => (int)S.Size, v => S.Size = (PillSize)v));
            L.Row('\0', "Spacing", () => "Room around the time",
                Choice(new[] { "Tight", "Normal", "Relaxed", "Wide" }, () => (int)S.Spacing, v => S.Spacing = (PillSpacing)v));
            L.Row('\0', "Style", () => "Glass blends with the taskbar; Solid fills it with the session colour; Minimal shows only the time",
                Choice(new[] { "Glass", "Solid", "Minimal" }, () => (int)S.Style, v => S.Style = (PillStyle)v));
            L.Row('\0', "Progress", null, Choice(new[] { "Ring", "Bar", "Fill", "None" }, () => (int)S.Progress, v => S.Progress = (ProgressStyle)v));
            L.Row('\0', "Show time as", null,
                Choice(new[] { "24:13", "25 min", "Ends " + DateTime.Now.AddMinutes(25).ToString("t", CultureInfo.CurrentCulture) }, () => (int)S.Format, v => S.Format = (TimeFormat)v));
            L.Row('\0', "Show \"Focus\" or \"Break\"", () => "Adds a label next to the time (makes the pill wider)", Toggle(() => S.ShowLabel, v => S.ShowLabel = v));
            L.Row('\0', "When no timer is running", () => "Hidden: open Chroniva with a shortcut or by starting the app again",
                Choice(new[] { "Show the pill", "Icon only", "Hide" }, () => (int)S.Idle, v => S.Idle = (IdleDisplay)v));

            L.Header("Mouse");
            L.Row('\0', "Clicking the time", () => "The ring always starts and pauses, and right-click always opens the panel",
                Choice(new[] { "Opens the panel", "Starts / pauses" }, () => (int)S.Click, v => S.Click = (BodyClick)v));
            L.Row('\0', "Scroll over the pill to change the time", () => "Before starting: sets the length. While running: adds or removes a minute.",
                Toggle(() => S.ScrollAdjusts, v => S.ScrollAdjusts = v));
            L.Row('\0', "Show the end time on hover", null, Toggle(() => S.EndTimeOnHover, v => S.EndTimeOnHover = v));
            L.Row(Glyph.Add, "Quick pop-up on the round button", () => "Point at the pill's round button for a moment: a pop-up adds or removes time (or sets the length before you start), with Pause, Reset and Panel. Clicking the button still starts and pauses. Not for the stopwatch.",
                Toggle(() => S.AdjustButton, v => S.AdjustButton = v));
            L.Row('\0', "Amounts in the pop-up", () => "Pick up to 4. Each one gives a \u2212 and a + button.",
                new StepsWidget { Get = () => S.PopupSteps, Set = v => { S.PopupSteps = v; Commit(); }, EnabledIf = () => S.AdjustButton });
            L.Row('\0', "Pause, Reset and Panel in the pop-up", null,
                new ToggleWidget { Get = () => S.PopupActions, Set = v => { S.PopupActions = v; Commit(); }, EnabledIf = () => S.AdjustButton });
        }

        private void AppearancePage(CardLayout L, Canvas c, int pad, int width)
        {
            AddPreview(L, c, pad, width);
            L.Header("Colours");
            L.Row(Glyph.Palette, "Theme for the panel and this window", () => "The pill always matches the taskbar",
                Choice(new[] { "Windows default", "Light", "Dark" }, () => (int)S.Theme, v => S.Theme = (ThemeMode)v));
            L.Row('\0', "Panel and pop-up background", () => Native.BackdropSupported
                    ? "Glass: Windows 11's frosted Acrylic, like Start and Quick Settings. This window stays solid."
                    : "Glass needs Windows 11 version 22H2 or later.",
                new SegmentedWidget
                {
                    Options = new[] { "Solid", "Glass" }, Get = () => (int)S.Panels,
                    Set = v => { S.Panels = (PanelLook)v; Commit(); },
                    EnabledIf = () => Native.BackdropSupported,
                });

            var accent = new Color[Palette.Swatches.Length + 1];
            accent[0] = Color.Empty;
            Array.Copy(Palette.Swatches, 0, accent, 1, Palette.Swatches.Length);
            L.Row('\0', "Focus colour", () => "\"A\" follows your Windows accent colour",
                new SwatchesWidget { Colors = accent, AutoColor = () => WinTheme.AccentShade(3, Palette.Swatches[0]), Get = () => SwatchIndex(accent, S.AccentArgb), Set = i => { S.AccentArgb = i == 0 ? 0 : accent[i].ToArgb(); Commit(); } });
            L.Row('\0', "Break colour", () => "\"A\" is green",
                new SwatchesWidget { Colors = accent, AutoColor = () => Color.FromArgb(16, 137, 62), Get = () => SwatchIndex(accent, S.BreakArgb), Set = i => { S.BreakArgb = i == 0 ? 0 : accent[i].ToArgb(); Commit(); } });
            L.Row('\0', "\"Done\" colour", () => "The pill when time is up. \"A\" is green",
                new SwatchesWidget { Colors = accent, AutoColor = () => Color.FromArgb(16, 137, 62), Get = () => SwatchIndex(accent, S.DoneArgb), Set = i => { S.DoneArgb = i == 0 ? 0 : accent[i].ToArgb(); Commit(); } });

            L.Header("Time display");
            L.Row(Glyph.Font, "Font", () => "Used on the pill and in the panel. All of them come with Windows.",
                new FontTilesWidget { Get = () => (int)S.Font, Set = i => { S.Font = (ClockFont)i; Commit(); }, Weight = () => S.Weight });
            L.Row('\0', "Weight", null, Choice(new[] { "Light", "Regular", "Semibold", "Bold" }, () => (int)S.Weight, v => S.Weight = (TextWeight)v));
            L.Row('\0', "Corners", null, Choice(new[] { "Round", "Soft", "Square" }, () => (int)S.Corners, v => S.Corners = (PillCorners)v));
            L.Row('\0', "Ring and bar thickness", null, Choice(new[] { "Thin", "Normal", "Bold" }, () => (int)S.RingWeight, v => S.RingWeight = (Thickness)v));

            L.Header("Animation");
            L.Row(Glyph.Play, "When the numbers change", () => "Roll: like a number wheel, each new digit turns in from above, tilted, and straightens in the middle. Watch the preview at the top of this page.",
                Choice(new[] { "None", "Roll down", "Roll up", "Fade", "Flip", "Pop" }, () => (int)S.Animation, v => S.Animation = (DigitAnimation)v));
            L.Row('\0', "Speed", null,
                new SegmentedWidget { Options = new[] { "Fast", "Normal", "Slow" }, Get = () => (int)S.AnimationSpeed, Set = v => { S.AnimationSpeed = (AnimSpeed)v; Commit(); }, EnabledIf = () => S.Animation != DigitAnimation.None });
            L.Row('\0', "Blink the colon", () => "The \":\" fades every other second, like a clock", Toggle(() => S.BlinkColon, v => S.BlinkColon = v));
            L.Row('\0', "When time is up", () => "How \"Done\" gets your attention for the first few seconds",
                Choice(new[] { "Still", "Pulse", "Blink", "Shake" }, () => (int)S.DoneFx, v => S.DoneFx = (DoneEffect)v));
        }

        private static int SwatchIndex(Color[] colors, int argb)
        {
            if (argb == 0) return 0;
            for (int i = 1; i < colors.Length; i++) if (colors[i].ToArgb() == argb) return i;
            return 0;
        }

        private void NotificationsPage(CardLayout L)
        {
            L.Header("When time is up");
            L.Row(Glyph.Bell, "Show a notification", () => "A pop-up with buttons to add time or start again. Off: no pop-up, the pill just turns \"Done\". When on, Chroniva adds itself to the Start menu, which Windows needs to show an app's notifications.",
                Toggle(() => S.Notify, v => S.Notify = v));
            L.Row('\0', "Keep the notification on screen until I dismiss it", null,
                new ToggleWidget { Get = () => S.Persistent, Set = v => { S.Persistent = v; Commit(); }, EnabledIf = () => S.Notify });
            L.Row('\0', "Sound", () => "Plays with or without a notification. Alarm repeats until you clear \"Done\".",
                Choice(new[] { "Off", "Soft", "Chime", "Alarm" }, () => (int)S.Sound, v => S.Sound = (SoundChoice)v));
            var test = new ButtonWidget { Text = () => "Try it", OnClick = () => _app.TestNotification() };
            var card = L.Row('\0', "Test", () => _app.LastToastStatus, test);
            card.DescriptionColor = p => _app.LastToastStatus.StartsWith("Couldn't") ? p.Danger : p.Muted;
            L.Row(Glyph.Info, "Do not disturb", () => "Windows holds notifications while Do not disturb is on; the pill still turns \"Done\".", null);
        }

        private void ShortcutsPage(CardLayout L)
        {
            L.Header("Keyboard shortcuts (work in any app)");
            AddHotkey(L, Glyph.Play, "Start / pause", Hotkeys.Id.Toggle, () => S.HotkeyToggle, v => S.HotkeyToggle = v);
            AddHotkey(L, Glyph.Taskbar, "Open the panel", Hotkeys.Id.Open, () => S.HotkeyOpen, v => S.HotkeyOpen = v);
            AddHotkey(L, Glyph.Reset, "Reset", Hotkeys.Id.Reset, () => S.HotkeyReset, v => S.HotkeyReset = v);
            AddHotkey(L, Glyph.Next, "Skip to the next session", Hotkeys.Id.Skip, () => S.HotkeySkip, v => S.HotkeySkip = v);
            L.Row(Glyph.Info, "How to set one", () => "Click a box and press the keys, using Ctrl or Alt (or a function key). Backspace clears it, Esc cancels.", null);
            L.Header("In the panel");
            L.Row('\0', "Space starts or pauses · R resets · Esc closes", null, null);
        }

        private void AddHotkey(CardLayout L, char icon, string title, Hotkeys.Id id, Func<int> get, Action<int> set)
        {
            var box = new HotkeyWidget { Get = get, Set = v => { set(v); Commit(); }, Capturing = on => _app.SuspendHotkeys(on) };
            var card = L.Row(icon, title, () => _app.HotkeyProblem(id) ?? (get() == 0 ? "Off" : "Active"), box);
            card.DescriptionColor = p => _app.HotkeyProblem(id) != null ? p.Warning : p.Muted;
        }

        private void GeneralPage(CardLayout L)
        {
            L.Header("Startup");
            L.Row(Glyph.Power, "Start with Windows", () => "Adds a shortcut to your Startup folder. Chroniva starts in the background; only the pill shows.",
                new ToggleWidget { Get = () => Autostart.IsEnabled, Set = v => { try { Autostart.Set(v); } catch (Exception ex) { App.Log(ex); } _page.Invalidate(); } });

            L.Header("Statistics");
            L.Row(Glyph.Chart, "Your focus", () => _app.StatsSummary,
                new ButtonWidget { Text = () => "Reset statistics", OnClick = () => { if (Ask("Delete all focus statistics?")) _app.Stats.Clear(); _page.Invalidate(); } });

            L.Header("Troubleshooting");
            L.Row(Glyph.Taskbar, "Taskbar connection", () => _app.Diagnostics,
                new ButtonWidget { Text = () => "Re-attach", OnClick = () => _app.Reattach() });
            L.Row(Glyph.Folder, "Data and settings", () => "Everything is in one file: " + Storage.DisplayIniPath + ". Nothing is stored in the registry.",
                new ButtonWidget { Text = () => "Show file", OnClick = () => System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + Storage.IniPath + "\"") });

            L.Header("About");
            L.Row(Glyph.Info, App.Name + " " + App.Version, () => "A focus timer that lives in your taskbar, by " + App.Author + ". Named after Chronos, the Greek personification of time. Free and open source (MIT).",
                new ButtonWidget { Text = () => "GitHub", Glyph = () => Glyph.Link, OnClick = () => App.OpenUrl(App.RepoUrl) });
            L.Row(Glyph.Download, "Updates", () => "New versions are published on GitHub. Download the new Chroniva.exe and replace this one; your settings stay.",
                new ButtonWidget { Text = () => "Releases", Glyph = () => Glyph.Link, OnClick = () => App.OpenUrl(App.RepoUrl + "/releases") });
            L.Row(Glyph.Power, "Exit " + App.Name, () => "Closes the timer and removes the pill until you start it again.",
                new ButtonWidget { Text = () => "Exit", TextColor = p => p.Danger, OnClick = () => _app.Exit() });
        }

        private bool Ask(string question)
        {
            return MessageBox.Show(this, question, App.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        // ------------------------------------------------------------------ live preview

        private readonly TextAnimator[] _previewText = { new TextAnimator(), new TextAnimator(), new TextAnimator() };
        private readonly Timer _previewTick = new Timer { Interval = 33 };
        private Rectangle _previewRect;

        private void AddPreview(CardLayout L, Canvas c, int pad, int width)
        {
            int h = Px(112);
            _previewRect = new Rectangle(pad, L.Y, width, h);
            c.Add(new CustomWidget { Bounds = _previewRect, OnPaint = PaintPreview });
            L.Y += h + Px(4);
        }

        private void PaintPreview(Canvas c, Graphics g, Rectangle r)
        {
            var p = c.P;
            var rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            Gfx.FillRound(g, rf, c.Px(6), p.Card);
            Gfx.StrokeRound(g, rf, c.Px(6), p.CardBorder, 1f);

            var bar = Palette.ForTaskbar(S);
            int tbH = c.Px(48);
            var strip = new Rectangle(r.X + c.Px(16), r.Y + c.Px(16), r.Width - c.Px(32), tbH);
            Gfx.FillRound(g, strip, c.Px(6), bar.Dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(238, 238, 238));
            // A few fake app icons, so the pill is seen in context.
            for (int i = 0; i < 2; i++)
                Gfx.FillRound(g, new RectangleF(strip.X + c.Px(12) + i * c.Px(40), strip.Y + c.Px(12), c.Px(24), c.Px(24)), c.Px(5), bar.Dark ? Color.FromArgb(70, 70, 70) : Color.FromArgb(200, 200, 200));

            var samples = _app.PreviewModels(bar);
            string[] captions = { "Running", "Paused", "Time's up" };
            int x = strip.Right - c.Px(16);
            float scale = c.S;
            for (int i = samples.Length - 1; i >= 0; i--)
            {
                var m = samples[i];
                int ph = (int)Math.Round(tbH * App.HeightFrac(S.Size));
                int pw = m.IconOnly ? ph : (int)Math.Round(App.WidthLogical(S, m) * scale);
                x -= pw;
                if (x < strip.X + c.Px(92)) break;
                using (var bmp = new Bitmap(pw, ph, PixelFormat.Format32bppPArgb))
                {
                    using (var bg = Graphics.FromImage(bmp)) PillArt.Draw(bg, pw, ph, m, PillZone.None, _previewText[i]);
                    g.DrawImage(bmp, x, strip.Y + (tbH - ph) / 2);
                }
                c.DrawText(g, captions[i], c.GetFont(Fonts.Text, 12), new Rectangle(x - c.Px(20), strip.Bottom + c.Px(10), pw + c.Px(40), c.Px(18)), p.Muted, TextFormatFlags.HorizontalCenter);
                x -= c.Px(14);
            }
        }

        /// <summary>Toggle chips for the quick pop-up's amounts (1 to 4 of them).</summary>
        private sealed class StepsWidget : Widget
        {
            private static readonly int[] Options = { 1, 2, 3, 5, 10, 15, 20, 30, 45, 60 };
            public Func<int[]> Get;
            public Action<int[]> Set;
            private const int ChipW = 44, Gap = 6;

            public override bool Interactive { get { return true; } }
            public override bool TracksMouse { get { return true; } }

            public override Size Measure(Canvas c) { return new Size(c.Px(Options.Length * ChipW + (Options.Length - 1) * Gap), c.Px(30)); }

            private Rectangle Chip(Canvas c, int i) { return new Rectangle(Bounds.X + c.Px(i * (ChipW + Gap)), Bounds.Y, c.Px(ChipW), c.Px(30)); }

            public override void Paint(Canvas c, Graphics g)
            {
                var p = c.P;
                var cur = Get();
                bool en = Enabled;
                for (int i = 0; i < Options.Length; i++)
                {
                    var r = Chip(c, i);
                    bool on = Array.IndexOf(cur, Options[i]) >= 0;
                    bool hot = en && c.Hover == this && r.Contains(c.Mouse);
                    var rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
                    Color fill = on ? (en ? (hot ? p.AccentHover : p.Accent) : Gfx.A(p.Text, 0x20)) : (hot ? p.ControlHover : p.Control);
                    Gfx.FillRound(g, rf, c.Px(5), fill);
                    if (!on) Gfx.StrokeRound(g, rf, c.Px(5), p.ControlBorder, 1f);
                    c.DrawText(g, Options[i].ToString(), c.GetFont(Fonts.TextSemibold, 13), r, on && en ? p.OnAccent : en ? p.Text : p.Faint, TextFormatFlags.HorizontalCenter);
                }
            }

            public override void Click(Canvas c, Point pt)
            {
                for (int i = 0; i < Options.Length; i++)
                {
                    if (!Chip(c, i).Contains(pt)) continue;
                    var list = new System.Collections.Generic.List<int>(Get());
                    int v = Options[i];
                    if (list.Contains(v)) { if (list.Count > 1) list.Remove(v); }
                    else { if (list.Count >= 4) list.RemoveAt(0); list.Add(v); }
                    Set(Settings.CleanSteps(list.ToArray()));
                    return;
                }
            }
        }

        /// <summary>The time fonts as tiles, each showing "25:00" in that font.</summary>
        private sealed class FontTilesWidget : Widget
        {
            public Func<int> Get;
            public Action<int> Set;
            public Func<TextWeight> Weight;
            private const int Cols = 4, TileW = 96, TileH = 60, Gap = 8;

            public override bool Interactive { get { return true; } }
            public override bool TracksMouse { get { return true; } }

            private static int Count { get { return FontSpec.Names.Length; } }

            public override Size Measure(Canvas c)
            {
                int rows = (Count + Cols - 1) / Cols;
                return new Size(c.Px(Cols * TileW + (Cols - 1) * Gap), c.Px(rows * TileH + (rows - 1) * Gap));
            }

            private Rectangle Tile(Canvas c, int i)
            {
                return new Rectangle(Bounds.X + c.Px((i % Cols) * (TileW + Gap)), Bounds.Y + c.Px((i / Cols) * (TileH + Gap)), c.Px(TileW), c.Px(TileH));
            }

            public override void Paint(Canvas c, Graphics g)
            {
                var p = c.P;
                int sel = Get();
                for (int i = 0; i < Count; i++)
                {
                    var r = Tile(c, i);
                    bool hot = c.Hover == this && r.Contains(c.Mouse);
                    var rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
                    Gfx.FillRound(g, rf, c.Px(6), hot ? Gfx.A(p.Text, 0x12) : Gfx.A(p.Text, 0x07));
                    if (i == sel) using (var pen = new Pen(p.Accent, c.Px(2))) g.DrawPath(pen, Gfx.Round(RectangleF.Inflate(rf, -c.Px(1), -c.Px(1)), c.Px(5)));
                    else Gfx.StrokeRound(g, rf, c.Px(6), p.CardBorder, 1f);

                    var font = FontSpec.For((ClockFont)i, Weight());
                    var box = new RectangleF(r.X + c.Px(8), r.Y + c.Px(4), r.Width - c.Px(16), c.Px(34));
                    var old = g.TextRenderingHint;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    float px = TextAnimator.FitSize(g, "25:00", box, font, c.Px(22));
                    using (var f = font.Make(px))
                    using (var b = new SolidBrush(p.Text))
                    using (var sf = Gfx.Centered())
                        g.DrawString("25:00", f, b, box, sf);
                    g.TextRenderingHint = old;
                    c.DrawText(g, FontSpec.Names[i], c.GetFont(Fonts.Text, 11), new Rectangle(r.X, r.Bottom - c.Px(22), r.Width, c.Px(16)), i == sel ? p.Accent : p.Muted, TextFormatFlags.HorizontalCenter);
                }
            }

            public override void Click(Canvas c, Point pt)
            {
                for (int i = 0; i < Count; i++) if (Tile(c, i).Contains(pt)) { Set(i); return; }
            }
        }

        /// <summary>Five small steppers for the quick-start durations.</summary>
        private sealed class PresetsWidget : Widget
        {
            private readonly SettingsWindow _w;
            private readonly StepperWidget[] _steppers = new StepperWidget[5];

            public PresetsWidget(SettingsWindow w)
            {
                _w = w;
                for (int i = 0; i < 5; i++)
                {
                    int idx = i;
                    _steppers[i] = new StepperWidget
                    {
                        Get = () => _w.S.Presets[idx],
                        Set = v => { _w.S.Presets[idx] = v; _w.Commit(); },
                        Min = 1, Max = 600, Step = App.StepMinutes, ValueWidth = 38, ButtonWidth = 26,
                    };
                }
            }

            public override bool Interactive { get { return true; } }
            public override bool TracksMouse { get { return true; } }

            public override Size Measure(Canvas c)
            {
                var one = _steppers[0].Measure(c);
                return new Size(one.Width * 5 + c.Px(8) * 4, one.Height);
            }

            private void LayoutSteppers(Canvas c)
            {
                var one = _steppers[0].Measure(c);
                for (int i = 0; i < 5; i++) _steppers[i].Bounds = new Rectangle(Bounds.X + i * (one.Width + c.Px(8)), Bounds.Y, one.Width, one.Height);
            }

            private StepperWidget At(Canvas c, Point pt)
            {
                LayoutSteppers(c);
                foreach (var s in _steppers) if (s.Bounds.Contains(pt)) return s;
                return null;
            }

            public override void Paint(Canvas c, Graphics g)
            {
                LayoutSteppers(c);
                var hover = c.Hover;
                foreach (var s in _steppers)
                {
                    // Let each stepper see itself as hovered when the mouse is over it.
                    c.Hover = hover == this && s.Bounds.Contains(c.Mouse) ? s : null;
                    s.Paint(c, g);
                }
                c.Hover = hover;
            }

            public override void Click(Canvas c, Point pt) { var s = At(c, pt); if (s != null) s.Click(c, pt); }
            public override bool Wheel(Canvas c, int dir) { var s = At(c, c.Mouse); return s != null && s.Wheel(c, dir); }
        }
    }
}
