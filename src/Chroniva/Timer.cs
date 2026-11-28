using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using Microsoft.Win32; // SystemEvents only (lock/unlock); nothing is stored in the registry

namespace Chroniva
{
    /// <summary>Timer: one countdown. Pomodoro: focus and breaks in a cycle. Stopwatch: counts up.</summary>
    public enum TimerMode { Timer, Pomodoro, Stopwatch }
    public enum Phase { Focus, ShortBreak, LongBreak }
    public enum TimerState { Idle, Running, Paused, Finished }

    /// <summary>An immutable picture of the timer at one moment. Everything that draws reads from this.</summary>
    public sealed class Snapshot
    {
        public TimerMode Mode;
        public TimerState State;
        public Phase Phase;
        public TimeSpan Total;
        public TimeSpan Remaining;
        public TimeSpan Elapsed;         // stopwatch
        public TimeSpan Overtime;        // only while Finished and "keep counting" is on
        public bool CountingOvertime;
        public DateTime EndsAtLocal;
        public int CycleDone;            // focus sessions finished in the current long-break cycle
        public int CycleLength;

        public bool IsStopwatch { get { return Mode == TimerMode.Stopwatch; } }
        public bool IsBreak { get { return Mode == TimerMode.Pomodoro && Phase != Phase.Focus; } }

        public int RemainingSeconds { get { return (int)Math.Ceiling(Math.Max(0, Remaining.TotalSeconds)); } }
        public int TotalMinutes { get { return (int)Math.Round(Total.TotalMinutes); } }

        /// <summary>Countdowns: 1.0 at the start, 0.0 when done. Stopwatch: sweeps once a minute.</summary>
        public double Fraction
        {
            get
            {
                if (IsStopwatch) return State == TimerState.Idle ? 0.0 : (Elapsed.TotalSeconds % 60.0) / 60.0;
                if (State == TimerState.Idle) return 1.0;
                if (State == TimerState.Finished || Total.TotalSeconds <= 0) return 0.0;
                return Math.Max(0.0, Math.Min(1.0, Remaining.TotalSeconds / Total.TotalSeconds));
            }
        }

        /// <summary>The focus session number within the Pomodoro cycle (1-based), e.g. "2 of 4".</summary>
        public int SessionNumber
        {
            get
            {
                if (CycleLength <= 0) return 1;
                if (Phase == Phase.Focus && State == TimerState.Finished) return Math.Max(1, (CycleDone - 1) % CycleLength + 1);
                return CycleDone % CycleLength + 1;
            }
        }

        public static string Clock(int seconds)
        {
            seconds = Math.Max(0, seconds);
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", seconds / 60, seconds % 60);
        }

        /// <summary>1:05:09 from an hour up, otherwise 05:09.</summary>
        public static string LongClock(int seconds)
        {
            seconds = Math.Max(0, seconds);
            if (seconds < 3600) return Clock(seconds);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", seconds / 3600, seconds / 60 % 60, seconds % 60);
        }

        /// <summary>MM:SS, or H:MM:SS from an hour up (so 8 hours reads 8:00:00, not 480:00); +MM:SS when counting overtime.</summary>
        public string ClockText
        {
            get
            {
                if (IsStopwatch) return LongClock((int)Elapsed.TotalSeconds);
                if (State == TimerState.Finished) return CountingOvertime ? "+" + LongClock((int)Overtime.TotalSeconds) : "00:00";
                if (State == TimerState.Idle) return LongClock((int)Math.Round(Total.TotalSeconds));
                return LongClock(RemainingSeconds);
            }
        }

        public string PhaseName
        {
            get
            {
                if (Mode == TimerMode.Timer) return "Timer";
                if (Mode == TimerMode.Stopwatch) return "Stopwatch";
                return Phase == Phase.Focus ? "Focus" : Phase == Phase.ShortBreak ? "Short break" : "Long break";
            }
        }

        public string ShortPhaseName
        {
            get
            {
                if (Mode == TimerMode.Timer) return "Timer";
                if (Mode == TimerMode.Stopwatch) return "Stopwatch";
                return Phase == Phase.Focus ? "Focus" : "Break";
            }
        }
    }

    /// <summary>
    /// The timer in all three modes. Countdowns use a wall-clock deadline (never drift; a session that ends
    /// while the PC sleeps is reported on wake); the stopwatch uses its start time. Runs on the UI thread.
    /// </summary>
    public sealed class Engine : IDisposable
    {

