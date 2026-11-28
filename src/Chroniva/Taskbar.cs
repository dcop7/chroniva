using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

namespace Chroniva
{
    /// <summary>Where one pill should be, in screen pixels. Immutable; swapped atomically between threads.</summary>
    public sealed class Placement
    {
        public IntPtr Tray;
        public Native.RECT TrayRect;
        public Native.RECT Target;
        public bool Visible;
        public bool Primary;
        public string Monitor = "";   // e.g. \\.\DISPLAY2
        public string Mode = "";
        public string Reason = "";
        public string Neighbours = "";
        public uint Dpi = 96;

        public bool SameAs(Placement o)
        {
            return o != null && o.Tray == Tray && o.Visible == Visible && o.Reason == Reason && o.Mode == Mode &&
                   o.Target.Left == Target.Left && o.Target.Top == Target.Top && o.Target.Right == Target.Right && o.Target.Bottom == Target.Bottom &&
                   o.TrayRect.Left == TrayRect.Left && o.TrayRect.Top == TrayRect.Top && o.TrayRect.Right == TrayRect.Right && o.Dpi == Dpi;
        }
    }

    /// <summary>
    /// Finds free space on the taskbars: the main one (Shell_TrayWnd) and, when Windows shows the taskbar on
    /// every display, the others (Shell_SecondaryTrayWnd). Runs on its own background (MTA) thread: querying
    /// Explorer through UI Automation from a UI thread can deadlock Explorer. Window geometry (tray, other
    /// widgets) comes from HWNDs; the app buttons, the search box and the clock come from UI Automation.
    /// </summary>
    public sealed class TaskbarLocator : IDisposable
    {
        private static readonly HashSet<string> KnownChildren = new HashSet<string>
        {
            "TrayNotifyWnd", "ReBarWindow32", "Start", "TrayDummySearchControl", "MSTaskSwWClass", "MSTaskListWClass",
            "Windows.UI.Composition.DesktopWindowContentBridge", "Windows.UI.Input.InputSite.WindowClass",
            "TrayShowDesktopButtonWClass", "WorkerW", "ClockButton",
        };

        /// <summary>What UI Automation found on one taskbar (refreshed about once a second).</summary>
        private sealed class TrayInfo
        {
            public AutomationElement Frame;
            public int AppsLeft, AppsRight, LeftLimit, RightObstacle, ClockLeft;
            public Native.RECT? Search;
            public DateTime NextUia = DateTime.MinValue;
        }

        private readonly Thread _thread;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly Func<IntPtr, bool> _isOwn;
        private readonly Dictionary<IntPtr, TrayInfo> _trays = new Dictionary<IntPtr, TrayInfo>();
        private volatile bool _stop;
        private volatile Placement _current;
        private volatile Placement[] _all = new Placement[0];

        // Requested shape (set from the UI thread).
        private volatile PlaceMode _mode;
        private volatile int _offset, _widthLogical = 108;
        private volatile bool _hidden, _square;
        private double _heightFrac = 0.66;
        private volatile MonitorMode _monitors = MonitorMode.Primary;
        private volatile string _monitorName = "";

        public long LastUiaMs;
        public volatile string LastError;

        /// <summary>Raised on the locator thread whenever any placement changes.</summary>
        public event Action<Placement[]> Changed;

        public TaskbarLocator(Func<IntPtr, bool> isOwnWindow)
        {
            _isOwn = isOwnWindow;
            _thread = new Thread(Loop) { IsBackground = true, Name = "Chroniva taskbar locator" };
            _thread.SetApartmentState(ApartmentState.MTA);
        }

        /// <summary>The main display's placement (or the only one in use).</summary>
        public Placement Current { get { return _current; } }

        /// <summary>One placement per taskbar in use.</summary>
        public Placement[] All { get { return _all; } }

