# Chroniva

A focus timer that lives inside the Windows 11 taskbar. The countdown is a small pill in the taskbar itself:
no floating window, no tray icon, and it doesn't depend on taskbar labels.

<p align="center">
  <img src="docs/images/hero.png" width="560" alt="The Chroniva panel open above its pill in the taskbar, with a timer running: 17:42 left">
</p>

## The name

**Chroniva** comes from *Chronos* (Χρόνος), the Greek word for time and the name of its personification in Greek
myth: time as something that flows steadily, the time you measure on a clock. The same root gives us *chronometer*,
*chronology* and *chronic*. The *-iva* ending makes it soft and easy to say, and keeps it short enough to sit in a
taskbar. A timer named after time itself.

## Download

**[Download Chroniva.exe](https://github.com/dcop7/chroniva/releases/latest/download/Chroniva.exe)** (latest release) and run it.
It's a single file with nothing to install; put it in any folder. It needs Windows 11, and uses the .NET Framework 4.8
that comes with Windows.

The exe isn't code-signed, so the first time Windows SmartScreen may say *"Windows protected your PC"*: click
**More info → Run anyway**. All versions are on the [Releases](https://github.com/dcop7/chroniva/releases) page.

## Screenshots

<p align="center">
  <img src="docs/images/picker.png" width="640" alt="Two panels: the ring dragged to 1:30:00, and the ring as a clock face pointing at 14:05">
  <br><em>The ring is the time picker: drag it like a kitchen timer (left), or point at the end time on a clock face (right).</em>
</p>

<p align="center">
  <img src="docs/images/pill-states.png" width="400" alt="The pill in the taskbar: running at 17:42, a paused break at 02:05, and Done">
  &nbsp;&nbsp;
  <img src="docs/images/popup.png" width="340" alt="The quick pop-up above the pill: minus and plus buttons, Pause, Reset and Panel">
  <br><em>The pill while running, paused and when time is up, and the quick pop-up on its round button.</em>
</p>

<p align="center">
  <img src="docs/images/settings-appearance.png" width="720" alt="Settings, Appearance page: live preview of the pill, theme, glass or solid background, colours">
  <br><em>Settings, with a live preview. Every part of the pill can be changed: style, colours, font, animations.</em>
</p>

<p align="center">
  <img src="docs/images/settings-about.png" width="720" alt="Settings, General page: About Chroniva, by dcop7, with links to GitHub and to the releases">
</p>

## Using it

Chroniva has three modes; switch at the top of the panel or in Settings › Timer:
- **Timer:** one countdown, for any length or until a time of day.
- **Pomodoro:** focus sessions with short and long breaks in between.
- **Stopwatch:** counts up.

**The pill**
- **Round button:** click to start, pause, resume, or go again when time is up.
- **Point at the round button** for a moment: a small pop-up with the time left and the end time (or, before you start, the length), −/+ buttons (1, 5 and 10 minutes by default; up to 4 amounts in Settings › Taskbar), and Pause, Reset and Panel. Not for the stopwatch.
- **Click the time:** opens the panel. In Settings you can make it start/pause instead.
- **Right-click or middle-click:** opens the panel.
- **Scroll:** before starting, sets the length (1-minute steps up to 10, then 5-minute steps). While running, adds or removes a minute.
- **Hover:** shows the end time.
- **When time is up:** the pill turns green and says "Done", with a pulse, blink or shake. Click it to clear it, or let it clear itself after a while. A notification is optional; with it off, you get only "Done" and the sound.

**The panel** opens above the pill and closes when you click elsewhere or press Esc. It has:
- Timer, Pomodoro and Stopwatch tabs, plus Focus/Break tabs in Pomodoro, or *For how long* / *Until a time* in Timer.
- A large ring that is also the time picker. Before you start, **drag it** like a kitchen timer: one turn is an hour, in 5-minute steps, and you keep going round for more hours (up to 10). In *Until a time* it is a clock face: point at the end time. Scrolling changes it by a minute. While a timer runs, scrolling adds or removes a minute.
- Reset, −5, Start/Pause, +5, and Skip in Pomodoro.
- Five quick durations.
- Or just type the time while the panel is open: `130` or `1:30` (or `1h30`), then Enter. For a length, plain digits are minutes (`45`, `90`), and `1:30` is an hour and a half. For an end time, `930` or `9:30`. Backspace corrects, Esc clears.

Space or Enter starts or pauses, and R resets.

**Settings** (the gear in the panel):

| Page | Options |
|---|---|
| Timer | Mode; default timer length; Pomodoro lengths, long break every N sessions, auto-start breaks or focus; "Done" until clicked or for N seconds; keep counting (+MM:SS) instead; pause when the PC locks; resume the timer after a restart; the five quick durations; how much the panel's −/+ buttons add or remove |
| Taskbar | Live preview; the pill is only as wide as its content, with spacing Tight, Normal, Relaxed or Wide (it leaves room for the end time only when that is shown on hover); the quick pop-up on the round button, its amounts and actions; which displays show the pill (main, all, or one you choose); position (Auto, Next to tray, After apps, Left side, Search box) plus a nudge; size; style (Glass, Solid, Minimal); progress (Ring, Bar, Fill, None); time as 24:13, 25 min or end time; Focus/Break label; when idle (show, icon only, hide); click and scroll behaviour |
| Appearance | Live, animated preview; theme for the panel and settings; panel and pop-up background, Solid or Glass (Windows 11 Acrylic); focus, break and "Done" colours; font for the time (Modern, Classic, DIN, Narrow, Mono, Serif, Hand, all included with Windows) and weight; corners (Round, Soft, Square); ring and bar thickness; digit animation (Roll down or up like a number wheel, Fade, split-flap Flip, Pop, or none) and speed; blinking colon; the time's-up effect (Pulse, Blink, Shake, Still) |
| Notifications | Notification on/off; keep it on screen until dismissed; sound (Off, Soft, Chime, Alarm), which plays with or without a notification; try it |
| Shortcuts | Global shortcuts for start/pause (default Ctrl+Alt+P), open panel, reset and skip. Click a box and press keys. |
| General | Start with Windows; statistics; taskbar connection status with Re-attach; where Chroniva.ini is; version, links to GitHub and the releases; exit |

**Command line.** `Chroniva.exe --cmd <command>` controls a running Chroniva, from a shortcut or a script. Commands:
- `start/25`
- `until/13:30`
- `timer`, `pomodoro`, `stopwatch`
- `pause`
- `resume`
- `reset`
- `add/5`
- `skip`
- `next`
- `break`
- `open`
- `settings/appearance`
- `exit`

## Build

There's nothing to install. `build.ps1` uses the C# compiler that ships with Windows (.NET Framework 4.8):

```powershell
.\build.ps1                # out\Chroniva\Chroniva.exe
.\build.ps1 -Package       # also out\release\Chroniva-<version>.zip (exe, README, CHANGELOG, LICENSE)
```

The output folder holds only `Chroniva.exe` (plus the `Chroniva.ini` it writes when you run it). `out\` and
`obj\` are build output and aren't kept in Git.

**Screenshots.** The images in `docs\images` are drawn by Chroniva itself, not captured from a screen:

```powershell
out\Chroniva\Chroniva.exe --screenshots docs\images
```

It draws the panel, pill, pop-up and Settings off screen from demo data in a temporary folder, on a plain backdrop
with an empty taskbar, in the standard Windows blue. Nothing from the PC that runs it appears in them (desktop, other
taskbar icons, tray, accent colour, settings or paths), and your own `Chroniva.ini` isn't touched. Redraw them when
the look changes.

## Versions

Chroniva uses [semantic versioning](https://semver.org) (MAJOR.MINOR.PATCH). The version is set in one place,
`src\Chroniva\AssemblyInfo.cs`, and shows in Settings › General and in the exe's Properties › Details.
To release a version:

1. Change the three version lines in `AssemblyInfo.cs`, e.g. to `1.1.0` / `1.1.0.0`.
2. In `CHANGELOG.md`, move the notes under *Unreleased* to a new `## [1.1.0] - YYYY-MM-DD` heading.
3. `.\build.ps1 -Package`, and try the exe.
4. Commit, then tag it: `git tag -a v1.1.0 -m "Chroniva 1.1.0"`.
5. On GitHub: push with `git push --follow-tags`, then create a release from the tag and attach `out\Chroniva\Chroniva.exe` (the README's Download link always points at the newest release's `Chroniva.exe`, so keep that name).

## How it works

- The pill is a child window of `Shell_TrayWnd`, the technique WidBar, TrafficMonitor and IsleBar use. It runs on its own thread, so the settings window can never freeze the taskbar.
- It draws with per-pixel alpha (`UpdateLayeredWindow`), so its edges are smooth and the glass fill blends into the taskbar. If Windows refuses that, it falls back to opaque drawing.
- A background thread finds free space. It reads the tray and other apps' taskbar widgets from their windows, and the app buttons and search box through UI Automation. Other widgets, such as WidBar's, are never covered.
- When Explorer restarts, the pill re-attaches itself.
- The timer runs on a wall-clock deadline, so it doesn't drift and catches up after sleep. The session in progress is saved, and with *Keep the timer running when Chroniva restarts* it survives a restart.
- **Not supported by Microsoft:** a Windows update could change the taskbar. If the pill disappears, try *General › Re-attach*.
- With several displays, Chroniva can show a pill on the main taskbar, on all of them, or on one you pick. Windows must be set to show the taskbar on all displays. Vertical taskbars aren't supported.

**No registry, one file.** Chroniva is portable: `Chroniva.exe` is all you need to copy. Everything it keeps
goes into one file next to it, `Chroniva.ini`, with a section each for the settings, the timer in progress
and the statistics. `Chroniva.log` appears beside it only if something goes wrong. If the exe's folder can't
be written (for example, under Program Files), both go to `%LOCALAPPDATA%\Chroniva` instead. Older versions
used a `data` folder; it is merged into `Chroniva.ini` and removed on first start.

Outside its folder, Chroniva creates only two shortcuts:
- **Start with Windows:** `Chroniva.lnk` in your Startup folder, added only when you turn the option on.
- **Notifications:** `Chroniva.lnk` in the Start menu, kept while notifications are on. Windows only shows
  notifications from apps that have a Start menu shortcut carrying their app ID. The buttons in a
  notification are handled by the running app, so no link handler is registered.

Chroniva reads (never writes) Windows' theme and accent colour from the registry, to match them. Once an app
has shown a notification, Windows keeps that app's notification preferences in its own settings.

`Chroniva.exe --uninstall` removes both shortcuts, `Chroniva.ini`, `Chroniva.log` and Windows' notification record for
Chroniva. Deleting the folder is enough for everything else.

## Layout

```
build.ps1           build with the built-in csc (C# 5)
CHANGELOG.md        what changed in each version
docs\images\        the README screenshots
src\Chroniva\       the app
  App.cs              entry point, commands, notifications, sound
  Timer.cs            timer, Pomodoro cycle, stopwatch, statistics
  Pill.cs, PillArt.cs the taskbar pill: window and drawing
  Taskbar.cs          finds free taskbar space
  Flyout.cs           the panel and its time picker
  AdjustPopup.cs      the quick pop-up above the pill's round button
  Anim.cs             digit animations and font choices
  SettingsWindow.cs   settings
  Ui.cs               small custom-drawn UI toolkit (switches, segmented choices, steppers...)
  Settings.cs, Storage.cs, Services.cs, Draw.cs, Native.cs
  Screenshots.cs      draws the README images (--screenshots)
  AssemblyInfo.cs     the version
  app.manifest        per-monitor DPI awareness, Windows 10/11
```

## License

MIT. See [LICENSE](LICENSE).
