# Piko for Windows (C# + WinUI 3)

Plan and status: `../windows-port-docs/`. `Piko.Core` (shared logic) is tested on macOS. `Piko.Assistant` (agent loop, ask-first rules, notes, reminder, link and file tools) is tested on macOS against a fake model, never a real one. `Piko.App` (tray, hotkeys, capture, notes, Wisp, top island, ambient mode with ten lyric styles and edge light) is compiled, launch-tested and photographed on Windows by `.github/workflows/build.yml` (screens go to the `shots` branch). It has **not been used on a real PC**: live music, hover, sound reaction and clicking are untried.

Tests (no NuGet packages needed):

    dotnet run --project Piko.Core.Tests

Mac compatibility (needs a Mac; made-up data only):

    swiftc -o /tmp/compat ../PocketPet/Sources/PocketCore/*.swift tools/mac-compat/main.swift
    /tmp/compat make Piko.Core.Tests/Fixtures      # only into an empty Fixtures folder
    dotnet run --project Piko.Core.Tests -- roundtrip /tmp/piko-roundtrip
    /tmp/compat verify /tmp/piko-roundtrip

## Where it differs from the Mac core, on purpose

- Reminder phrases: Apple's date detector is replaced by a small English grammar (day, clock time, or both). Month dates ("on 5 March") and other languages are not understood yet.
- Parked files are not followed after a move or rename (the Mac uses a file bookmark; it is preserved, not read).
- Vault: a note file that is locked, over 2 MB or not UTF-8 leaves its page alone. CRLF is read as LF. Windows device names and trailing dots are avoided.
- A pocket file that cannot be opened (as opposed to parsed) blocks saving, so it is never overwritten.

Not ported yet: Usage and Sampler (process meters) and BluetoothReport, which need Windows APIs.

## Added since the first builds
Agents tab (usage, running sessions, file changes, background jobs), Wisp memory, routines, file search, voice,
screen pointing and clicking, its own browser (Web tab), GitHub/Linear/Notion/Slack/Todoist/WhatsApp,
styled pages, sticky notes, three themes, call card, notices, widgets, desktop lyrics, lyric timing,
ambient backgrounds, an installer, an icon and an update check.

None of it has been used on a real PC. CI compiles it, runs the core tests and photographs the screens;
voice, screen clicking, browsing, connectors, coding-agent jobs, calls and desktop lyrics are not exercised there.

Also: pocket views and folders, tables and pictures in pages, typing sounds, folder tidying, split screen, Claude limits,
hold-to-talk beside the pointer, Google (with your own sign-in client), sound and Bluetooth widgets, pill shape,
multiple monitors, lyric translation, mic recording in calls and a welcome screen.

A release is made only when a `v*` tag is pushed. The installer is unsigned.


## Beta status
Builds, passes its tests and smoke run on Windows CI, but has not been used by hand on a real PC. See BETA.md for install and what to test, and MAC_DIFFERENCES.md for what differs from the Mac app.
