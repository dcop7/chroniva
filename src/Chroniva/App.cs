using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Chroniva
{
    /// <summary>
    /// Chroniva: a focus timer that lives inside the Windows 11 taskbar.
    ///   Chroniva.exe                 start (or open the panel if already running)
    ///   Chroniva.exe --background    start without opening the panel (Start with Windows)
    ///   Chroniva.exe --cmd start/25  control a running instance (also: pause, resume, reset, add/5, skip...)
    ///   Chroniva.exe --uninstall     remove the shortcuts it created, Chroniva.ini and Chroniva.log
    /// Nothing is written to the registry: settings, the timer and statistics live in Chroniva.ini next to the exe.
    /// </summary>
    public sealed class App
    {
        public const string Name = "Chroniva";
        public static readonly Color Brand = Color.FromArgb(91, 80, 230);
        public static string Exe { get { return Assembly.GetEntryAssembly().Location; } }
        public const string Author = "dcop7";
        public const string RepoUrl = "https://github.com/dcop7/chroniva";

        /// <summary>Opens a web page in the default browser.</summary>
        public static void OpenUrl(string url)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Log(ex); }
        }

        /// <summary>The version in AssemblyInfo.cs, e.g. "1.0.0" (shown in Settings › General).</summary>
        public static string Version
        {
            get
            {
                var a = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(typeof(App).Assembly, typeof(AssemblyInformationalVersionAttribute));
                return a != null ? a.InformationalVersion : typeof(App).Assembly.GetName().Version.ToString(3);
            }
        }

        public Settings Settings;
        public Stats Stats;
        public Engine Engine;
        public Snapshot Snap = new Snapshot { CycleLength = 4, Total = TimeSpan.FromMinutes(25) };

        private SingleInstance _single;
        private HiddenWindow _win;
        private Hotkeys _hotkeys;
        private PillHost _pill;
        private TaskbarLocator _locator;
        private Flyout _flyout;
        private SettingsWindow _settingsWindow;
        private AdjustPopup _adjust;
        private readonly System.Windows.Forms.Timer _doneTimer = new System.Windows.Forms.Timer();
        private readonly System.Windows.Forms.Timer _soundStop = new System.Windows.Forms.Timer();
        private System.Media.SoundPlayer _player;
        private Palette _appPalette, _barPalette;
        private DateTime _pulseUntil = DateTime.MinValue;
        private string _lastToast = "No notification sent yet";
        private bool _hotkeysSuspended;
        private int _explorerRestarts;
        private int[] _lengths;
        private SynchronizationContext _sync;

        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--write-icon") { Gfx.WriteIco(args[1], Brand); return; }
            if (args.Length == 2 && args[0] == "--screenshots") { Screenshots.Run(args[1]); return; }   // the README's images

            string cmd = null;
            bool background = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--background" || a == "--minimized") background = true;
                else if (a == "--uninstall") { Uninstall(); return; }
                else if (a == "--cmd" && i + 1 < args.Length) cmd = args[++i];
                else if (a.StartsWith("chroniva:", StringComparison.OrdinalIgnoreCase)) cmd = a;
            }

            var single = new SingleInstance();
            if (!single.TryBecomePrimary(cmd ?? (background ? "noop" : "open"))) return;

            Native.SetCurrentProcessExplicitAppUserModelID(Notifier.Aumid);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Log(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log(e.ExceptionObject as Exception);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

            try
            {
                var app = new App();
                app.Start(single, background, cmd);
                Application.Run();
            }
            catch (Exception ex)
            {
                Log(ex);
                MessageBox.Show(ex.ToString(), Name + " couldn't start");
            }
            finally { single.Dispose(); }
        }

        /// <summary>
        /// For the README screenshots: settings, timer and palettes, but no pill, taskbar hooks, hotkeys or windows on screen.
        /// </summary>
        internal static App ForScreenshots(Settings s)
        {
            var a = new App { Settings = s };
            a.Stats = new Stats();
            a._lengths = a.Lengths();
            a.Engine = new Engine(s, a.Stats);
            a.Engine.Changed += x => a.Snap = x;
            a.Snap = a.Engine.Snapshot();
            a._appPalette = Palette.Build(true, s);
            a._barPalette = a._appPalette;
            return a;
        }

        /// <summary>The pill's look for a given timer state (README screenshots).</summary>
        internal PillModel PillModelFor(Snapshot s, bool glow)
        {
            var m = BuildModel(s, BarPalette, false);
            if (glow) m.PulseUntilUtc = DateTime.MaxValue;
            return m;
        }

        private void Start(SingleInstance single, bool background, string cmd)
        {
            _single = single;
            _sync = SynchronizationContext.Current;
            Storage.MigrateOldFolder();   // the old data\ folder → Chroniva.ini
            Settings = Settings.Load();
            bool firstRun = Settings.IsFirstRun;
            if (firstRun) Settings.Save();
            _lengths = Lengths();
            Settings.Changed += OnSettingsChanged;
            Stats = new Stats();
            Stats.Changed += delegate { Repaint(); };

            _win = new HiddenWindow(this);
            try
            {
                Notifier.Sync(Settings.Notify);
                Autostart.Refresh();
            }
            catch (Exception ex) { Log(ex); }

            _hotkeys = new Hotkeys(_win.Handle);
            _hotkeys.Apply(Settings);

            _pill = new PillHost();
            _pill.Clicked += (zone, button) => Post(() => OnPillClick(zone, button));
            _pill.Wheeled += dir => Post(() => Wheel(dir));
            _pill.HoverChanged += zone => Post(() => OnPillHover(zone));
            _pill.Start();

            _locator = new TaskbarLocator(h => _pill.IsOwn(h));
            _locator.Changed += list => { _pill.SetPlacements(list); Post(Repaint); };

            Engine = new Engine(Settings, Stats);
            Engine.Changed += OnChanged;
            Engine.Finished += OnFinished;
            Engine.Restore();
            _locator.Start();

            _flyout = new Flyout(this);
            _adjust = new AdjustPopup(this);
            _doneTimer.Tick += delegate
            {
                _doneTimer.Stop();
                if (Engine.State == TimerState.Finished) Act(Engine.Reset);
            };
            _soundStop.Tick += delegate { StopSound(); };
            _single.Listen(c => Post(() => HandleCommand(c)));

            // Give the locator a moment to find the taskbar before anchoring the panel to the pill.
            string first = cmd ?? (background ? null : "open");
            if (first != null)
            {
                var t = new System.Windows.Forms.Timer { Interval = 700 };
                t.Tick += delegate { t.Stop(); t.Dispose(); HandleCommand(first); };
                t.Start();
            }
        }

        private void Post(Action a)
        {
            _sync.Post(delegate
            {
                try { a(); } catch (Exception ex) { Log(ex); }
            }, null);
        }

        // ------------------------------------------------------------------ palettes & sizes

        public Palette AppPalette { get { return _appPalette ?? (_appPalette = Palette.ForApp(Settings)); } }
        public Palette BarPalette { get { return _barPalette ?? (_barPalette = Palette.ForTaskbar(Settings)); } }

        public static double HeightFrac(PillSize s) { return s == PillSize.Compact ? 0.56 : s == PillSize.Large ? 0.76 : 0.66; }

        private static readonly Bitmap _measure = new Bitmap(1, 1);

        /// <summary>
        /// Pill width at 100% scaling (0 = a round icon-only pill), fitted to what it shows: the button, the time
        /// (digits measured as zeros, so the pill doesn't twitch every second), the label, and the end time
        /// only when it's shown on hover.
        /// </summary>
        public static int WidthLogical(Settings s, PillModel m)
        {
            if (m.IconOnly) return 0;
            float h = 48f * (float)HeightFrac(s.Size);   // the pill's height on a standard taskbar
            float px = h * 0.44f;
            var font = m.Font ?? new FontSpec(Fonts.DisplaySemibold, FontStyle.Regular);
            float tw;
            lock (_measure)
                using (var g = Graphics.FromImage(_measure))
                {
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    tw = Math.Max(TextAnimator.MeasureWidth(g, Zeros(m.Text), font, px), TextAnimator.MeasureWidth(g, "00:00", font, px));
                    string reserve = m.ReserveText ?? m.HoverText;
                    if (reserve != null)   // drawn a little smaller when it's longer than the time
                        tw = Math.Max(tw, TextAnimator.MeasureWidth(g, Zeros(reserve), font, px) * 0.86f);
                    if (m.ShowLabel && !string.IsNullOrEmpty(m.Label))
                        tw += Gfx.MeasureWidth(g, m.Label, Fonts.Text, h * 0.32f) + h * 0.16f;
                }
            float w = PillArt.TextLeft(h, m.Spacing) + tw + 3f + PillArt.EndSpace(h, m.Spacing);
            return (int)Math.Ceiling(w);
        }

        private static string Zeros(string t)
        {
            if (string.IsNullOrEmpty(t)) return "";
            var c = t.ToCharArray();
            for (int i = 0; i < c.Length; i++) if (char.IsDigit(c[i])) c[i] = '0';
            return new string(c);
        }

        /// <summary>1-minute steps below 10 minutes, then 5-minute steps.</summary>
        public static int StepMinutes(int v, int dir)
        {
            if (dir > 0) return v >= 10 ? (v / 5 + 1) * 5 : v + 1;
            if (v > 10) return v % 5 == 0 ? v - 5 : v / 5 * 5;
            return v - 1;
        }

        public static string PrimaryLabel(Snapshot s, Engine e)
        {
            switch (s.State)
            {
                case TimerState.Running: return "Pause";
                case TimerState.Paused: return "Resume";
                case TimerState.Finished:
                    if (s.Mode == TimerMode.Timer) return "Again";
                    return e.NextPhase() == Phase.Focus ? "Focus" : "Break";
                default: return "Start";
            }
        }

        // ------------------------------------------------------------------ timer → displays

        private void OnChanged(Snapshot s)
        {
            Snap = s;
            if (s.State != TimerState.Finished)
            {
                _pulseUntil = DateTime.MinValue;
                _doneTimer.Stop();
                StopSound();
            }
            // Starting a countdown from the stopwatch switches modes; remember it as the current mode.
            if (Settings.Mode != s.Mode) { Settings.Mode = s.Mode; Settings.Save(); }
            UpdatePill();
            if (_flyout != null) _flyout.Refresh2();
            if (_adjust != null) { if (!AdjustShown(s)) _adjust.Close2(); else _adjust.Refresh2(); }
        }

        private void UpdatePill()
        {
            var s = Snap;
            bool idle = s.State == TimerState.Idle;
            bool iconOnly = idle && Settings.Idle == IdleDisplay.Icon;
            var m = BuildModel(s, BarPalette, iconOnly);
            _locator.Configure(Settings.Placement, Settings.Offset, HeightFrac(Settings.Size), WidthLogical(Settings, m), idle && Settings.Idle == IdleDisplay.Hidden, Settings.Monitors, Settings.MonitorName);
            _pill.SetModel(m);
        }

        /// <summary>The quick pop-up on the round button: when turned on (not for the stopwatch, which has no length).</summary>
        private bool AdjustShown(Snapshot s)
        {
            return Settings.AdjustButton && !s.IsStopwatch;
        }

        /// <summary>The font chosen for the time, on the pill and in the panel.</summary>
        public FontSpec TimeFont { get { return FontSpec.For(Settings.Font, Settings.Weight); } }

        private PillModel BuildModel(Snapshot s, Palette p, bool iconOnly)
        {
            var m = new PillModel
            {
                State = s.State, Phase = s.Phase, Fraction = s.Fraction, P = p,
                Style = Settings.Style, Progress = Settings.Progress, ShowLabel = Settings.ShowLabel,
                Label = s.ShortPhaseName, IconOnly = iconOnly, PulseUntilUtc = _pulseUntil,
                PhaseColor = p.PhaseColor(s),
                Font = TimeFont, Anim = Settings.Animation, AnimMs = TextAnimator.Ms(Settings.AnimationSpeed),
                DimColon = DimColon(s), DoneFx = Settings.DoneFx, Corners = Settings.Corners, Weight = Settings.RingWeight, Spacing = Settings.Spacing,
            };
            m.Text = MainText(s);
            bool countdown = !s.IsStopwatch && (s.State == TimerState.Running || s.State == TimerState.Paused);
            if (countdown && Settings.Format == TimeFormat.EndTime) m.ReserveText = s.ClockText;
            else if (countdown && Settings.EndTimeOnHover) m.ReserveText = "ends " + s.EndsAtLocal.ToString("t", CultureInfo.CurrentCulture);
            if (s.State == TimerState.Running && !s.IsStopwatch)
            {
                string end = s.EndsAtLocal.ToString("t", CultureInfo.CurrentCulture);
                if (Settings.Format == TimeFormat.EndTime) m.HoverText = s.ClockText;
                else if (Settings.EndTimeOnHover) m.HoverText = "ends " + end;
            }
            return m;
        }

        /// <summary>The blinking colon: faint every other second while running.</summary>
        public bool DimColon(Snapshot s)
        {
            if (!Settings.BlinkColon || s.State != TimerState.Running) return false;
            double secs = s.IsStopwatch ? s.Elapsed.TotalSeconds : s.Remaining.TotalSeconds;
            return ((long)Math.Floor(secs)) % 2 == 1;
        }

        private string MainText(Snapshot s)
        {
            if (s.IsStopwatch) return s.ClockText;
            switch (s.State)
            {
                case TimerState.Finished:
                    return s.CountingOvertime ? s.ClockText : "Done";
                case TimerState.Idle:
                    return Settings.Format == TimeFormat.Minutes ? s.TotalMinutes + " min" : s.ClockText;
                case TimerState.Paused:
                    return Settings.Format == TimeFormat.Minutes && s.RemainingSeconds > 60 ? (int)Math.Ceiling(s.Remaining.TotalMinutes) + " min" : s.ClockText;
                default:
                    if (Settings.Format == TimeFormat.Minutes && s.RemainingSeconds > 60) return (int)Math.Ceiling(s.Remaining.TotalMinutes) + " min";
                    if (Settings.Format == TimeFormat.EndTime) return "ends " + s.EndsAtLocal.ToString("t", CultureInfo.CurrentCulture);
                    return s.ClockText;
            }
        }

        /// <summary>Running / paused / time's-up samples for the preview in Settings.</summary>
        public PillModel[] PreviewModels(Palette bar)
        {
            var now = DateTime.Now;
            int left = 15 * 60 + 42 - (int)((Environment.TickCount & int.MaxValue) / 1000 % 600);
            var running = new Snapshot { State = TimerState.Running, Phase = Phase.Focus, Total = TimeSpan.FromMinutes(25), Remaining = TimeSpan.FromSeconds(left), EndsAtLocal = now.AddSeconds(left), CycleLength = 4 };
            var paused = new Snapshot { Mode = TimerMode.Pomodoro, State = TimerState.Paused, Phase = Phase.ShortBreak, Total = TimeSpan.FromMinutes(5), Remaining = TimeSpan.FromSeconds(2 * 60 + 5), EndsAtLocal = now.AddMinutes(2), CycleLength = 4 };
            var done = new Snapshot { State = TimerState.Finished, Phase = Phase.Focus, Total = TimeSpan.FromMinutes(25), CycleLength = 4, CountingOvertime = Settings.WhenDone == WhenDone.CountUp, Overtime = TimeSpan.FromSeconds(74) };
            var a = new[] { BuildModel(running, bar, false), BuildModel(paused, bar, false), BuildModel(done, bar, false) };
            a[2].PulseUntilUtc = DateTime.MaxValue; // drawn at full glow
            return a;
        }

        // ------------------------------------------------------------------ session end

        private void OnFinished(Snapshot ended, bool autoNext)
        {
            _pulseUntil = Settings.DoneFx != DoneEffect.None ? DateTime.UtcNow.AddSeconds(12) : DateTime.MinValue;
            PlaySound(Settings.Sound, false);
            if (!autoNext && Settings.DoneDismiss == DoneBehavior.AfterTimeout)
            {
                _doneTimer.Stop();
                _doneTimer.Interval = Settings.DoneSeconds * 1000;
                _doneTimer.Start();
            }
            if (!Settings.Notify) return; // the pill alone shows "Done"

            string title, body;
            string[][] buttons;
            int add = Settings.AddMinutes;
            if (ended.Mode == TimerMode.Timer)
            {
                title = "Time's up";
                body = "Your " + ended.TotalMinutes + "-minute timer is done.";
                buttons = new[] { new[] { "+" + add + " min", "add/" + add }, new[] { "Again (" + ended.TotalMinutes + " min)", "next" } };
            }
            else if (ended.Phase == Phase.Focus)
            {
                Phase next = Engine.NextPhase();
                if (autoNext) next = Engine.Phase;
                int b = Settings.MinutesFor(next);
                string breakName = next == Phase.LongBreak ? "long break" : "break";
                int today = Stats.Sessions(DateTime.Today);
                title = "Focus session complete";
                body = Plural(ended.TotalMinutes, "minute") + " done" + (today > 0 ? ", " + Plural(today, "session") + " today" : "") + ". " +
                       (autoNext ? "Your " + b + "-minute " + breakName + " has started." : "Time for a " + b + "-minute " + breakName + ".");
                buttons = autoNext
                    ? new[] { new[] { "Skip break", "skip" }, new[] { "Pause", "pause" } }
                    : new[] { new[] { "Start " + breakName, "next" }, new[] { "+" + add + " min focus", "add/" + add } };
            }
            else
            {
                title = "Break's over";
                body = autoNext ? "Your " + Settings.FocusMinutes + "-minute focus session has started." : "Ready for " + Settings.FocusMinutes + " minutes of focus?";
                buttons = autoNext
                    ? new[] { new[] { "Pause", "pause" } }
                    : new[] { new[] { "Start focus", "next" }, new[] { "+" + add + " min break", "add/" + add } };
            }
            string err = Notifier.Show(title, body, Settings.Persistent, ToastCommand, buttons);
            _lastToast = err == null ? "Last notification: " + DateTime.Now.ToString("t", CultureInfo.CurrentCulture) : "Couldn't show the notification: " + err;
        }

        /// <summary>
        /// Plays the time's-up sound from Windows' own sound files, so it works with or without a notification.
        /// Alarm repeats until "Done" is dismissed (at most 3 minutes).
        /// </summary>
        private void PlaySound(SoundChoice sound, bool test)
        {
            StopSound();
            string file;
            switch (sound)
            {
                case SoundChoice.Soft: file = "Windows Notify System Generic.wav"; break;
                case SoundChoice.Chime: file = "Windows Notify Calendar.wav"; break;
                case SoundChoice.Alarm: file = "Alarm02.wav"; break;
                default: return;
            }
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", file);
                if (!File.Exists(path)) { System.Media.SystemSounds.Asterisk.Play(); return; }
                _player = new System.Media.SoundPlayer(path);
                if (sound == SoundChoice.Alarm && !test)
                {
                    _player.PlayLooping();
                    _soundStop.Interval = 180000;
                    _soundStop.Start();
                }
                else _player.Play();
            }
            catch (Exception ex) { Log(ex); }
        }

        private void StopSound()
        {
            _soundStop.Stop();
            if (_player == null) return;
            try { _player.Stop(); _player.Dispose(); } catch { }
            _player = null;
        }

        private static string Plural(int n, string word) { return n + " " + word + (n == 1 ? "" : "s"); }

        public void TestNotification()
        {
            PlaySound(Settings.Sound, true);
            if (!Settings.Notify)
            {
                _lastToast = "Notifications are off, so only the sound played. The pill turns \"Done\" when time is up.";
                Repaint();
                return;
            }
            string err = Notifier.Show("Time's up", "This is how Chroniva tells you a timer ended.", Settings.Persistent, ToastCommand,
                new[] { "+" + Settings.AddMinutes + " min", "noop" }, new[] { "Again", "noop" });
            _lastToast = err == null ? "Test sent at " + DateTime.Now.ToString("T", CultureInfo.CurrentCulture) + ". Didn't see it? Check Do not disturb and Settings > System > Notifications." : "Couldn't show the notification: " + err;
            Repaint();
        }

        /// <summary>A notification button was clicked (arrives on a background thread).</summary>
        private void ToastCommand(string cmd) { Post(() => HandleCommand(cmd)); }

        public string LastToastStatus { get { return _lastToast; } }

        // ------------------------------------------------------------------ input

        /// <summary>Runs a user action; a session that had ended is now dealt with, so its notification goes.</summary>
        public void Act(Action a)
        {
            bool wasFinished = Engine.State == TimerState.Finished;
            a();
            if (wasFinished && Engine.State != TimerState.Finished) Notifier.Withdraw();
        }

        private void OnPillClick(PillZone zone, MouseButtons button)
        {
            if (button == MouseButtons.Right) { _adjust.Close2(); ToggleFlyout(); return; }
            if (button == MouseButtons.Middle) { ToggleFlyout(); return; }
            _adjust.CancelPending();   // a click is an answer: don't follow it with the hover pop-up

            if (Engine.State == TimerState.Finished) { Act(Engine.Reset); return; } // clicking "Done" clears it
            if (zone == PillZone.Button || Settings.Click == BodyClick.StartPause) Act(Engine.Primary);
            else ToggleFlyout();
        }

        private void OnPillHover(PillZone zone)
        {
            if (zone == PillZone.Button) ShowAdjust(false); // pointing at the round button; it closes itself once the mouse is away
        }

        /// <summary>Opens the quick pop-up above the round button: after a short pause on hover, or at once.</summary>
        private void ShowAdjust(bool now)
        {
            if (!AdjustShown(Snap) || _flyout.Visible) return;   // the panel already has every control
            var p = _pill.ActivePlacement;   // the pill being pointed at, on whichever display
            if (p == null) return;
            var pill = p.Target.ToRectangle();
            var r = PillArt.ButtonRect(pill.Width, pill.Height, pill.Width <= pill.Height + 1);
            var anchor = new Rectangle(pill.X + (int)r.X, pill.Y + (int)r.Y, (int)Math.Ceiling(r.Width), (int)Math.Ceiling(r.Height));
            _adjust.Hovered(anchor, p.Dpi, now);
        }

        /// <summary>Switches Timer / Pomodoro / Stopwatch (only while nothing runs) and remembers it.</summary>
        public void SetMode(TimerMode m)
        {
            if (Engine.State == TimerState.Running || Engine.State == TimerState.Paused) return;
            Engine.SetMode(m);
            Settings.Mode = Engine.Mode;
            Settings.Save();
            if (_flyout != null) _flyout.Rebuild();
        }

        /// <summary>The "Until a time" end time chosen in the panel, as minutes after midnight.</summary>
        public int UntilMinute = -1;

        /// <summary>The panel and the quick pop-up use Windows 11's Acrylic glass (where Windows supports it).</summary>
        public bool GlassPanels { get { return Settings.Panels == PanelLook.Glass && Native.BackdropSupported; } }

        /// <summary>The default "ends at" time: half an hour from now, rounded up to 5 minutes.</summary>
        public static int SuggestedUntil()
        {
            var t = DateTime.Now.AddMinutes(30);
            int m = t.Hour * 60 + t.Minute;
            return (m + 4) / 5 * 5 % 1440;
        }

        /// <summary>Scroll wheel over the pill or the panel's ring.</summary>
        public void Wheel(int dir)
        {
            if (!Settings.ScrollAdjusts) return;
            if (Engine.State == TimerState.Idle)
            {
                int m = Snap.TotalMinutes;
                Engine.AdjustIdle(Math.Max(1, Math.Min(600, StepMinutes(m, dir))) - m);
            }
            else if (Engine.State == TimerState.Running || Engine.State == TimerState.Paused) Engine.Adjust(dir);
        }

        public void ToggleFlyout()
        {
            if (_flyout.Visible) { _flyout.HideFlyout(); return; }
            // The click that closed the panel (by deactivating it) shouldn't reopen it.
            if ((DateTime.UtcNow - _flyout.HiddenAt).TotalMilliseconds < 350) return;
            OpenFlyout();
        }

        public void OpenFlyout()
        {
            // Above the pill that was used last, so it opens on the display you're working on.
            var p = _pill.ActivePlacement ?? _locator.Current;
            var taskbar = p != null && p.Tray != IntPtr.Zero ? p.TrayRect.ToRectangle() : Rectangle.Empty;
            _flyout.ShowAt(p != null && p.Visible ? p.Target.ToRectangle() : Rectangle.Empty, taskbar, p != null ? p.Dpi : 96);
        }

        public void OpenSettings() { OpenSettings(-1); }

        public void OpenSettings(int page)
        {
            if (_settingsWindow == null || _settingsWindow.IsDisposed) _settingsWindow = new SettingsWindow(this);
            _settingsWindow.ShowPage(page);
        }

        public void HandleCommand(string raw)
        {
            string cmd = (raw ?? "").Trim().Trim('"');
            if (cmd.StartsWith("chroniva:", StringComparison.OrdinalIgnoreCase)) cmd = cmd.Substring(9);
            cmd = cmd.Trim('/').ToLowerInvariant();
            string arg = null;
            int sep = cmd.IndexOfAny(new[] { ':', '/', '=' });
            if (sep > 0) { arg = cmd.Substring(sep + 1).Trim('/'); cmd = cmd.Substring(0, sep); }
            int n = 0;
            bool hasN = arg != null && int.TryParse(arg, out n) && n > 0 && n <= 600;

            switch (cmd)
            {
                case "noop": break;
                case "start":
                    if (hasN) Act(() => Engine.StartMinutes(n)); else Act(Engine.Primary);
                    break;
                case "toggle": Act(Engine.Primary); break;
                case "pause": Engine.Pause(); break;
                case "resume": Engine.Resume(); break;
                case "reset": Act(Engine.Reset); break;
                case "add": Act(() => Engine.Add(hasN ? n : Settings.AddMinutes)); break;
                case "skip": Act(Engine.Skip); break;
                case "next": Act(Engine.StartNext); break;
                case "break": Act(() => Engine.Start(Phase.ShortBreak, TimeSpan.FromMinutes(hasN ? n : Settings.ShortBreakMinutes))); break;
                case "longbreak": Act(() => Engine.Start(Phase.LongBreak, TimeSpan.FromMinutes(hasN ? n : Settings.LongBreakMinutes))); break;
                case "settings":
                    OpenSettings(Array.IndexOf(new[] { "timer", "taskbar", "appearance", "notifications", "shortcuts", "general" }, arg ?? ""));
                    break;
                case "menu": OpenFlyout(); break;
                case "adjust": ShowAdjust(true); break;
                case "until":
                {
                    int minute = ParseClock(arg);
                    if (minute >= 0) Act(() => Engine.StartUntil(minute));
                    break;
                }
                case "timer": SetMode(TimerMode.Timer); break;
                case "pomodoro": SetMode(TimerMode.Pomodoro); break;
                case "stopwatch": SetMode(TimerMode.Stopwatch); break;
                case "exit": case "quit": Exit(); break;
                default: OpenFlyout(); break;
            }
        }

        /// <summary>"1:30", "13:05", "0130" or "9" → minutes after midnight; -1 if it isn't a time.</summary>
        public static int ParseClock(string s)
        {
            if (string.IsNullOrEmpty(s)) return -1;
            s = s.Trim().Replace('.', ':').Replace('h', ':');
            int h, m = 0;
            var parts = s.Split(':');
            if (parts.Length == 1 && parts[0].Length >= 3 && int.TryParse(parts[0], out h)) { m = h % 100; h /= 100; }
            else if (!int.TryParse(parts[0], out h) || (parts.Length > 1 && parts[1].Length > 0 && !int.TryParse(parts[1], out m))) return -1;
            if (h < 0 || h > 23 || m < 0 || m > 59) return -1;
            return h * 60 + m;
        }

        public void OnHotkey(int id)
        {
            switch ((Hotkeys.Id)id)
            {
                case Hotkeys.Id.Toggle: Act(Engine.Primary); break;
                case Hotkeys.Id.Open: ToggleFlyout(); break;
                case Hotkeys.Id.Reset: Act(Engine.Reset); break;
                case Hotkeys.Id.Skip: Act(Engine.Skip); break;
            }
        }

        public void SuspendHotkeys(bool suspend)
        {
            if (suspend == _hotkeysSuspended) return;
            _hotkeysSuspended = suspend;
            if (suspend) _hotkeys.UnregisterAll(); else _hotkeys.Apply(Settings);
            Repaint();
        }

        public string HotkeyProblem(Hotkeys.Id id)
        {
            string s;
            return _hotkeys.Problems.TryGetValue(id, out s) ? s : null;
        }

        // ------------------------------------------------------------------ settings, theme, Explorer

        private int[] Lengths() { return new[] { Settings.FocusMinutes, Settings.ShortBreakMinutes, Settings.LongBreakMinutes, Settings.TimerMinutes }; }

        private void OnSettingsChanged()
        {
            _appPalette = null;
            _barPalette = null;
            if (Engine.State == TimerState.Idle || Engine.State == TimerState.Finished)
            {
                if (Engine.Mode != Settings.Mode) Engine.SetMode(Settings.Mode);
                else
                {
                    // A changed default length applies right away when nothing is running.
                    var lengths = Lengths();
                    bool changed = false;
                    for (int i = 0; i < lengths.Length; i++) changed |= lengths[i] != _lengths[i];
                    if (changed) Engine.RefreshIdleLength();
                }
            }
            _lengths = Lengths();
            if (!_hotkeysSuspended) _hotkeys.Apply(Settings);
            if (Settings.Notify != Notifier.Ready) { try { Notifier.Sync(Settings.Notify); } catch (Exception ex) { Log(ex); } }
            UpdatePill();
            if (_flyout != null) _flyout.Rebuild();
            if (_settingsWindow != null && !_settingsWindow.IsDisposed) { _settingsWindow.ApplyTheme(); _settingsWindow.Refresh2(); }
        }

        public void OnThemeChanged()
        {
            _appPalette = null;
            _barPalette = null;
            UpdatePill();
            if (_flyout != null) _flyout.Refresh2();
            if (_settingsWindow != null && !_settingsWindow.IsDisposed) _settingsWindow.ApplyTheme();
        }

        public void OnExplorerRestarted()
        {
            _explorerRestarts++;
            Reattach();
        }

        public void OnTaskbarSettingsChanged() { _locator.Kick(); }

        public void Reattach()
        {
            _pill.Reattach();
            _locator.Kick();
        }

        private void Repaint()
        {
            if (_flyout != null) _flyout.Refresh2();
            if (_settingsWindow != null && !_settingsWindow.IsDisposed) _settingsWindow.Refresh2();
        }

        public bool PlacementOk { get { var p = _locator.Current; return p == null || p.Visible || p.Reason == "Hidden while idle"; } }

        public string PlacementStatus
        {
            get
            {
                var p = _locator.Current;
                if (p == null) return "Looking for the taskbar…";
                if (p.Reason == "Hidden while idle") return "Hidden until a timer starts";
                string s = p.Visible ? "Showing " + p.Mode : p.Reason;
                var all = _locator.All;
                if (all.Length > 1)
                {
                    int shown = 0;
                    foreach (var x in all) if (x.Visible) shown++;
                    s += " · on " + shown + " of " + all.Length + " displays";
                }
                return s;
            }
        }

        public string Diagnostics
        {
            get
            {
                if (_locator == null || _pill == null) return "Not attached";
                var p = _locator.Current;
                IntPtr h = _pill.Handle;
                bool attached = h != IntPtr.Zero && p != null && Native.GetParent(h) == p.Tray;
                string s = (attached ? "Attached to the taskbar" : "Not attached") +
                           " · " + (_pill.PerPixelAlpha ? "smooth edges" : "compatibility drawing") +
                           " · created " + _pill.Creates + "×, Explorer restarts " + _explorerRestarts;
                if (p != null) s += " · DPI " + p.Dpi + " · scan " + _locator.LastUiaMs + " ms · other taskbar widgets: " + p.Neighbours;
                if (_pill.LastError != null) s += " · " + _pill.LastError;
                if (_locator.LastError != null) s += " · " + _locator.LastError;
                return s;
            }
        }

        public string StatsSummary
        {
            get
            {
                var today = DateTime.Today;
                var week = today.AddDays(-6);
                return "Today: " + Plural(Stats.Sessions(today), "session") + ", " + Stats.FormatMinutes(Stats.Minutes(today)) +
                       " · Last 7 days: " + Plural(Stats.SessionsSince(week), "session") + ", " + Stats.FormatMinutes(Stats.MinutesSince(week));
            }
        }

        public void Exit()
        {
            try
            {
                if (_flyout != null) _flyout.HideFlyout();
                if (_settingsWindow != null && !_settingsWindow.IsDisposed) _settingsWindow.Hide();
                _hotkeys.UnregisterAll();
                Engine.Dispose();
                _locator.Dispose();
                _pill.Dispose();
                _win.DestroyHandle();
            }
            catch (Exception ex) { Log(ex); }
            Application.ExitThread();
        }

        private static void Uninstall()
        {
            try { Autostart.Set(false); } catch { }
            Notifier.Uninstall();
            Storage.DeleteAll();
            try { Directory.Delete(Path.Combine(Path.GetDirectoryName(Exe), "data"), true); } catch { }   // left by older versions
            // Windows itself records per-app notification preferences once an app has shown a notification.
            // Chroniva never writes it, but a clean uninstall shouldn't leave it behind.
            try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\" + Notifier.Aumid, false); } catch { }
        }

        public static void Log(Exception ex)
        {
            if (ex == null) return;
            Storage.AppendLog(DateTime.Now.ToString("s") + " " + ex);
        }

        /// <summary>
        /// A hidden top-level window: receives the TaskbarCreated broadcast (Explorer restarted), theme changes
        /// and global hotkeys. Message-only windows don't get broadcasts, so this one is a real, invisible window.
        /// </summary>
        private sealed class HiddenWindow : NativeWindow
        {
            private readonly App _app;
            private readonly uint _taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");

            public HiddenWindow(App app)
            {
                _app = app;
                CreateHandle(new CreateParams { Caption = Name, Style = Native.WS_POPUP, ExStyle = Native.WS_EX_TOOLWINDOW });
            }

            protected override void WndProc(ref Message m)
            {
                try
                {
                    if (_taskbarCreated != 0 && m.Msg == (int)_taskbarCreated) _app.OnExplorerRestarted();
                    else if (m.Msg == Native.WM_HOTKEY) _app.OnHotkey(m.WParam.ToInt32());
                    else if (m.Msg == Native.WM_SETTINGCHANGE)
                    {
                        string area = m.LParam != IntPtr.Zero ? Marshal.PtrToStringUni(m.LParam) : null;
                        if (area == "ImmersiveColorSet") _app.OnThemeChanged();
                        else if (area == "TraySettings") _app.OnTaskbarSettingsChanged();
                    }
                    else if (m.Msg == Native.WM_DWMCOLORIZATIONCOLORCHANGED) _app.OnThemeChanged();
                }
                catch (Exception ex) { Log(ex); }
                base.WndProc(ref m);
            }
        }
    }
}
