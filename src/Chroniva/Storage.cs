using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Chroniva
{
    /// <summary>
    /// Where Chroniva keeps its data: one file, Chroniva.ini, next to Chroniva.exe, with a section for the
    /// settings, the timer in progress and the statistics. Chroniva.log appears beside it only if something
    /// goes wrong. When the exe's folder can't be written (e.g. Program Files), both live in
    /// %LOCALAPPDATA%\Chroniva instead. Chroniva never writes to the registry.
    /// </summary>
    public static class Storage
    {
        private static readonly object Gate = new object();
        private static string _dir;
        private static volatile bool _readFailed;

        public static string Dir
        {
            get
            {
                if (_dir != null) return _dir;
                string exeDir = Path.GetDirectoryName(App.Exe);
                if (CanWrite(exeDir)) _dir = exeDir;
                else
                {
                    _dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App.Name);
                    Directory.CreateDirectory(_dir);
                }
                return _dir;
            }
        }

        /// <summary>Keeps everything in <paramref name="dir"/> instead (used for README screenshots, so the real data is never touched).</summary>
        public static void UseDirectory(string dir)
        {
            Directory.CreateDirectory(dir);
            _dir = dir;
        }

        /// <summary>The path shown in Settings; README screenshots show a made-up one instead of the temporary folder.</summary>
        public static string DisplayIniPath { get { return _displayPath ?? IniPath; } set { _displayPath = value; } }
        private static string _displayPath;

        /// <summary>True when the data lives next to the exe (portable), not in %LOCALAPPDATA%.</summary>
        public static bool Portable { get { return string.Equals(Dir, Path.GetDirectoryName(App.Exe), StringComparison.OrdinalIgnoreCase); } }

        public static string IniPath { get { return Path.Combine(Dir, App.Name + ".ini"); } }
        public static string LogPath { get { return Path.Combine(Dir, App.Name + ".log"); } }

        private static bool CanWrite(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, "." + App.Name + "-write-test");
                System.IO.File.WriteAllText(probe, "");
                System.IO.File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- Chroniva.ini

        private const string Header = "# Chroniva: settings, the timer in progress and statistics. Edit while Chroniva is closed, or use its Settings window.";
        private static readonly string[] Order = { "Settings", "Timer", "Stats" };

        /// <summary>
        /// All sections of the file, in order. Missing file → none. A file that exists but can't be read (another
        /// program has it locked) is retried for a moment; after that, <paramref name="strict"/> throws, so a write
        /// never replaces the file with only the one section it meant to change.
        /// </summary>
        private static List<KeyValuePair<string, List<KeyValuePair<string, string>>>> ReadAll(bool strict = false)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return Parse(); }
                catch (Exception)
                {
                    if (attempt < 5) { System.Threading.Thread.Sleep(60); continue; }
                    if (strict) throw;
                    // Whatever was loaded from this read is incomplete (e.g. empty statistics): saving it later
                    // would overwrite the real data, so leave the file alone for the rest of this session.
                    if (!_readFailed) { _readFailed = true; AppendLog(DateTime.Now.ToString("s") + " Couldn't read " + IniPath + "; it won't be changed until Chroniva restarts."); }
                    return new List<KeyValuePair<string, List<KeyValuePair<string, string>>>>();
                }
            }
        }

        private static List<KeyValuePair<string, List<KeyValuePair<string, string>>>> Parse()
        {
            var all = new List<KeyValuePair<string, List<KeyValuePair<string, string>>>>();
            {
                if (!System.IO.File.Exists(IniPath)) return all;
                List<KeyValuePair<string, string>> cur = null;
                foreach (var line in System.IO.File.ReadAllLines(IniPath, Encoding.UTF8))
                {
                    string l = line.Trim();
                    if (l.Length == 0 || l[0] == '#' || l[0] == ';') continue;
                    if (l[0] == '[' && l.EndsWith("]"))
                    {
                        cur = new List<KeyValuePair<string, string>>();
                        all.Add(new KeyValuePair<string, List<KeyValuePair<string, string>>>(l.Substring(1, l.Length - 2).Trim(), cur));
                        continue;
                    }
                    int eq = l.IndexOf('=');
                    if (cur != null && eq > 0) cur.Add(new KeyValuePair<string, string>(l.Substring(0, eq).Trim(), l.Substring(eq + 1).Trim()));
                }
            }
            return all;
        }

        public static bool HasSection(string section)
        {
            lock (Gate)
                foreach (var s in ReadAll()) if (string.Equals(s.Key, section, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>The "key=value" pairs of one section of Chroniva.ini (empty when it's missing).</summary>
        public static Dictionary<string, string> ReadSection(string section)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            lock (Gate)
                foreach (var s in ReadAll())
                    if (string.Equals(s.Key, section, StringComparison.OrdinalIgnoreCase))
                        foreach (var kv in s.Value) d[kv.Key] = kv.Value;
            return d;
        }

        /// <summary>Replaces one section and rewrites the file atomically, keeping the other sections.</summary>
        public static void WriteSection(string section, IEnumerable<KeyValuePair<string, string>> values)
        {
            lock (Gate)
            {
                if (_readFailed) throw new IOException(IniPath + " couldn't be read earlier, so it isn't overwritten");
                var all = ReadAll(true);   // throws rather than lose the other sections
                var list = new List<KeyValuePair<string, string>>(values);
                int at = all.FindIndex(s => string.Equals(s.Key, section, StringComparison.OrdinalIgnoreCase));
                var entry = new KeyValuePair<string, List<KeyValuePair<string, string>>>(section, list);
                if (at >= 0) all[at] = entry; else all.Add(entry);
                all.Sort((a, b) => Rank(a.Key).CompareTo(Rank(b.Key)));

                var sb = new StringBuilder();
                sb.AppendLine(Header);
                foreach (var s in all)
                {
                    sb.AppendLine();
                    sb.AppendLine("[" + s.Key + "]");
                    foreach (var kv in s.Value) sb.AppendLine(kv.Key + "=" + kv.Value);
                }
                WriteAtomic(IniPath, sb.ToString());
            }
        }

        private static int Rank(string section)
        {
            int i = Array.FindIndex(Order, o => string.Equals(o, section, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? Order.Length : i;
        }

        public static void WriteAtomic(string path, string text)
        {
            string tmp = path + ".tmp";
            System.IO.File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (System.IO.File.Exists(path)) System.IO.File.Replace(tmp, path, null);
            else System.IO.File.Move(tmp, path);
        }

        public static void AppendLog(string line)
        {
            lock (Gate)
                try { System.IO.File.AppendAllText(LogPath, line + Environment.NewLine); } catch { }
        }

        /// <summary>Removes Chroniva.ini and Chroniva.log (for --uninstall).</summary>
        public static void DeleteAll()
        {
            lock (Gate)
            {
                try { System.IO.File.Delete(IniPath); } catch { }
                try { System.IO.File.Delete(LogPath); } catch { }
                if (!Portable) try { Directory.Delete(Dir, true); } catch { }
            }
        }

        // ---------------------------------------------------------------- the old "data" folder

        /// <summary>
        /// Earlier versions kept settings.ini, timer.ini, stats.csv and error.log in a "data" folder. Moves them
        /// into Chroniva.ini once, then removes the old files and the folder.
        /// </summary>
        public static void MigrateOldFolder()
        {
            try
            {
                string exeDir = Path.GetDirectoryName(App.Exe);
                foreach (string old in new[] { Path.Combine(exeDir, "data"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App.Name) })
                {
                    if (string.Equals(old, Dir, StringComparison.OrdinalIgnoreCase) && !System.IO.File.Exists(Path.Combine(old, "settings.ini"))) continue;
                    string settings = Path.Combine(old, "settings.ini"), timer = Path.Combine(old, "timer.ini"), stats = Path.Combine(old, "stats.csv"), log = Path.Combine(old, "error.log");
                    if (!System.IO.File.Exists(settings) && !System.IO.File.Exists(timer) && !System.IO.File.Exists(stats)) continue;

                    if (!HasSection("Settings") && System.IO.File.Exists(settings)) WriteSection("Settings", ReadFlat(settings));
                    if (!HasSection("Timer") && System.IO.File.Exists(timer)) WriteSection("Timer", ReadFlat(timer));
                    if (!HasSection("Stats") && System.IO.File.Exists(stats))
                    {
                        var rows = new List<KeyValuePair<string, string>>();
                        foreach (var line in System.IO.File.ReadAllLines(stats))
                        {
                            var p = line.Split(',');
                            if (p.Length == 3) rows.Add(new KeyValuePair<string, string>(p[0].Trim(), p[1].Trim() + "," + p[2].Trim()));
                        }
                        WriteSection("Stats", rows);
                    }
                    if (System.IO.File.Exists(log)) AppendLog(System.IO.File.ReadAllText(log).TrimEnd());

                    // Only after Chroniva.ini holds everything: remove what was moved.
                    if (!System.IO.File.Exists(IniPath)) return;
                    foreach (var f in new[] { settings, timer, stats, log }) try { System.IO.File.Delete(f); } catch { }
                    try { if (Directory.GetFileSystemEntries(old).Length == 0 && !string.Equals(old, Dir, StringComparison.OrdinalIgnoreCase)) Directory.Delete(old); } catch { }
                }
            }
            catch (Exception ex) { App.Log(ex); }
        }

        private static List<KeyValuePair<string, string>> ReadFlat(string path)
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (var line in System.IO.File.ReadAllLines(path, Encoding.UTF8))
            {
                string l = line.Trim();
                if (l.Length == 0 || l[0] == '#' || l[0] == ';' || l[0] == '[') continue;
                int eq = l.IndexOf('=');
                if (eq > 0) list.Add(new KeyValuePair<string, string>(l.Substring(0, eq).Trim(), l.Substring(eq + 1).Trim()));
            }
            return list;
        }
    }

    /// <summary>Creates and removes .lnk shortcuts (Startup folder, Start menu).</summary>
    public static class Shortcut
    {
        public static string StartupPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), App.Name + ".lnk"); } }
        public static string StartMenuPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), App.Name + ".lnk"); } }

        private static readonly PROPERTYKEY PKEY_AppUserModel_ID = new PROPERTYKEY(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

        /// <param name="appUserModelId">Tags the shortcut with the app's ID; Windows needs this to show its notifications.</param>
        public static void Create(string path, string target, string arguments, string description, string appUserModelId)
        {
            var link = (IShellLinkW)new ShellLinkClass();
            try
            {
                link.SetPath(target);
                link.SetArguments(arguments ?? "");
                link.SetWorkingDirectory(Path.GetDirectoryName(target));
                link.SetDescription(description ?? "");
                link.SetIconLocation(target, 0);
                if (appUserModelId != null)
                {
                    var store = (IPropertyStore)link;
                    var key = PKEY_AppUserModel_ID;
                    var pv = PROPVARIANT.FromString(appUserModelId);
                    try { store.SetValue(ref key, ref pv); store.Commit(); }
                    finally { pv.Free(); }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                ((IPersistFile)link).Save(path, true);
            }
            finally { Marshal.ReleaseComObject(link); }
        }

        /// <summary>The target and arguments of an existing shortcut, or null.</summary>
        public static string Describe(string path)
        {
            if (!System.IO.File.Exists(path)) return null;
            var link = (IShellLinkW)new ShellLinkClass();
            try
            {
                ((IPersistFile)link).Load(path, 0);
                var file = new StringBuilder(1024);
                var args = new StringBuilder(1024);
                link.GetPath(file, file.Capacity, IntPtr.Zero, 0);
                link.GetArguments(args, args.Capacity);
                return file + "|" + args;
            }
            catch { return null; }
            finally { Marshal.ReleaseComObject(link); }
        }

        public static void Delete(string path)
        {
            try { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); } catch { }
        }

        // ---- COM interop

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int cmd);
            void SetShowCmd(int cmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046"), ClassInterface(ClassInterfaceType.None)]
        private class ShellLinkClass { }

        [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFile
        {
            void GetClassID(out Guid clsid);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
            public PROPERTYKEY(Guid f, uint p) { fmtid = f; pid = p; }
        }

        /// <summary>Just enough of PROPVARIANT for a VT_LPWSTR value.</summary>
        [StructLayout(LayoutKind.Explicit)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr pointer;
            [FieldOffset(16)] public IntPtr padding;

            public static PROPVARIANT FromString(string s)
            {
                var p = new PROPVARIANT();
                p.vt = 31; // VT_LPWSTR
                p.pointer = Marshal.StringToCoTaskMemUni(s);
                return p;
            }

            public void Free() { if (pointer != IntPtr.Zero) { Marshal.FreeCoTaskMem(pointer); pointer = IntPtr.Zero; } }
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            void GetCount(out uint count);
            void GetAt(uint index, out PROPERTYKEY key);
            void GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
            void SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
            void Commit();
        }
    }
}