        private readonly Settings _s;
        private readonly Stats _stats;
        private readonly SynchronizationContext _sync;
        private readonly System.Windows.Forms.Timer _tick = new System.Windows.Forms.Timer();

        private TimerMode _mode;
        private TimerState _state = TimerState.Idle;
        private Phase _phase = Phase.Focus;
        private TimeSpan _total;
        private DateTime _deadlineUtc;
        private TimeSpan _pausedRemaining;
        private DateTime _finishedAtUtc;
        private DateTime _swStartUtc;      // stopwatch: when the current run started
        private TimeSpan _swBanked;        // stopwatch: time from earlier runs (before pauses)
        private int _cycleDone;
        private bool _extension;           // "+5 min" after a session ended: counts minutes, not a new session
        private bool _pausedByLock;
        private int _lastKey = int.MinValue;

        public event Action<Snapshot> Changed;
        /// <summary>A countdown reached zero. Arguments: the finished session, and whether the next one started by itself.</summary>
        public event Action<Snapshot, bool> Finished;

        public Engine(Settings settings, Stats stats)
        {
            _s = settings;
            _stats = stats;
            _sync = SynchronizationContext.Current;
            _mode = _s.Mode;
            _total = DefaultFor(Phase.Focus);
            _tick.Interval = 250;
            _tick.Tick += delegate { Poll(); };
            SystemEvents.SessionSwitch += OnSessionSwitch;
        }

        public TimerMode Mode { get { return _mode; } }
        public TimerState State { get { return _state; } }
        public Phase Phase { get { return _phase; } }

        public TimeSpan DefaultFor(Phase p)
        {
            if (_mode == TimerMode.Timer) return TimeSpan.FromMinutes(_s.TimerMinutes);
            return TimeSpan.FromMinutes(_s.MinutesFor(p));
        }

        /// <summary>What comes after the current phase (Pomodoro: a long break every N focus sessions).</summary>
        public Phase NextPhase()
        {
            if (_mode != TimerMode.Pomodoro) return Phase.Focus;
            if (_phase != Phase.Focus) return Phase.Focus;
            int done = _cycleDone;
            if (_state != TimerState.Finished) done++; // skipping a focus session still moves the cycle along
            return done > 0 && done % _s.LongBreakEvery == 0 ? Phase.LongBreak : Phase.ShortBreak;
        }

        // ---------------------------------------------------------------- commands

        /// <summary>Switches between Timer, Pomodoro and Stopwatch. Ignored while something runs.</summary>
        public void SetMode(TimerMode m)
        {
            if (m == _mode) return;
            if (_state == TimerState.Running || _state == TimerState.Paused) return;
            LeaveFinished();
            _mode = m;
            _phase = Phase.Focus;
            _total = DefaultFor(Phase.Focus);
            _swBanked = TimeSpan.Zero;
            _state = TimerState.Idle;
            _tick.Stop();
            Raise(true);
        }

        /// <summary>Starts a countdown. From an idle stopwatch this switches to Timer.</summary>
        public void Start(Phase p, TimeSpan d)
        {
            if (d <= TimeSpan.Zero) return;
            if (_mode == TimerMode.Stopwatch)
            {
                if (_state == TimerState.Running || _state == TimerState.Paused) return;
                _mode = TimerMode.Timer;
            }
            if (_mode == TimerMode.Timer) p = Phase.Focus;
            LeaveFinished();
            _phase = p;
            _total = d;
            _deadlineUtc = DateTime.UtcNow + d;
            _state = TimerState.Running;
            _extension = false;
            _pausedByLock = false;
            _tick.Start();
            Raise(true);
        }

        /// <summary>
        /// A countdown that ends at a clock time (minutes after midnight, local). A time that already passed today
        /// means tomorrow. Returns the end time it picked.
        /// </summary>
        public DateTime StartUntil(int minuteOfDay)
        {
            var now = DateTime.Now;
            var end = now.Date.AddMinutes(((minuteOfDay % 1440) + 1440) % 1440);
            if (end <= now.AddSeconds(30)) end = end.AddDays(1);
            Start(Phase.Focus, end - now);
            return end;
        }

        /// <summary>A quick-start duration: a Timer countdown, or a Pomodoro focus session.</summary>
        public void StartMinutes(int minutes) { Start(Phase.Focus, TimeSpan.FromMinutes(minutes)); }

