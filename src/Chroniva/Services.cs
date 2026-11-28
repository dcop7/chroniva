using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Chroniva
{
    /// <summary>
    /// Toast notifications without the registry. Windows only shows notifications from an unpackaged app
    /// when a Start menu shortcut carries its AppUserModelID, so Chroniva keeps one there while
    /// notifications are on. Button clicks come back through the Activated event while Chroniva runs.
    /// </summary>
    public static class Notifier
    {
        public const string Aumid = "Chroniva.Timer";

        private static ToastNotification _current; // keeps the Activated handler alive

        /// <summary>Creates (or refreshes, if the exe moved) the Start menu shortcut, or removes it.</summary>
        public static void Sync(bool enabled)
        {
            string path = Shortcut.StartMenuPath;
            if (!enabled) { Shortcut.Delete(path); return; }
            if (Shortcut.Describe(path) == App.Exe + "|") return;
            Shortcut.Create(path, App.Exe, "", "Focus timer in the taskbar", Aumid);
        }

        public static bool Ready { get { return File.Exists(Shortcut.StartMenuPath); } }

        /// <summary>
        /// Shows a toast. Buttons are (label, command) pairs; a click runs the command through
        /// <paramref name="onCommand"/> (on a background thread). Returns null, or the error.
        /// </summary>
        public static string Show(string title, string body, bool persistent, Action<string> onCommand, params string[][] buttons)
        {
            try
            {
                if (!Ready) Sync(true);
                string scenario = persistent ? " scenario=\"reminder\"" : "";
                var xml = new StringBuilder();
                xml.Append("<toast launch=\"open\"" + scenario + ">");
                xml.Append("<visual><binding template=\"ToastGeneric\">");
                xml.Append("<text>" + SecurityElement.Escape(title) + "</text>");
                xml.Append("<text>" + SecurityElement.Escape(body) + "</text>");
                xml.Append("</binding></visual>");
                if (buttons.Length > 0)
                {
                    xml.Append("<actions>");
                    foreach (var b in buttons)
                        xml.Append("<action content=\"" + SecurityElement.Escape(b[0]) + "\" activationType=\"foreground\" arguments=\"" + SecurityElement.Escape(b[1]) + "\"/>");
                    xml.Append("</actions>");
                }
                xml.Append("<audio silent=\"true\"/>"); // Chroniva plays its own sound, with or without a notification
                xml.Append("</toast>");

                var doc = new XmlDocument();
                doc.LoadXml(xml.ToString());
                var toast = new ToastNotification(doc) { Tag = "session", Group = "chroniva" };
                toast.Activated += (sender, args) =>
                {
                    var a = args as ToastActivatedEventArgs;
                    if (onCommand != null) onCommand(a != null && !string.IsNullOrEmpty(a.Arguments) ? a.Arguments : "open");
                };
                _current = toast;
                ToastNotificationManager.CreateToastNotifier(Aumid).Show(toast);
                return null;
            }
            catch (Exception ex)
            {
                System.Media.SystemSounds.Exclamation.Play();
                return ex.GetType().Name + " 0x" + ex.HResult.ToString("X8") + ": " + ex.Message;
            }
        }

        /// <summary>Removes our toast from the notification centre (e.g. after the next session started from the pill).</summary>
        public static void Withdraw()
        {
            try { ToastNotificationManager.History.Remove("session", "chroniva", Aumid); } catch { }
        }

        public static void Uninstall()
        {
            try { ToastNotificationManager.History.Clear(Aumid); } catch { }
            Shortcut.Delete(Shortcut.StartMenuPath);
        }
    }

    /// <summary>Start with Windows: a shortcut in the user's Startup folder (no registry, no admin rights).</summary>
    public static class Autostart
    {
        public static bool IsEnabled { get { return File.Exists(Shortcut.StartupPath); } }

        public static void Set(bool on)
        {
            if (on) Shortcut.Create(Shortcut.StartupPath, App.Exe, "--background", "Starts Chroniva in the taskbar", null);
            else Shortcut.Delete(Shortcut.StartupPath);
        }

        /// <summary>If Chroniva was moved, points the existing Startup shortcut at the new location.</summary>
        public static void Refresh()
        {
            if (IsEnabled && Shortcut.Describe(Shortcut.StartupPath) != App.Exe + "|--background") Set(true);
        }
    }

    /// <summary>One instance per user. A second launch forwards its command over a named pipe and exits.</summary>
    public sealed class SingleInstance : IDisposable
    {
        private readonly string _pipe = "Chroniva." + Environment.UserName;
        private Mutex _mutex;
        private volatile bool _stop;

        public bool TryBecomePrimary(string command)
        {
            bool created;
            _mutex = new Mutex(true, @"Local\" + _pipe, out created);
            if (created) return true;
            try
            {
                using (var c = new NamedPipeClientStream(".", _pipe, PipeDirection.Out))
                {
                    c.Connect(2000);
                    byte[] data = Encoding.UTF8.GetBytes(command ?? "open");
                    c.Write(data, 0, data.Length);
                }
            }
            catch { }
            return false;
        }

        public void Listen(Action<string> onCommand)
        {
            var t = new Thread(delegate ()
            {
                while (!_stop)
                {
                    try
                    {
                        using (var s = new NamedPipeServerStream(_pipe, PipeDirection.In, 1))
                        {
                            s.WaitForConnection();
                            if (_stop) break;
                            using (var r = new StreamReader(s, Encoding.UTF8))
                            {
                                string cmd = r.ReadToEnd();
                                if (!string.IsNullOrEmpty(cmd)) onCommand(cmd.Trim());
                            }
                        }
                    }
                    catch { Thread.Sleep(200); }
                }
            });
            t.IsBackground = true;
            t.Name = "Chroniva command pipe";
            t.Start();
        }

        public void Dispose()
        {
            _stop = true;
            if (_mutex != null) { try { _mutex.ReleaseMutex(); } catch { } _mutex.Dispose(); }
        }
    }

    /// <summary>System-wide keyboard shortcuts, registered on the app's hidden window.</summary>
    public sealed class Hotkeys
    {
        public enum Id { Toggle = 1, Open = 2, Reset = 3, Skip = 4 }

        private readonly IntPtr _hwnd;
        private readonly Dictionary<Id, int> _registered = new Dictionary<Id, int>();
        public readonly Dictionary<Id, string> Problems = new Dictionary<Id, string>();

        public Hotkeys(IntPtr hwnd) { _hwnd = hwnd; }

        public void Apply(Settings s)
        {
            UnregisterAll();
            Problems.Clear();
            Register(Id.Toggle, s.HotkeyToggle);
            Register(Id.Open, s.HotkeyOpen);
            Register(Id.Reset, s.HotkeyReset);
            Register(Id.Skip, s.HotkeySkip);
        }

        private void Register(Id id, int keys)
        {
            if (keys == 0) return;
            var k = (Keys)keys;
            int mods = Native.MOD_NOREPEAT;
            if ((k & Keys.Control) != 0) mods |= Native.MOD_CONTROL;
            if ((k & Keys.Alt) != 0) mods |= Native.MOD_ALT;
            if ((k & Keys.Shift) != 0) mods |= Native.MOD_SHIFT;
            int vk = (int)(k & Keys.KeyCode);
            if (Native.RegisterHotKey(_hwnd, (int)id, mods, vk)) _registered[id] = keys;
            else Problems[id] = Describe(k) + " is already used by another app";
        }

        public void UnregisterAll()
        {
            foreach (var id in _registered.Keys) Native.UnregisterHotKey(_hwnd, (int)id);
            _registered.Clear();
        }

        public static string Describe(Keys k)
        {
            var parts = new List<string>();
            if ((k & Keys.Control) != 0) parts.Add("Ctrl");
            if ((k & Keys.Alt) != 0) parts.Add("Alt");
            if ((k & Keys.Shift) != 0) parts.Add("Shift");
            Keys code = k & Keys.KeyCode;
            string name;
            if (code >= Keys.D0 && code <= Keys.D9) name = ((char)('0' + (code - Keys.D0))).ToString();
            else if (code >= Keys.NumPad0 && code <= Keys.NumPad9) name = "Num " + (code - Keys.NumPad0);
            else
            {
                switch (code)
                {
                    case Keys.Space: name = "Space"; break;
                    case Keys.Return: name = "Enter"; break;
                    case Keys.Oemcomma: name = ","; break;
                    case Keys.OemPeriod: name = "."; break;
                    case Keys.OemMinus: name = "-"; break;
                    case Keys.Oemplus: name = "="; break;
                    case Keys.Prior: name = "Page Up"; break;
                    case Keys.Next: name = "Page Down"; break;
                    default: name = code.ToString(); break;
                }
            }
            parts.Add(name);
            return string.Join(" + ", parts.ToArray());
        }
    }
}
