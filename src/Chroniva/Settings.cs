using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;

namespace Chroniva
{
    public enum PlaceMode { Auto, NextToTray, AfterApps, LeftSide, SearchBox }
    public enum PillSize { Compact, Normal, Large }
    public enum PillStyle { Glass, Solid, Minimal }
    public enum ProgressStyle { Ring, Bar, Fill, None }
    public enum TimeFormat { Clock, Minutes, EndTime }
    public enum IdleDisplay { Full, Icon, Hidden }
    public enum ThemeMode { System, Light, Dark }
    public enum SoundChoice { Off, Soft, Chime, Alarm }
    public enum WhenDone { Stop, CountUp }
    public enum BodyClick { OpenPanel, StartPause }
    public enum DoneBehavior { UntilClicked, AfterTimeout }
    public enum MonitorMode { Primary, All, One }
    public enum PanelLook { Solid, Glass }

    /// <summary>
    /// Every user setting. Public fields are saved to the [Settings] section of Chroniva.ini by reflection,
    /// so adding a setting is one line here.
    /// </summary>
    public sealed class Settings
    {

        // Mode
        public TimerMode Mode = TimerMode.Timer;
        public int TimerMinutes = 25;

        // Time's up
        public DoneBehavior DoneDismiss = DoneBehavior.UntilClicked;
        public int DoneSeconds = 30;

        // Pomodoro
        public int FocusMinutes = 25;
        public int ShortBreakMinutes = 5;
        public int LongBreakMinutes = 15;
        public int LongBreakEvery = 4;
        public bool AutoStartBreaks = false;
        public bool AutoStartFocus = false;
        public WhenDone WhenDone = WhenDone.Stop;
        public bool PauseOnLock = false;
        public bool RestoreTimer = true;
        public int[] Presets = { 15, 25, 45, 60, 90 };
        public int AddMinutes = 5;
        public bool PickerUntil = false;   // panel picker: "Until a time" instead of "For how long"

        // Taskbar
        public PlaceMode Placement = PlaceMode.Auto;
        public int Offset = 0;
        public PillSize Size = PillSize.Normal;
        public PillStyle Style = PillStyle.Glass;
        public ProgressStyle Progress = ProgressStyle.Ring;
        public TimeFormat Format = TimeFormat.Clock;
        public bool ShowLabel = false;
        public IdleDisplay Idle = IdleDisplay.Full;
        public BodyClick Click = BodyClick.OpenPanel;
        public bool ScrollAdjusts = true;
        public bool EndTimeOnHover = true;
        public bool AdjustButton = true;   // the quick pop-up on the round button (name kept from the old ± button, so saved settings still load)
        public int[] PopupSteps = { 1, 5, 10 };   // minutes offered as −N / +N in the quick pop-up
        public bool PopupActions = true;   // Pause, Reset and Panel in the quick pop-up
        public PillSpacing Spacing = PillSpacing.Normal;
        public MonitorMode Monitors = MonitorMode.Primary;   // which displays show the pill
        public string MonitorName = "";   // for "One display": its device name, e.g. \\.\DISPLAY2

        // Appearance (0 = Windows accent / default green)
        public ThemeMode Theme = ThemeMode.System;
        public int AccentArgb = 0;
        public int BreakArgb = 0;
        public int DoneArgb = 0;
        public ClockFont Font = ClockFont.Modern;
        public TextWeight Weight = TextWeight.Semibold;
        public PillCorners Corners = PillCorners.Round;
        public Thickness RingWeight = Thickness.Normal;
        public DigitAnimation Animation = DigitAnimation.SlideDown;
        public AnimSpeed AnimationSpeed = AnimSpeed.Normal;
        public bool BlinkColon = false;
        public DoneEffect DoneFx = DoneEffect.Pulse;
        public PanelLook Panels = PanelLook.Solid;   // the panel and the quick pop-up: solid, or Windows 11 Acrylic glass

        // Notifications
        public bool Notify = true;
        public SoundChoice Sound = SoundChoice.Chime;
        public bool Persistent = false;

        // Shortcuts (WinForms Keys incl. modifiers; 0 = none)
        public int HotkeyToggle = (int)(Keys.Control | Keys.Alt | Keys.P);
        public int HotkeyOpen = 0;
        public int HotkeyReset = 0;
        public int HotkeySkip = 0;