        /// <summary>The one-button action: start, pause, resume, or (after time's up) go again / start the next session.</summary>
        public void Primary()
        {
            switch (_state)
            {
                case TimerState.Idle:
                    if (_mode == TimerMode.Stopwatch) StartStopwatch();
                    else Start(_phase, _total);
                    break;
                case TimerState.Running: Pause(); break;
                case TimerState.Paused: Resume(); break;
                case TimerState.Finished: StartNext(); break;
            }
        }

        /// <summary>Pomodoro: the next session. Timer: the same length again.</summary>
        public void StartNext()
        {
            if (_mode == TimerMode.Stopwatch) return;
            if (_mode == TimerMode.Timer) { Start(Phase.Focus, _total); return; }
            Phase next = NextPhase();
            Start(next, DefaultFor(next));
        }

        private void StartStopwatch()
        {
            _swBanked = TimeSpan.Zero;
            _swStartUtc = DateTime.UtcNow;
            _state = TimerState.Running;
            _pausedByLock = false;
            _tick.Start();
            Raise(true);
        }

        public void Pause()
        {
            if (_state != TimerState.Running) return;
            if (_mode == TimerMode.Stopwatch) _swBanked += DateTime.UtcNow - _swStartUtc;
            else _pausedRemaining = _deadlineUtc - DateTime.UtcNow;
            _state = TimerState.Paused;
            Raise(true);
        }

        public void Resume()
        {
            if (_state != TimerState.Paused) return;
            if (_mode == TimerMode.Stopwatch) _swStartUtc = DateTime.UtcNow;
            else _deadlineUtc = DateTime.UtcNow + _pausedRemaining;
            _state = TimerState.Running;
            _pausedByLock = false;
            _tick.Start();
            Raise(true);
        }

        /// <summary>
        /// Stops. After time's up this is "dismiss": Timer gets the same length ready again, Pomodoro the next
        /// session. A stopwatch's time counts toward today.
        /// </summary>
        public void Reset()
        {
            if (_mode == TimerMode.Stopwatch)
            {
                int minutes = (int)Math.Floor(StopwatchElapsed().TotalMinutes);
                if (minutes > 0 && _state != TimerState.Idle) _stats.Add(minutes, 0);
                _swBanked = TimeSpan.Zero;
            }
            else if (_state == TimerState.Finished)
            {
                Phase next = NextPhase();
                LeaveFinished();
                if (_mode == TimerMode.Pomodoro) { _phase = next; _total = DefaultFor(next); }
            }
            _state = TimerState.Idle;
            _tick.Stop();
            Raise(true);
        }

        /// <summary>Pomodoro: moves on to the next phase without counting the current one.</summary>
        public void Skip()
        {
            if (_mode != TimerMode.Pomodoro) return;
            Phase next = NextPhase();
            if (_state != TimerState.Finished && _phase == Phase.Focus) _cycleDone++; // keep the long-break rhythm
            if (_state != TimerState.Finished && _phase == Phase.LongBreak) _cycleDone = 0;
            LeaveFinished();
            _phase = next;
            _total = DefaultFor(next);
            _state = TimerState.Idle;
            _tick.Stop();
            bool auto = next == Phase.Focus ? _s.AutoStartFocus : _s.AutoStartBreaks;
            if (auto) Start(next, _total);
            else Raise(true);
        }

        /// <summary>Pomodoro: choose Focus / Short break / Long break while nothing is running.</summary>
        public void SelectPhase(Phase p)
        {
            if (_mode != TimerMode.Pomodoro) return;
            if (_state == TimerState.Running || _state == TimerState.Paused) return;
            LeaveFinished();
            _phase = p;
            _total = DefaultFor(p);
            _state = TimerState.Idle;
            _tick.Stop();
            Raise(true);
        }

        /// <summary>Picks up a changed default length while idle.</summary>
        public void RefreshIdleLength()
        {
            if (_state != TimerState.Idle || _mode == TimerMode.Stopwatch) return;
            _total = DefaultFor(_phase);
            Raise(true);
        }

        /// <summary>Changes the length shown while idle (scroll wheel).</summary>
        public void AdjustIdle(int deltaMinutes)
        {
            if (_state != TimerState.Idle || _mode == TimerMode.Stopwatch) return;
            int m = (int)Math.Round(_total.TotalMinutes) + deltaMinutes;
            _total = TimeSpan.FromMinutes(Math.Max(1, Math.Min(600, m)));
            Raise(true);
        }

