# Changelog

All notable changes to Chroniva. Versions follow [semantic versioning](https://semver.org): MAJOR.MINOR.PATCH.
The version itself lives in `src/Chroniva/AssemblyInfo.cs`.

## [Unreleased]

## [1.0.0] - 2026-11-28

The first tracked version.

### Timer
- Three modes: Timer (one countdown, for a length or until a time of day), Pomodoro (focus with short and long breaks) and Stopwatch.
- Countdowns of an hour or more read `1:30:00` instead of `90:00`.
- Optional "keep counting" after time's up; at most one hour of that overtime counts as focus.
- Restores a running or paused timer after a restart; a session that ended while Chroniva was closed is counted without its downtime.
- Pause when the PC locks; resume on unlock.

### Taskbar pill
- A pill inside the taskbar with a progress ring, bar or fill, in Glass, Solid or Minimal style.
- Fonts that come with Windows, four weights, three corner styles, spacing from Tight to Wide.
- Digit animations: roll down, roll up, fade, flip, pop; a pulse, blink or shake when time is up.
- Grey time while no timer is running.
- Point at the round button for a quick pop-up: −/+ amounts (up to 4, chosen in Settings), Pause, Reset and Panel. Clicking the button starts or pauses without the pop-up following.
- Main display, all displays or one chosen display.

### Panel
- Mode tabs, a large ring, quick durations, and a time picker for a length or an end time, with typing (`130`, `1:30`, `1h30`).
- The ring is the time picker: drag it like a kitchen timer (5-minute steps, round and round for hours), or point at the end time on a clock face in "Until a time". Scrolling fine-tunes by a minute.
- Fits short screens (e.g. 1080p at 150% scaling): the ring gets smaller, and the panel scrolls if it still doesn't fit.
- Optional glass background for the panel and the quick pop-up: Windows 11's Acrylic, as in Start and Quick Settings.

### Storage
- Portable: one `Chroniva.ini` next to the exe (or in `%LOCALAPPDATA%\Chroniva` when that folder is read-only). No registry.
- Never overwrites `Chroniva.ini` with partial data if the file couldn't be read.

### About
- Settings › General › About: who makes Chroniva (dcop7), with buttons for the GitHub page and the releases. The exe's file properties list the author and the MIT license too.
- README: screenshots, and where the name comes from.
- `Chroniva.exe --screenshots <folder>` draws the README images from demo data, without anything from the PC it runs on.
