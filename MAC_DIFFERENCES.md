# Piko on Windows: what still differs from the Mac

Written 11 December 2026 from reading both codebases. Nothing here, and nothing built, has been used by a person on a real PC.
The visual side is not a pixel comparison: the Mac preview images are older than the Mac code, so fresh Mac screenshots are needed for that.

## Not built, or simpler than the Mac
- The call picture is the whole call window, shown by Windows; a minimised call shows its last frame
- Background removal uses a small model (4.4 MB, fetched after you say yes), rougher than the Mac's
- The evening digest needs Google connected; "Learn from my pages" reads pages only, when you press it
- The offline model runs in Ollama, which you install; Wisp downloads the model for you
- Walkthroughs move on when you click the marked spot; marks are a ring, box, underline or arrow, not freehand
- Frosted glass uses Windows acrylic, not Liquid Glass; the island stays solid or tinted
- Feedback is posted as a public GitHub issue (the form copies your words for you to paste)
- Calendar events need your calendar's .ics address in Settings; simple repeats only
- No Piko Pro licence box (it belongs to the Mac's own server)
- Widgets move by dragging or right-clicking

## Cannot be the same on Windows
- Lock screen player
- iMessage widget and voice messages
- Apple Shortcuts, Reminders, Notes and Mail

## Looks different
- Fonts (Segoe Print instead of Noteworthy) and icons (Segoe instead of SF Symbols)
- The pet has fewer animations than the Mac's (eyes follow, hops, stretches, wiggles, sleeps, celebrates)

## Different on purpose
- Holding Ctrl+Alt to talk, hands-free "Hey Wisp" and offers on copied text are off until switched on in Settings
  (on many keyboards Ctrl+Alt types extra characters, and the other two listen or watch).
- Dictation is Ctrl+Alt+D held; circle to ask is Ctrl+Alt+C.

## Windows-only extras (not in the Mac app)

Inspired by the look of Windows customisation apps; no code or artwork taken. All off by default, under Settings → Desktop.

- Frosted to-do, music and clock cards on the desktop, draggable, kept under other windows.
- A slim dock on the right edge: Start, pinned and open apps, the song, sound, time. Windows' own taskbar is untouched.
- A live wallpaper from a video you choose, behind the icons; it pauses while something is full screen.
- The closed notch shows the song title and artist while music plays.

Not checked by hand: the glass blur (looked solid on the build machine), Windows 10, memory use with a video wallpaper.