        /// <summary>Sets the length shown while idle (dragging the panel's ring, typing). 1 to 600 minutes.</summary>
        public void SetIdleMinutes(int minutes)
        {
            if (_state != TimerState.Idle || _mode == TimerMode.Stopwatch) return;
            var t = TimeSpan.FromMinutes(Math.Max(1, Math.Min(600, minutes)));
            if (t == _total) return;
            _total = t;
            Raise(false);   // called many times while dragging; an idle length isn't worth saving each time
        }

        /// <summary>Adds or removes time from a running or paused countdown (never below one minute left).</summary>
        public void Adjust(int deltaMinutes)
        {
            if (_mode == TimerMode.Stopwatch) return;
            var d = TimeSpan.FromMinutes(deltaMinutes);
            var min = TimeSpan.FromMinutes(1);
            if (_state == TimerState.Running)
            {
                var left = _deadlineUtc - DateTime.UtcNow;
                if (left + d < min) d = min - left;   // "-5" with 3 minutes left leaves one minute
                if (deltaMinutes < 0 && d >= TimeSpan.Zero) return;
                _deadlineUtc += d;
            }
            else if (_state == TimerState.Paused)
            {
                if (_pausedRemaining + d < min) d = min - _pausedRemaining;
                if (deltaMinutes < 0 && d >= TimeSpan.Zero) return;
                _pausedRemaining += d;
            }
            else return;
            _total += d;
            Raise(true);
        }

        /// <summary>"+N min": extends a countdown, starts one when idle, or extends the one that just ended.</summary>
        public void Add(int minutes)
        {
            if (_mode == TimerMode.Stopwatch) return;
            if (_state == TimerState.Running || _state == TimerState.Paused) { Adjust(minutes); return; }
            if (_state == TimerState.Finished)
            {
                Start(_phase, TimeSpan.FromMinutes(minutes));
                _extension = true;
                Save();
                return;
            }
            Start(_phase, TimeSpan.FromMinutes(minutes));
        }

        private TimeSpan StopwatchElapsed()
        {
            var e = _swBanked;
            if (_state == TimerState.Running) e += DateTime.UtcNow - _swStartUtc;
            return e < TimeSpan.Zero ? TimeSpan.Zero : e;
        }

        public Snapshot Snapshot()
        {
            var s = new Snapshot();
            s.Mode = _mode;
            s.State = _state;
            s.Phase = _phase;
            s.Total = _total;
            s.CycleDone = _cycleDone;
            s.CycleLength = _s.LongBreakEvery;
            var now = DateTime.UtcNow;
            if (_mode == TimerMode.Stopwatch)
            {
                s.Elapsed = StopwatchElapsed();
                return s;
            }
            switch (_state)
            {
                case TimerState.Running:
                    s.Remaining = _deadlineUtc - now;
                    if (s.Remaining < TimeSpan.Zero) s.Remaining = TimeSpan.Zero;
                    s.EndsAtLocal = _deadlineUtc.ToLocalTime();
                    break;
                case TimerState.Paused:
                    s.Remaining = _pausedRemaining;
                    s.EndsAtLocal = (now + _pausedRemaining).ToLocalTime();
                    break;
                case TimerState.Finished:
                    s.CountingOvertime = _s.WhenDone == WhenDone.CountUp;
                    if (s.CountingOvertime) s.Overtime = now - _finishedAtUtc;
                    if (s.Overtime < TimeSpan.Zero) s.Overtime = TimeSpan.Zero;
                    s.EndsAtLocal = _finishedAtUtc.ToLocalTime();
                    break;
                default:
                    s.Remaining = _total;
                    break;
            }
            return s;
        }

        // ---------------------------------------------------------------- internals

        private void Poll()
        {
            if (_mode != TimerMode.Stopwatch && _state == TimerState.Running && DateTime.UtcNow >= _deadlineUtc) { Complete(true); return; }
            if (KeyNow() != _lastKey) Raise(false);
        }

        /// <summary>Changes once per displayed second, so displays redraw only when something visible changed.</summary>
        private int KeyNow()
        {
            var s = Snapshot();
            if (_mode == TimerMode.Stopwatch) return _state == TimerState.Running ? (int)s.Elapsed.TotalSeconds : int.MinValue + (int)_state;
            if (_state == TimerState.Running) return s.RemainingSeconds;
            if (_state == TimerState.Finished && s.CountingOvertime) return -1 - (int)s.Overtime.TotalSeconds;
            return int.MinValue + (int)_state;
        }

