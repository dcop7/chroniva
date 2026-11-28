using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace Chroniva
{
    /// <summary>
    /// Chroniva.exe --screenshots &lt;folder&gt; draws the README's images. Everything is drawn off screen, from demo data in
    /// a throw-away folder, onto a plain backdrop and an empty taskbar: nothing from the PC that runs it (desktop, taskbar
    /// icons, tray, accent colour, settings, paths) ends up in the pictures, and they can be redrawn for every release.
    /// </summary>
    internal static class Screenshots
    {
        private const float S = 2f;                                        // drawn at 200%, shown smaller: sharp on any screen
        private static readonly Color Accent = Color.FromArgb(0, 120, 212); // the standard Windows blue
        private static readonly Color Taskbar = Color.FromArgb(28, 28, 28);

        public static void Run(string outDir)
        {
            Directory.CreateDirectory(outDir);
            string data = Path.Combine(Path.GetTempPath(), "Chroniva-screenshots-" + Guid.NewGuid().ToString("N"));
            Storage.UseDirectory(data);
            Storage.DisplayIniPath = @"C:\Tools\Chroniva\Chroniva.ini";
            try
            {
                var s = Settings.Load();
                s.Theme = ThemeMode.Dark;
                s.AccentArgb = Accent.ToArgb();   // the blue swatch
                WinTheme.UseSystemAccent = false;
                var app = App.ForScreenshots(s);

                Hero(app, Path.Combine(outDir, "hero.png"));
                Picker(app, Path.Combine(outDir, "picker.png"));
                Pills(app, Path.Combine(outDir, "pill-states.png"));
                Popup(app, Path.Combine(outDir, "popup.png"));
                SettingsPage(app, 2, false, 700, Path.Combine(outDir, "settings-appearance.png"));
                SettingsPage(app, 5, true, 380, Path.Combine(outDir, "settings-about.png"));
            }
            catch (Exception ex) { File.WriteAllText(Path.Combine(outDir, "error.txt"), ex.ToString()); }
            finally
            {
                try { Directory.Delete(data, true); } catch { }
            }
        }

        // ------------------------------------------------------------------ scenes

        /// <summary>The panel open above the pill, on a plain backdrop with an empty taskbar.</summary>
        private static void Hero(App app, string path)
        {
            app.Settings.Mode = TimerMode.Timer;
            app.Settings.PickerUntil = false;
            var running = Running(TimerMode.Timer, Phase.Focus, 25, 17 * 60 + 42);
            app.Snap = running;
            using (var f = new Flyout(app))
            using (var panel = f.RenderForScreenshot(S))
            {
                int w = panel.Width + Px(200), h = panel.Height + Px(48 + 12 + 40);
                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    Prepare(g);
                    Backdrop(g, w, h);
                    var bar = TaskbarStrip(g, w, h);
                    DrawPill(app, g, running, bar, w - Px(12) - panel.Width / 2, false);
                    DrawWindow(g, panel, w - Px(12) - panel.Width, bar.Y - Px(12) - panel.Height, Px(8));
                    bmp.Save(path, ImageFormat.Png);
                }
            }
        }

        /// <summary>The ring as a time picker: dragged to 1:30, and pointing at an end time.</summary>
        private static void Picker(App app, string path)
        {
            app.Settings.Mode = TimerMode.Timer;
            app.Engine.SetMode(TimerMode.Timer);
            app.Engine.SetIdleMinutes(90);
            app.Settings.PickerUntil = false;
            Bitmap a, b;
            using (var f = new Flyout(app)) a = f.RenderForScreenshot(S);
            app.Settings.PickerUntil = true;
            using (var f = new Flyout(app)) b = f.RenderForScreenshot(S);
            app.Settings.PickerUntil = false;
            using (a)
            using (b)
            {
                int gap = Px(28), pad = Px(28);
                int w = a.Width + b.Width + gap + 2 * pad, h = Math.Max(a.Height, b.Height) + 2 * pad;
                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    Prepare(g);
                    Backdrop(g, w, h);
                    DrawWindow(g, a, pad, pad, Px(8));
                    DrawWindow(g, b, pad + a.Width + gap, pad, Px(8));
                    bmp.Save(path, ImageFormat.Png);
                }
            }
        }

        /// <summary>The pill in the taskbar: running, a paused break, and time's up.</summary>
        private static void Pills(App app, string path)
        {
            var states = new[]
            {
                Running(TimerMode.Timer, Phase.Focus, 25, 17 * 60 + 42),
                Paused(TimerMode.Pomodoro, Phase.ShortBreak, 5, 2 * 60 + 5),
                new Snapshot { Mode = TimerMode.Timer, State = TimerState.Finished, Phase = Phase.Focus, Total = TimeSpan.FromMinutes(25), CycleLength = 4 },
            };
            string[] captions = { "Running", "Paused (a break)", "Time's up" };
            int w = Px(400), row = Px(48), gap = Px(14), h = states.Length * row + (states.Length - 1) * gap + 2 * Px(16);
            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                Prepare(g);
                Backdrop(g, w, h);
                for (int i = 0; i < states.Length; i++)
                {
                    var bar = new Rectangle(Px(16), Px(16) + i * (row + gap), w - Px(32), row);
                    Gfx.FillRound(g, bar, Px(8), Taskbar);
                    Gfx.StrokeRound(g, bar, Px(8), Color.FromArgb(0x18, 255, 255, 255), 1f);
                    var pill = DrawPill(app, g, states[i], bar, bar.X + Px(16), i == 2);
                    using (var font = new Font("Segoe UI Variable Text", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel))
                    using (var br = new SolidBrush(Color.FromArgb(200, 200, 200)))
                    using (var sf = new StringFormat { LineAlignment = StringAlignment.Center })
                        g.DrawString(captions[i], font, br, new RectangleF(pill.Right + Px(20), bar.Y, bar.Right - pill.Right - Px(20), bar.Height), sf);
                }
                bmp.Save(path, ImageFormat.Png);
            }
        }

        /// <summary>The quick pop-up above the pill's round button.</summary>
        private static void Popup(App app, string path)
        {
            var running = Running(TimerMode.Timer, Phase.Focus, 25, 17 * 60 + 42);
            app.Snap = running;
            using (var p = new AdjustPopup(app))
            using (var pop = p.RenderForScreenshot(S))
            {
                int w = pop.Width + Px(140), h = pop.Height + Px(48 + 12 + 36);
                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    Prepare(g);
                    Backdrop(g, w, h);
                    var bar = TaskbarStrip(g, w, h);
                    var pill = DrawPill(app, g, running, bar, Px(100), false, PillZone.Button);
                    var br = PillArt.ButtonRect(pill.Width, pill.Height, false);
                    float button = pill.X + br.X + br.Width / 2f;   // the round button's centre
                    int x = (int)Math.Max(Px(12), Math.Min(w - Px(12) - pop.Width, button - Px(36)));
                    DrawWindow(g, pop, x, bar.Y - Px(10) - pop.Height, Px(8));
                    bmp.Save(path, ImageFormat.Png);
                }
            }
            app.Snap = app.Engine.Snapshot();
        }

        private static void SettingsPage(App app, int page, bool bottom, int height, string path)
        {
            using (var win = new SettingsWindow(app))
            using (var shot = win.RenderForScreenshot(page, S, 940, height, bottom))
            {
                int pad = Px(24), w = shot.Width + 2 * pad, h = shot.Height + 2 * pad;
                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    Prepare(g);
                    Backdrop(g, w, h);
                    DrawWindow(g, shot, pad, pad, Px(8));
                    bmp.Save(path, ImageFormat.Png);
                }
            }
        }

        // ------------------------------------------------------------------ pieces

        private static int Px(float v) { return (int)Math.Round(v * S); }

        private static void Prepare(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        }

        private static Snapshot Running(TimerMode mode, Phase phase, int minutes, int left)
        {
            return new Snapshot
            {
                Mode = mode, State = TimerState.Running, Phase = phase, Total = TimeSpan.FromMinutes(minutes),
                Remaining = TimeSpan.FromSeconds(left), EndsAtLocal = DateTime.Today.AddHours(10).AddMinutes(17).AddSeconds(42), CycleLength = 4,
            };
        }

        private static Snapshot Paused(TimerMode mode, Phase phase, int minutes, int left)
        {
            var s = Running(mode, phase, minutes, left);
            s.State = TimerState.Paused;
            return s;
        }

        /// <summary>A calm, neutral "desktop": a soft dark gradient.</summary>
        private static void Backdrop(Graphics g, int w, int h)
        {
            using (var br = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(52, 60, 82), Color.FromArgb(24, 26, 36), 60f))
                g.FillRectangle(br, 0, 0, w, h);
        }

        /// <summary>An empty Windows 11 taskbar along the bottom.</summary>
        private static Rectangle TaskbarStrip(Graphics g, int w, int h)
        {
            var bar = new Rectangle(0, h - Px(48), w, Px(48));
            using (var b = new SolidBrush(Taskbar)) g.FillRectangle(b, bar);
            using (var pen = new Pen(Color.FromArgb(0x16, 255, 255, 255), 1f)) g.DrawLine(pen, 0, bar.Y, w, bar.Y);
            return bar;
        }

        private static Rectangle DrawPill(App app, Graphics g, Snapshot s, Rectangle bar, int x, bool glow, PillZone hover = PillZone.None)
        {
            var m = app.PillModelFor(s, glow);
            int ph = (int)Math.Round(bar.Height * App.HeightFrac(app.Settings.Size));
            int pw = m.IconOnly ? ph : (int)Math.Round(App.WidthLogical(app.Settings, m) * S);
            var r = new Rectangle(x, bar.Y + (bar.Height - ph) / 2, pw, ph);
            using (var bmp = new Bitmap(pw, ph, PixelFormat.Format32bppPArgb))
            {
                using (var pg = Graphics.FromImage(bmp)) PillArt.Draw(pg, pw, ph, m, hover, new TextAnimator());
                g.DrawImage(bmp, r.X, r.Y);
            }
            return r;
        }

        /// <summary>A window with rounded corners, a soft shadow and a hairline border, as Windows 11 draws them.</summary>
        private static void DrawWindow(Graphics g, Bitmap content, int x, int y, float radius)
        {
            var r = new RectangleF(x, y, content.Width, content.Height);
            for (int i = 1; i <= 12; i++)   // a soft shadow, made of widening, fading outlines
            {
                float grow = i * S * 1.6f;
                var sr = new RectangleF(r.X - grow, r.Y - grow + S * 6, r.Width + 2 * grow, r.Height + 2 * grow);
                using (var path = Gfx.Round(sr, radius + grow))
                using (var b = new SolidBrush(Color.FromArgb((int)(26 * (1 - i / 13f)), 0, 0, 0)))
                    g.FillPath(b, path);
            }
            using (var path = Gfx.Round(r, radius))
            using (var tb = new TextureBrush(content, WrapMode.Clamp))
            {
                tb.TranslateTransform(x, y);
                g.FillPath(tb, path);
            }
            Gfx.StrokeRound(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), radius, Color.FromArgb(0x20, 255, 255, 255), 1f);
        }
    }
}