        /// <param name="widthLogical">Pill width at 100% scaling; 0 makes a round, icon-only pill.</param>
        public void Configure(PlaceMode mode, int offsetLogical, double heightFrac, int widthLogical, bool hidden, MonitorMode monitors, string monitorName)
        {
            monitorName = monitorName ?? "";
            bool changed = mode != _mode || offsetLogical != _offset || Math.Abs(heightFrac - _heightFrac) > 0.001 ||
                           (widthLogical == 0) != _square || (widthLogical != 0 && widthLogical != _widthLogical) || hidden != _hidden ||
                           monitors != _monitors || monitorName != _monitorName;
            _mode = mode;
            _offset = offsetLogical;
            _heightFrac = heightFrac;
            _square = widthLogical == 0;
            if (widthLogical != 0) _widthLogical = widthLogical;
            _hidden = hidden;
            _monitors = monitors;
            _monitorName = monitorName;
            if (changed) Kick();
        }

        public void Start() { _thread.Start(); }

        /// <summary>Re-measure now (Explorer restarted, settings changed...).</summary>
        public void Kick()
        {
            lock (_trays) foreach (var t in _trays.Values) t.NextUia = DateTime.MinValue;
            _wake.Set();
        }

        private void Loop()
        {
            while (!_stop)
            {
                try
                {
                    var list = MeasureAll();
                    if (!Same(list, _all))
                    {
                        _all = list;
                        Placement main = null;
                        foreach (var p in list) if (p.Primary) main = p;
                        _current = main ?? (list.Length > 0 ? list[0] : null);
                        var h = Changed;
                        if (h != null) h(list);
                    }
                    LastError = null;
                }
                catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; lock (_trays) _trays.Clear(); }
                _wake.WaitOne(400);
            }
        }

