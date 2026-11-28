using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Chroniva
{
    /// <summary>
    /// Owns the pills (one child window per taskbar in use) on a dedicated thread. The pill shares input processing
    /// with Explorer's taskbar thread; its own thread means a busy settings window can never freeze the taskbar.
    /// </summary>
    public sealed class PillHost : IDisposable
    {
        private const int MsgRefresh = Native.WM_APP + 1, MsgPlace = Native.WM_APP + 2, MsgQuit = Native.WM_APP + 3, MsgReattach = Native.WM_APP + 4;

        private readonly Thread _thread;
        private readonly ManualResetEvent _ready = new ManualResetEvent(false);
        private Controller _controller;
        private readonly System.Collections.Generic.Dictionary<IntPtr, PillWindow> _pills = new System.Collections.Generic.Dictionary<IntPtr, PillWindow>();
        private volatile IntPtr[] _handles = new IntPtr[0];
        private volatile PillModel _model;
        private volatile Placement[] _places = new Placement[0];
        private volatile Placement _active;   // the pill used last (clicked or pointed at)

        public volatile string LastError;
        public volatile int Creates;
        /// <summary>True when per-pixel alpha works; false when the pill fell back to opaque drawing.</summary>
        public volatile bool PerPixelAlpha = true;

        /// <summary>Raised on the pill thread.</summary>
        public event Action<PillZone, MouseButtons> Clicked;
        /// <summary>Raised on the pill thread with +1 (up) or -1 (down) per notch.</summary>
        public event Action<int> Wheeled;
        /// <summary>Raised on the pill thread when the mouse moves to another part of the pill (None when it leaves).</summary>
        public event Action<PillZone> HoverChanged;

        public PillHost()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "Chroniva pill" };
            _thread.SetApartmentState(ApartmentState.STA);
        }

        public void Start()
        {
            _thread.Start();
            _ready.WaitOne(3000);
        }

        /// <summary>True for one of our pill windows (so the locator doesn't avoid them).</summary>
        public bool IsOwn(IntPtr h) { return Array.IndexOf(_handles, h) >= 0; }

        /// <summary>The main display's pill handle, for diagnostics.</summary>
        public IntPtr Handle { get { var h = _handles; return h.Length > 0 ? h[0] : IntPtr.Zero; } }

        /// <summary>
        /// The pill to open the panel or pop-up from: the one used last, else the main display's one.
        /// Null when no pill is showing.
        /// </summary>
        public Placement ActivePlacement
        {
            get
            {
                var places = _places;
                var a = _active;
                if (a != null) foreach (var p in places) if (p.Tray == a.Tray && p.Visible) return p;
                foreach (var p in places) if (p.Visible && p.Primary) return p;
                foreach (var p in places) if (p.Visible) return p;
                return null;
            }
        }

        public void SetModel(PillModel m) { _model = m; Post(MsgRefresh); }
        public void SetPlacements(Placement[] p) { _places = p ?? new Placement[0]; Post(MsgPlace); }
        public void Reattach() { Post(MsgReattach); }

        private void Post(int msg)
        {
            var c = _controller;
            if (c != null && c.Handle != IntPtr.Zero) Native.PostMessage(c.Handle, msg, IntPtr.Zero, IntPtr.Zero);
        }

        private void Run()
        {
            _controller = new Controller(this);
            _controller.CreateHandle(new CreateParams { Caption = "Chroniva pill controller", Parent = Native.HWND_MESSAGE });
            _ready.Set();
            Application.Run();
            DestroyAll();
            _controller.DestroyHandle();
        }

        private void OnMessage(int msg)
        {
            switch (msg)
            {
                case MsgRefresh: foreach (var w in _pills.Values) w.Render(); break;
                case MsgPlace: ApplyPlacements(); break;
                case MsgReattach: DestroyAll(); ApplyPlacements(); break;
                case MsgQuit: Application.ExitThread(); break;
            }
        }

        private void ApplyPlacements()
        {
            var places = _places;
            var keep = new System.Collections.Generic.HashSet<IntPtr>();
            foreach (var p in places)
            {
                if (p.Tray == IntPtr.Zero) continue;
                keep.Add(p.Tray);
                PillWindow w;
                _pills.TryGetValue(p.Tray, out w);
                if (!p.Visible) { if (w != null) w.Hide(); continue; }
                // Explorer restarted, or our window died with the old taskbar.
                if (w != null && (!Native.IsWindow(w.Handle) || !Native.IsWindow(p.Tray))) { Destroy(p.Tray); w = null; }

                int x = p.Target.Left - p.TrayRect.Left, y = p.Target.Top - p.TrayRect.Top;
                int wd = p.Target.Width, ht = p.Target.Height;
                if (w == null)
                {
                    try
                    {
                        w = new PillWindow(this);
                        w.Create(p.Tray, x, y, wd, ht);
                        _pills[p.Tray] = w;
                        Creates++;
                        LastError = null;
                    }
                    catch (Exception ex)
                    {
                        LastError = "Couldn't create the pill: " + ex.Message;
                        continue;
                    }
                }
                w.Place = p;
                w.Move(x, y, wd, ht);
            }
            var gone = new System.Collections.Generic.List<IntPtr>();
            foreach (var k in _pills.Keys) if (!keep.Contains(k)) gone.Add(k);
            foreach (var k in gone) Destroy(k);
            UpdateHandles();
        }

        private void UpdateHandles()
        {
            var list = new System.Collections.Generic.List<IntPtr>();
            foreach (var p in _places)
            {
                PillWindow w;
                if (_pills.TryGetValue(p.Tray, out w) && w.Handle != IntPtr.Zero) { if (p.Primary) list.Insert(0, w.Handle); else list.Add(w.Handle); }
            }
            _handles = list.ToArray();
        }

        private void Destroy(IntPtr tray)
        {
            PillWindow w;
            if (!_pills.TryGetValue(tray, out w)) return;
            try { w.DestroyHandle(); } catch { }
            _pills.Remove(tray);
        }

        private void DestroyAll()
        {
            foreach (var w in _pills.Values) try { w.DestroyHandle(); } catch { }
            _pills.Clear();
            _handles = new IntPtr[0];
        }

        private void RaiseClick(PillWindow w, PillZone z, MouseButtons b) { _active = w.Place; var h = Clicked; if (h != null) h(z, b); }
        private void RaiseWheel(PillWindow w, int d) { _active = w.Place; var h = Wheeled; if (h != null) h(d); }
        private void RaiseHover(PillWindow w, PillZone z) { if (z != PillZone.None) _active = w.Place; var h = HoverChanged; if (h != null) h(z); }

        public void Dispose()
        {
            Post(MsgQuit);
            _thread.Join(1500);
        }

        private sealed class Controller : NativeWindow
        {
            private readonly PillHost _host;
            public Controller(PillHost host) { _host = host; }
            protected override void WndProc(ref Message m)
            {
                if (m.Msg >= MsgRefresh && m.Msg <= MsgReattach) { _host.OnMessage(m.Msg); return; }
                base.WndProc(ref m);
            }
        }

        // ------------------------------------------------------------------ the pill window

        private sealed class PillWindow : NativeWindow
        {
            private static readonly IntPtr FrameTimer = new IntPtr(1);
            private readonly TextAnimator _text = new TextAnimator();

            private readonly PillHost _host;
            private PillZone _hover = PillZone.None;
            private bool _tracking, _timerOn, _shown;
            private int _w, _h;
            private int _wheelRemainder;
            public IntPtr Parent;
            public Placement Place;

            public PillWindow(PillHost host) { _host = host; }

            public void Create(IntPtr tray, int x, int y, int w, int h)
            {
                var cp = new CreateParams
                {
                    Caption = "Chroniva",
                    Parent = tray,
                    X = x, Y = y, Width = w, Height = h,
                    Style = Native.WS_CHILD | Native.WS_CLIPSIBLINGS,
                    ExStyle = Native.WS_EX_NOACTIVATE | Native.WS_EX_LAYERED,
                };
                CreateHandle(cp);
                if (Handle == IntPtr.Zero) throw new Win32Exception();
                Parent = tray;
                // Toggling the layered style re-binds the composition surface, which keeps the child drawn above
                // the taskbar's XAML content, also after the Start menu opens (IsleBar's finding).
                int ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
                Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, ex & ~Native.WS_EX_LAYERED);
                Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, ex | Native.WS_EX_LAYERED);
                if (!_host.PerPixelAlpha) Native.SetLayeredWindowAttributes(Handle, 0, 255, Native.LWA_ALPHA);
                _w = _h = 0;
                _shown = false;
            }

            public void Hide()
            {
                if (!_shown) return;
                Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_HIDEWINDOW | Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                _shown = false;
            }

            public void Move(int x, int y, int w, int h)
            {
                bool resized = w != _w || h != _h;
                _w = w; _h = h;
                if (resized) Render(); // draw at the new size before showing it
                Native.SetWindowPos(Handle, Native.HWND_TOP, x, y, w, h, Native.SWP_SHOWWINDOW | Native.SWP_NOACTIVATE);
                _shown = true;
                if (resized && !_host.PerPixelAlpha)
                {
                    var pm = _host._model; int rd = pm != null ? (int)(pm.Radius(h) * 2) : h;
                    IntPtr rgn = Native.CreateRoundRectRgn(0, 0, w + 1, h + 1, rd, rd);
                    Native.SetWindowRgn(Handle, rgn, true); // the window owns the region now
                }
                if (!resized) Render();
            }

            public void Render()
            {
                var m = _host._model;
                if (m == null || _w <= 0 || _h <= 0 || Handle == IntPtr.Zero) return;

                if (_host.PerPixelAlpha)
                {
                    if (!RenderLayered(m))
                    {
                        // Windows refused per-pixel alpha for a child window: switch to opaque drawing for good.
                        _host.PerPixelAlpha = false;
                        Native.SetLayeredWindowAttributes(Handle, 0, 255, Native.LWA_ALPHA);
                        int d = (int)(m.Radius(_h) * 2);
                        Native.SetWindowRgn(Handle, Native.CreateRoundRectRgn(0, 0, _w + 1, _h + 1, d, d), true);
                        Native.InvalidateRect(Handle, IntPtr.Zero, false);
                    }
                }
                else Native.InvalidateRect(Handle, IntPtr.Zero, false);

                // Digit animations and the time's-up effect need frames; everything else redraws once a second.
                bool frames = m.Pulsing || _text.Busy;
                if (frames && !_timerOn) { Native.SetTimer(Handle, FrameTimer, 16, IntPtr.Zero); _timerOn = true; }
                else if (!frames && _timerOn) { Native.KillTimer(Handle, FrameTimer); _timerOn = false; }
            }

            private bool RenderLayered(PillModel m)
            {
                IntPtr screen = Native.GetDC(IntPtr.Zero);
                IntPtr mem = Native.CreateCompatibleDC(screen);
                var bi = new Native.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER)),
                    biWidth = _w, biHeight = -_h, biPlanes = 1, biBitCount = 32,
                };
                IntPtr bits;
                IntPtr dib = Native.CreateDIBSection(screen, ref bi, 0, out bits, IntPtr.Zero, 0);
                IntPtr old = Native.SelectObject(mem, dib);
                try
                {
                    // Draw straight into the DIB: premultiplied BGRA is exactly what UpdateLayeredWindow wants.
                    using (var bmp = new Bitmap(_w, _h, _w * 4, PixelFormat.Format32bppPArgb, bits))
                    using (var g = Graphics.FromImage(bmp))
                        PillArt.Draw(g, _w, _h, m, _hover, _text);

                    var size = new Native.SIZE { cx = _w, cy = _h };
                    var src = new Native.POINT();
                    var blend = new Native.BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                    if (!Native.UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref size, mem, ref src, 0, ref blend, Native.ULW_ALPHA))
                    {
                        _host.LastError = "UpdateLayeredWindow failed (" + Marshal.GetLastWin32Error() + "), using opaque drawing";
                        return false;
                    }
                    return true;
                }
                catch (Exception ex) { _host.LastError = "draw: " + ex.Message; return true; }
                finally
                {
                    Native.SelectObject(mem, old);
                    Native.DeleteObject(dib);
                    Native.DeleteDC(mem);
                    Native.ReleaseDC(IntPtr.Zero, screen);
                }
            }

            /// <summary>Fallback when per-pixel alpha isn't available: opaque, clipped to a rounded region.</summary>
            private void PaintOpaque()
            {
                Native.PAINTSTRUCT ps;
                IntPtr hdc = Native.BeginPaint(Handle, out ps);
                try
                {
                    var m = _host._model;
                    if (m == null || _w <= 0) return;
                    using (var bmp = new Bitmap(_w, _h, PixelFormat.Format32bppPArgb))
                    {
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.Clear(m.P.Dark ? Color.FromArgb(28, 28, 28) : Color.FromArgb(238, 238, 238));
                            using (var layer = new Bitmap(_w, _h, PixelFormat.Format32bppPArgb))
                            {
                                using (var lg = Graphics.FromImage(layer)) PillArt.Draw(lg, _w, _h, m, _hover, _text);
                                g.DrawImageUnscaled(layer, 0, 0);
                            }
                        }
                        using (var screen = Graphics.FromHdc(hdc)) screen.DrawImageUnscaled(bmp, 0, 0);
                    }
                }
                catch (Exception ex) { _host.LastError = "paint: " + ex.Message; }
                finally { Native.EndPaint(Handle, ref ps); }
                if (_text.Busy && !_timerOn) { Native.SetTimer(Handle, FrameTimer, 16, IntPtr.Zero); _timerOn = true; }
            }

            private PillZone ZoneAt(IntPtr lParam)
            {
                var m = _host._model;
                var pt = new Point(Native.LoWord(lParam), Native.HiWord(lParam));
                return PillArt.HitTest(_w, _h, m, pt);
            }

            protected override void WndProc(ref Message m)
            {
                switch (m.Msg)
                {
                    case Native.WM_PAINT:
                        if (_host.PerPixelAlpha) break;
                        PaintOpaque();
                        return;
                    case Native.WM_ERASEBKGND: m.Result = (IntPtr)1; return;
                    case Native.WM_MOUSEACTIVATE: m.Result = (IntPtr)Native.MA_NOACTIVATE; return;
                    case Native.WM_SETCURSOR:
                        Native.SetCursor(Native.LoadCursor(IntPtr.Zero, Native.IDC_HAND));
                        m.Result = (IntPtr)1;
                        return;
                    case Native.WM_TIMER:
                        if (m.WParam == FrameTimer) { Render(); return; }
                        break;
                    case Native.WM_MOUSEMOVE:
                    {
                        if (!_tracking)
                        {
                            _tracking = true;
                            var t = new Native.TRACKMOUSEEVENT { dwFlags = Native.TME_LEAVE, hwndTrack = Handle };
                            t.cbSize = (uint)Marshal.SizeOf(typeof(Native.TRACKMOUSEEVENT));
                            Native.TrackMouseEvent(ref t);
                        }
                        var z = ZoneAt(m.LParam);
                        if (z != _hover) { _hover = z; Render(); _host.RaiseHover(this, z); }
                        break;
                    }
                    case Native.WM_MOUSELEAVE:
                        _tracking = false;
                        _hover = PillZone.None;
                        Render();
                        _host.RaiseHover(this, PillZone.None);
                        break;
                    case Native.WM_LBUTTONUP: _host.RaiseClick(this, ZoneAt(m.LParam), MouseButtons.Left); return;
                    case Native.WM_RBUTTONUP: _host.RaiseClick(this, ZoneAt(m.LParam), MouseButtons.Right); return;
                    case Native.WM_MBUTTONUP: _host.RaiseClick(this, ZoneAt(m.LParam), MouseButtons.Middle); return;
                    case Native.WM_MOUSEWHEEL:
                    {
                        _wheelRemainder += Native.HiWord(m.WParam);
                        while (Math.Abs(_wheelRemainder) >= 120)
                        {
                            int dir = Math.Sign(_wheelRemainder);
                            _wheelRemainder -= dir * 120;
                            _host.RaiseWheel(this, dir);
                        }
                        m.Result = IntPtr.Zero;
                        return;
                    }
                }
                base.WndProc(ref m);
            }
        }
    }
}