        private void Complete(bool live)
        {
            Phase ended = _phase;
            int minutes = (int)Math.Round(_total.TotalMinutes);
            if (ended == Phase.Focus)
            {
                if (_extension) _stats.Add(minutes, 0);
                else
                {
                    if (_mode == TimerMode.Pomodoro) _cycleDone++;
                    _stats.Add(minutes, 1);
                }
            }
            else if (ended == Phase.LongBreak && !_extension) _cycleDone = 0;

            _state = TimerState.Finished;
            _finishedAtUtc = _deadlineUtc;
            var done = Snapshot();
            bool auto = live && _mode == TimerMode.Pomodoro && (ended == Phase.Focus ? _s.AutoStartBreaks : _s.AutoStartFocus);

            if (!auto && _s.WhenDone == WhenDone.Stop) _tick.Stop();
            if (live)
            {
                var f = Finished;
                if (f != null) f(done, auto);
            }
            if (auto) StartNext();
            else Raise(true);
        }

        /// <summary>Most overtime that counts as focus: past this, you most likely walked away.</summary>
        private const int MaxOvertimeMinutes = 60;

        /// <summary>Leaving a finished session: count its overtime minutes (up to an hour) toward today's focus time.</summary>
        private void LeaveFinished()
        {
            if (_state != TimerState.Finished) return;
            if (_phase == Phase.Focus && _s.WhenDone == WhenDone.CountUp)
            {
                int over = (int)Math.Floor((DateTime.UtcNow - _finishedAtUtc).TotalMinutes);
                if (over > 0) _stats.Add(Math.Min(over, MaxOvertimeMinutes), 0);
            }
            _state = TimerState.Idle;
        }

        private void Raise(bool stateChanged)
        {
            _lastKey = KeyNow();
            if (stateChanged) Save();
            var h = Changed;
            if (h != null) h(Snapshot());
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            SendOrPostCallback act = delegate
            {
                if (e.Reason == SessionSwitchReason.SessionLock && _s.PauseOnLock && _state == TimerState.Running)
                {
                    Pause();
                    _pausedByLock = true;
                }
                else if (e.Reason == SessionSwitchReason.SessionUnlock && _pausedByLock && _state == TimerState.Paused)
                {
                    Resume();
                }
            };
            if (_sync != null) _sync.Post(act, null); else act(null);
        }

        // ---------------------------------------------------------------- persistence

        private void Save()
        {
            try
            {
                var inv = CultureInfo.InvariantCulture;
                var v = new List<KeyValuePair<string, string>>();
                Action<string, string> put = (k, x) => v.Add(new KeyValuePair<string, string>(k, x));
                put("Mode", _mode.ToString());
                put("State", _state.ToString());
                put("Phase", _phase.ToString());
                put("Total", _total.Ticks.ToString(inv));
                put("Deadline", _deadlineUtc.Ticks.ToString(inv));
                put("PausedRemaining", _pausedRemaining.Ticks.ToString(inv));
                put("FinishedAt", _finishedAtUtc.Ticks.ToString(inv));
                put("StopwatchStart", _swStartUtc.Ticks.ToString(inv));
                put("StopwatchBanked", _swBanked.Ticks.ToString(inv));
                put("CycleDone", _cycleDone.ToString(inv));
                put("CycleDate", DateTime.Today.ToString("yyyy-MM-dd", inv));
                put("Extension", _extension ? "1" : "0");
                Storage.WriteSection("Timer", v);
            }
            catch { }
        }