        /// <summary>True when no settings were saved yet (first launch).</summary>
        public bool IsFirstRun { get; private set; }

        public event Action Changed;

        public static Settings Load()
        {
            var s = new Settings();
            s.Read();
            return s;
        }

        private static FieldInfo[] Fields
        {
            get { return typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance); }
        }

        private void Read()
        {
            if (!Storage.HasSection("Settings")) { IsFirstRun = true; return; }
            var values = Storage.ReadSection("Settings");
            foreach (var f in Fields)
            {
                string raw;
                if (!values.TryGetValue(f.Name, out raw)) continue;
                try
                {
                    object v = Parse(f.FieldType, raw);
                    if (v != null) f.SetValue(this, v);
                }
                catch { /* keep the default for a damaged value */ }
            }
            Clamp();
        }

        private static object Parse(Type t, string s)
        {
            if (t == typeof(string)) return s;
            if (t == typeof(int)) return int.Parse(s, CultureInfo.InvariantCulture);
            if (t == typeof(bool)) return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase);
            if (t.IsEnum)
            {
                object e = Enum.Parse(t, s, true);
                return Enum.IsDefined(t, e) ? e : null;
            }
            if (t == typeof(int[]))
            {
                var parts = s.Split(',');
                var a = new int[parts.Length];
                for (int i = 0; i < parts.Length; i++) a[i] = int.Parse(parts[i], CultureInfo.InvariantCulture);
                return a.Length > 0 ? a : null;
            }
            return null;
        }

        private static string Serialize(object v)
        {
            if (v is bool) return (bool)v ? "1" : "0";
            if (v is int) return ((int)v).ToString(CultureInfo.InvariantCulture);
            var a = v as int[];
            if (a != null)
            {
                var s = new string[a.Length];
                for (int i = 0; i < a.Length; i++) s[i] = a[i].ToString(CultureInfo.InvariantCulture);
                return string.Join(",", s);
            }
            return v == null ? "" : v.ToString();
        }

        private void Clamp()
        {
            FocusMinutes = Math.Max(1, Math.Min(600, FocusMinutes));
            ShortBreakMinutes = Math.Max(1, Math.Min(120, ShortBreakMinutes));
            LongBreakMinutes = Math.Max(1, Math.Min(180, LongBreakMinutes));
            LongBreakEvery = Math.Max(2, Math.Min(12, LongBreakEvery));
            TimerMinutes = Math.Max(1, Math.Min(600, TimerMinutes));
            DoneSeconds = Math.Max(3, Math.Min(600, DoneSeconds));
            AddMinutes = Math.Max(1, Math.Min(60, AddMinutes));
            Offset = Math.Max(-600, Math.Min(600, Offset));
            if (Presets.Length != 5) Presets = new[] { 15, 25, 45, 60, 90 };
            for (int i = 0; i < Presets.Length; i++) Presets[i] = Math.Max(1, Math.Min(600, Presets[i]));
            PopupSteps = CleanSteps(PopupSteps);
        }

        /// <summary>1 to 4 different amounts between 1 and 120 minutes, smallest first.</summary>
        public static int[] CleanSteps(int[] steps)
        {
            var list = new List<int>();
            if (steps != null)
                foreach (int v in steps)
                    if (v >= 1 && v <= 120 && !list.Contains(v) && list.Count < 4) list.Add(v);
            if (list.Count == 0) list.AddRange(new[] { 1, 5, 10 });
            list.Sort();
            return list.ToArray();
        }

        public void Save()
        {
            try
            {
                var values = new List<KeyValuePair<string, string>>();
                foreach (var f in Fields) values.Add(new KeyValuePair<string, string>(f.Name, Serialize(f.GetValue(this))));
                Storage.WriteSection("Settings", values);
                IsFirstRun = false;
            }
            catch { }
        }

        /// <summary>Saves and tells everyone (pill, panel, hotkeys...) to pick up the change.</summary>
        public void Commit()
        {
            Clamp();
            Save();
            var h = Changed;
            if (h != null) h();
        }

        public int MinutesFor(Phase p)
        {
            return p == Phase.Focus ? FocusMinutes : p == Phase.ShortBreak ? ShortBreakMinutes : LongBreakMinutes;
        }
    }
}
