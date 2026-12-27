# Changelog

What changed in each version of TapDeck. The newest version is always on the
[releases page](https://github.com/athathin/TapDeck/releases/latest), and TapDeck installs it by itself (Settings › System).

## 0.2.6 (27 Dec 2026)

New:
- Folders and "Show in folder" open in the program you use for folders, if that isn't File Explorer.

Fixed:
- A settings or data file that another program holds open for a moment no longer makes TapDeck start empty, and a damaged one is kept as a copy.

## 0.2.5 (24 Dec 2026)

Security:
- Updates are only installed when they carry the developer's signature. A file that somebody else puts on TapDeck's GitHub page is never
  installed; Settings › System then says so.

## 0.2.4 (23 Dec 2026)

New:
- Settings › System › Shortcuts: switches that put TapDeck on the desktop and in the Start menu, or take it away again.

## 0.2.3 (22 Dec 2026)

Fixed:
- An update whose download stalls no longer keeps TapDeck from opening: after 30 seconds without any data it gives up, TapDeck starts
  as it is, and the update is tried again later.

## 0.2.2 (19 Dec 2026)

Fixed:
- The Settings window is now a normal window: it has its own taskbar button, other windows can go in front of it,
  and minimizing it sends it to the taskbar instead of a small bar at the bottom of the screen. It still opens
  over TapDeck's window and closes with it.

## 0.2.1 (19 Dec 2026)

Changed:
- The theme changes at once: picking Dark, Light or Follow Windows in Settings › Appearance repaints every open window, the
  title bars and the tray menu straight away, with no restart. Follow Windows also follows Windows while TapDeck runs.

Bug fixes:
- In the light theme the chosen colour on the phone had no ring around it (the ring was white on the light panel).

## 0.2.0 (13 Dec 2026)

New:
- A light theme. Settings › Appearance picks Dark, Light or Follow Windows; the new look comes with the next start
  (Restart now does it at once). The title bar and the tray menu follow it too.
- Settings are a window of their own, laid out like GameDeck's: sections on the left (General (start with Windows); the footer and the tray menu have a Settings button),
  then Appearance, System and Support, the same in every Deck app.
- Uninstall in Settings › System. With AppDeck installed it does it (and keeps its list right); without it, TapDeck removes
  itself: its shortcuts and start-up entry go, and its folder (and, if you tick it, its data) go to the Recycle Bin.
- Settings › Support: Donate with PayPal, the GitHub page, and Report a problem.

## 0.1.4 (13 Dec 2026)

Bug fixes:
- Updates and release notes work even when GitHub's limit is reached. GitHub answers the Deck apps' questions only 60
  times an hour per PC, for all of them together; after that TapDeck said "GitHub couldn't be reached" and the release notes
  couldn't be read. It now reads the newest version from GitHub's release page and the notes from the changelog, which
  have no such limit.

## 0.1.3 (13 Dec 2026)

Bug fixes:
- The tray menu's highlight has the same gap on both sides (it was lopsided).

## 0.1.2 (13 Dec 2026)

Updates:
- The tray icon's right-click menu now has TapDeck's own dark look, with an icon for each item and rounded corners.

Bug fixes:
- TapDeck's icon on the taskbar is now as big as the other apps' icons (it used to be smaller).

## 0.1.1 (13 Dec 2026)

Bug fixes:
- The release notes window shows its ✕ (close) button properly again: it was cut down to a "›".

## 0.1.0 (13 Dec 2026)

The first release on GitHub. Version numbers start again from 0.1.0 here.

New:
- **Updates**: TapDeck installs new versions from GitHub by itself, when it starts and once a day while it waits in
  the tray (Settings › Updates, on by default). Check now, any time, from the same card.
- **Release notes** after each update: what changed, as updates and bug fixes, with a link to report a bug, request a
  feature, or share a thought. Settings › Updates shows them again, or turns them off.