        /// <summary>Brings back the session that was running when Chroniva (or Windows) closed.</summary>
        public void Restore()
        {
            try
            {
                if (!Storage.HasSection("Timer")) { Raise(false); return; }
                var k = Storage.ReadSection("Timer");
                Func<string, string, string> get = (name, fallback) => { string x; return k.TryGetValue(name, out x) ? x : fallback; };
                Func<string, long> num = name => long.Parse(get(name, "0"), CultureInfo.InvariantCulture);

                // The long-break rhythm restarts every day.
                if (get("CycleDate", "") == DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    _cycleDone = (int)num("CycleDone");

                var mode = (TimerMode)Enum.Parse(typeof(TimerMode), get("Mode", _s.Mode.ToString()));
                var phase = (Phase)Enum.Parse(typeof(Phase), get("Phase", "Focus"));
                var state = (TimerState)Enum.Parse(typeof(TimerState), get("State", "Idle"));
                var total = new TimeSpan(num("Total"));
                var deadline = new DateTime(num("Deadline"), DateTimeKind.Utc);
                var paused = new TimeSpan(num("PausedRemaining"));
                bool active = state == TimerState.Running || state == TimerState.Paused;
                bool resume = _s.RestoreTimer && active;

                // A session that was running wins; otherwise start in the mode chosen last.
                _mode = resume ? mode : _s.Mode;
                _extension = get("Extension", "0") == "1";
                _phase = _mode == TimerMode.Pomodoro && mode == TimerMode.Pomodoro && resume ? phase : Phase.Focus;
                _total = resume && total > TimeSpan.Zero ? total : DefaultFor(_phase);
                _state = TimerState.Idle;

                if (!resume) { }
                else if (_mode == TimerMode.Stopwatch)
                {
                    _swBanked = new TimeSpan(num("StopwatchBanked"));
                    _swStartUtc = new DateTime(num("StopwatchStart"), DateTimeKind.Utc);
                    _state = state;
                    if (state == TimerState.Running) _tick.Start();
                }
                else if (state == TimerState.Running)
                {
                    _deadlineUtc = deadline;
                    _state = TimerState.Running;
                    if (DateTime.UtcNow > deadline + TimeSpan.FromMinutes(10))
                    {
                        // Ended long ago: count it, but don't pop a stale notification or start a break now,
                        // and don't count the time Chroniva was closed as overtime.
                        Complete(false);
                        _finishedAtUtc = DateTime.UtcNow;
                        Reset();
                        return;
                    }
                    _tick.Start(); // a deadline that passed moments ago completes on the first tick, with a notification
                }
                else if (paused > TimeSpan.Zero)
                {
                    _pausedRemaining = paused;
                    _state = TimerState.Paused;
                }
            }
            catch { _state = TimerState.Idle; _phase = Phase.Focus; _total = DefaultFor(Phase.Focus); }
            Raise(true);
        }

        public void Dispose()
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            Save();
            _tick.Dispose();
        }
    }

    /// <summary>Completed sessions and focused minutes per day, in the [Stats] section of Chroniva.ini.</summary>
    public sealed class Stats
    {
        private readonly Dictionary<DateTime, int[]> _days = new Dictionary<DateTime, int[]>();

        public event Action Changed;

        public Stats()
        {
            try
            {
                // One line per day: 2026-11-28=sessions,minutes
                foreach (var kv in Storage.ReadSection("Stats"))
                {
                    var p = kv.Value.Split(',');
                    DateTime d;
                    if (p.Length == 2 && DateTime.TryParseExact(kv.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                        _days[d] = new[] { int.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture) };
                }
            }
            catch { }
        }

        public void Add(int minutes, int sessions)
        {
            int[] v;
            if (!_days.TryGetValue(DateTime.Today, out v)) _days[DateTime.Today] = v = new int[2];
            v[0] += sessions;
            v[1] += Math.Max(0, minutes);
            Save();
        }

        public int Sessions(DateTime day) { int[] v; return _days.TryGetValue(day.Date, out v) ? v[0] : 0; }
        public int Minutes(DateTime day) { int[] v; return _days.TryGetValue(day.Date, out v) ? v[1] : 0; }

        public int SessionsSince(DateTime first)
        {
            int n = 0;
            foreach (var kv in _days) if (kv.Key >= first.Date) n += kv.Value[0];
            return n;
        }

        public int MinutesSince(DateTime first)
        {
            int n = 0;
            foreach (var kv in _days) if (kv.Key >= first.Date) n += kv.Value[1];
            return n;
        }

        public void Clear()
        {
            _days.Clear();
            Save();
        }

        private void Save()
        {
            try
            {
                var rows = new List<KeyValuePair<string, string>>();
                var cutoff = DateTime.Today.AddDays(-400);
                foreach (var kv in _days)
                    if (kv.Key >= cutoff)
                        rows.Add(new KeyValuePair<string, string>(kv.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), kv.Value[0] + "," + kv.Value[1]));
                rows.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                Storage.WriteSection("Stats", rows);
            }
            catch { }
            var h = Changed;
            if (h != null) h();
        }

        public static string FormatMinutes(int m)
        {
            if (m < 60) return m + " min";
            return (m / 60) + " h" + (m % 60 == 0 ? "" : " " + (m % 60) + " min");
        }
    }
}
