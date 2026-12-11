# Piko for Windows — beta 0.9.0

## Install
1. Open the latest successful run on the repository's Actions page and download **Piko-setup** (you need to be signed in to GitHub), or take it from Releases once a beta is published.
2. Unzip and run `Piko-setup.exe`. The build is not code-signed, so Windows SmartScreen warns you: **More info → Run anyway**.
3. It installs for your user only (no administrator rights) and opens. Piko lives at the top of the screen and in the tray.

Needs Windows 10 version 2004 or later, 64-bit. The browser tab needs the WebView2 runtime, which Windows 11 already has.

## Before Wisp can answer
Open Wisp (Ctrl+Alt+Space), then either paste an API key and press **Save key**, or press **Set up offline** (install Ollama first).

## Please try these
- [ ] Capture a note, a link and "remind me to stretch in 2 minutes" (Ctrl+Alt+P); snooze the reminder
- [ ] Open the island; drag one widget onto another
- [ ] Play music: desktop lyrics, ambient mode in each style, **Save Lyric Card** from the tray
- [ ] Ask Wisp something; hold Ctrl+Alt+V and talk; dictate with Ctrl+Alt+D
- [ ] Ask Wisp "walk me through changing my wallpaper"
- [ ] Circle to ask (Ctrl+Alt+C)
- [ ] Drop a photo on the island's shelf, right-click, **Remove background**
- [ ] Join a call, open the call tab, **Show picture**
- [ ] Browser tab: two tabs, pin a page
- [ ] A sticky note: drag it, resize it, close it
- [ ] Settings → Desktop: to-do, music and clock cards (drag them, check they stay blurred), the dock, a live wallpaper video
- [ ] Settings: every section; export your data
- [ ] Restart the PC and check your notes are still there

## When something goes wrong
Tray icon → **Send feedback**. Tick the crash log if it helps, read what you paste (issues are public), and say what you did. The log is `crash.log` in the data folder (Settings → About).

## Your data
Notes are in `%APPDATA%\Piko\PocketPet`, with Markdown copies in `Documents\Piko Notes`. Uninstalling leaves them there.

## Known limits
See [MAC_DIFFERENCES.md](MAC_DIFFERENCES.md).