        private static bool Same(Placement[] a, Placement[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (!a[i].SameAs(b[i])) return false;
            return true;
        }

        /// <summary>The taskbars to use, main one first, according to the Displays setting.</summary>
        private Placement[] MeasureAll()
        {
            var trays = new List<IntPtr>();
            IntPtr main = Native.FindWindow("Shell_TrayWnd", null);
            if (main != IntPtr.Zero) trays.Add(main);
            IntPtr sec = IntPtr.Zero;
            while ((sec = Native.FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                if (Native.IsWindowVisible(sec)) trays.Add(sec);

            var chosen = new List<IntPtr>();
            switch (_monitors)
            {
                case MonitorMode.All: chosen.AddRange(trays); break;
                case MonitorMode.One:
                    foreach (var t in trays) if (string.Equals(MonitorOf(t), _monitorName, StringComparison.OrdinalIgnoreCase)) chosen.Add(t);
                    if (chosen.Count == 0 && main != IntPtr.Zero) chosen.Add(main);   // that display isn't connected: use the main one
                    break;
                default: if (main != IntPtr.Zero) chosen.Add(main); break;
            }

            var result = new List<Placement>();
            if (chosen.Count == 0)
            {
                var none = new Placement { Reason = "Taskbar not found (Explorer is restarting?)", Primary = true };
                result.Add(none);
            }
            foreach (var t in chosen) result.Add(Measure(t, t == main));

            lock (_trays)   // forget taskbars that went away
            {
                var gone = new List<IntPtr>();
                foreach (var k in _trays.Keys) if (!chosen.Contains(k)) gone.Add(k);
                foreach (var k in gone) _trays.Remove(k);
            }
            return result.ToArray();
        }

        public static string MonitorOf(IntPtr tray)
        {
            try { return Screen.FromHandle(tray).DeviceName; } catch { return ""; }
        }

        private Placement Measure(IntPtr tray, bool primary)
        {
            var p = new Placement { Tray = tray, Primary = primary, Monitor = MonitorOf(tray) };
            Native.GetWindowRect(p.Tray, out p.TrayRect);
            p.Dpi = Native.GetDpiForWindow(p.Tray);
            if (p.Dpi == 0) p.Dpi = 96;
            double scale = p.Dpi / 96.0;
            var tr = p.TrayRect;

            if (tr.Width < tr.Height) { p.Reason = "Vertical taskbars aren't supported"; return p; }

            TrayInfo info;
            lock (_trays) if (!_trays.TryGetValue(tray, out info)) _trays[tray] = info = new TrayInfo();

            if (_hidden) { p.Reason = "Hidden while idle"; p.Mode = "hidden"; return p; }

            // App buttons, the search box and (on other displays) the clock are XAML: UI Automation, ~1/s.
            if (DateTime.UtcNow >= info.NextUia)
            {
                ReadUia(tray, tr, info);
                info.NextUia = DateTime.UtcNow.AddMilliseconds(900);
            }

            // Notification area (main taskbar) or clock (other taskbars): its left edge.
            int trayLeft = tr.Right;
            IntPtr notify = Native.FindWindowEx(p.Tray, IntPtr.Zero, "TrayNotifyWnd", null);
            Native.RECT nr;
            if (notify != IntPtr.Zero && Native.GetWindowRect(notify, out nr) && nr.Width > 0) trayLeft = nr.Left;
            else if (info.ClockLeft > 0) trayLeft = info.ClockLeft;
            else if (!primary) trayLeft = tr.Right - (int)Math.Round(16 * scale);

            // Other apps' windows inside the taskbar (WidBar, TrafficMonitor...): never cover them.
            int obstacleLeft = trayLeft;
            var neighbours = new List<string>();
            IntPtr child = IntPtr.Zero;
            while ((child = Native.FindWindowEx(p.Tray, child, null, null)) != IntPtr.Zero)
            {
                if (_isOwn(child) || !Native.IsWindowVisible(child)) continue;
                string cls = Native.ClassOf(child);
                if (KnownChildren.Contains(cls)) continue;
                Native.RECT cr;
                if (!Native.GetWindowRect(child, out cr) || cr.Width <= 0 || cr.Width > tr.Width / 2) continue;
                neighbours.Add(cls + " @" + cr.Left);
                if (cr.Left < obstacleLeft && cr.Right <= trayLeft + 4 && cr.Left > tr.Left + tr.Width / 2) obstacleLeft = cr.Left;
            }
            p.Neighbours = neighbours.Count == 0 ? "none" : string.Join(", ", neighbours.ToArray());

            int h = (int)Math.Round(tr.Height * _heightFrac);
            int w = _square ? h : (int)Math.Round(_widthLogical * scale);
            int gap = (int)Math.Round(8 * scale);
            int off = (int)Math.Round(_offset * scale);
            int top = tr.Top + (tr.Height - h) / 2;
            int limitRight = Math.Min(Math.Min(trayLeft, obstacleLeft), info.RightObstacle > 0 ? info.RightObstacle : int.MaxValue) - gap;
            int appsRight = Math.Max(info.AppsRight, tr.Left);
            int appsLeft = info.AppsLeft > 0 ? info.AppsLeft : appsRight;
            int leftLimit = Math.Max(tr.Left, info.LeftLimit);

            PlaceMode mode = _mode;
            bool searchUsable = info.Search.HasValue && info.Search.Value.Width >= 100 * scale;
            if (mode == PlaceMode.Auto) mode = searchUsable ? PlaceMode.SearchBox : PlaceMode.NextToTray;
            if (mode == PlaceMode.SearchBox && !searchUsable && !primary) mode = PlaceMode.NextToTray;   // other taskbars have no search box
            p.Mode = Describe(mode) + (_mode == PlaceMode.Auto ? " (automatic)" : "");

            switch (mode)
            {
                case PlaceMode.SearchBox:
                    if (!searchUsable) { p.Reason = "The search box is hidden. Show it as a box in Settings › Personalization › Taskbar."; return p; }
                    var sr = info.Search.Value;
                    int sh = Math.Min(h, sr.Height);
                    int sw = _square ? sh : Math.Min(w, sr.Width);
                    p.Target = Rect(sr.Left + (sr.Width - sw) / 2 + off, sr.Top + (sr.Height - sh) / 2, sw, sh);
                    break;
                case PlaceMode.AfterApps:
                    p.Target = Rect(appsRight + gap + off, top, w, h);
                    if (p.Target.Right > limitRight) { p.Reason = "No free space after the app icons"; return p; }
                    break;
                case PlaceMode.LeftSide:
                    p.Target = Rect(leftLimit + gap + off, top, w, h);
                    if (p.Target.Right > appsLeft - gap) { p.Reason = "No free space left of the app icons (is the taskbar left-aligned?)"; return p; }
                    break;
                default:
                    p.Target = Rect(limitRight - w + off, top, w, h);
                    if (p.Target.Left < appsRight + gap) { p.Reason = "No free space next to the system tray"; return p; }
                    break;
            }
            if (p.Target.Left < tr.Left || p.Target.Right > tr.Right) { p.Reason = "The nudge pushes it off the taskbar"; return p; }
            p.Visible = true;
            p.Reason = "ok";
            return p;
        }

        public static string Describe(PlaceMode m)
        {
            switch (m)
            {
                case PlaceMode.NextToTray: return "next to the system tray";
                case PlaceMode.AfterApps: return "after the app icons";
                case PlaceMode.LeftSide: return "left side";
                case PlaceMode.SearchBox: return "over the search box";
                default: return "automatic";
            }
        }

        private void ReadUia(IntPtr tray, Native.RECT tr, TrayInfo info)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                if (info.Frame == null)
                {
                    var root = AutomationElement.FromHandle(tray);
                    info.Frame = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "TaskbarFrame"));
                }
                int left = int.MaxValue, right = 0, leftLimit = 0, rightObstacle = 0, clockLeft = int.MaxValue;
                Native.RECT? search = null;
                int middle = tr.Left + tr.Width / 2;
                if (info.Frame != null)
                {
                    foreach (AutomationElement e in info.Frame.FindAll(TreeScope.Descendants, Condition.TrueCondition))
                    {
                        var c = e.Current;
                        var b = c.BoundingRectangle;
                        if (b.IsEmpty || b.Width <= 0) continue;
                        int bl = (int)b.X, br = (int)(b.X + b.Width);
                        if (c.ClassName != null && c.ClassName.StartsWith("SystemTray."))
                        {
                            // The clock and tray icons: on other displays this is the only "tray" there is.
                            if (bl > middle) clockLeft = Math.Min(clockLeft, bl);
                            continue;
                        }
                        string id = c.AutomationId;
                        if (id == "SearchButton" || id == "SearchBoxButton")
                            search = Rect(bl, (int)b.Y, (int)b.Width, (int)b.Height);
                        if (id == "WidgetsButton")
                        {
                            // The weather widget sits at the far left (centred taskbar) or near the tray (left-aligned).
                            if ((bl + br) / 2 < middle) leftLimit = Math.Max(leftLimit, br);
                            else rightObstacle = rightObstacle == 0 ? bl : Math.Min(rightObstacle, bl);
                            continue;
                        }
                        bool isButton = c.ClassName == "Taskbar.TaskListButtonAutomationPeer" || id == "StartButton" ||
                                        id == "SearchButton" || id == "SearchBoxButton" || id == "TaskViewButton";
                        if (isButton)
                        {
                            right = Math.Max(right, br);
                            left = Math.Min(left, bl);
                        }
                    }
                }
                info.AppsRight = right;
                info.AppsLeft = left == int.MaxValue ? 0 : left;
                info.LeftLimit = leftLimit;
                info.RightObstacle = rightObstacle;
                info.ClockLeft = clockLeft == int.MaxValue ? 0 : clockLeft;
                info.Search = search;
            }
            catch (ElementNotAvailableException) { info.Frame = null; }
            LastUiaMs = sw.ElapsedMilliseconds;
        }

        private static Native.RECT Rect(int x, int y, int w, int h)
        {
            var r = new Native.RECT();
            r.Left = x; r.Top = y; r.Right = x + w; r.Bottom = y + h;
            return r;
        }

        public void Dispose()
        {
            _stop = true;
            _wake.Set();
        }
    }
}
