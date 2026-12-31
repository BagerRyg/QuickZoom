# QuickZoom 3.5.0 (Build 362)

Download **QuickZoom.exe** for Windows 10 or 11 x64. The standalone app includes .NET 10 and all five interface languages.

## Build 362

- Settings search handles large text at high DPI. Escape cancels shortcut capture. Reserved shortcuts are rejected, and using zoom no longer strips the modifier from a subsequent shortcut.
- Settings saves run on one background writer with a bounded shutdown wait. QuickZoom checks tray registration, retries after a shell failure and offers a keyboard-accessible way to quit. Unexpected runtime failures trigger cleanup and an error message.
- Setup and the running app share a single instance lock. A second launch leaves the active copy running. Setup cannot return to practice after startup. Automatic startup checks the standalone copy before replacing a task and rolls back failed updates.
- The lens keeps the mouse target aligned near display edges. Fullscreen follows a physical monitor on staggered layouts. Resetting to 100% clears stale images, and native failures trigger recovery.

**Input limitation** — This unsigned build lacks Windows UIAccess. Use a mouse and keyboard when magnified. Pen or touch taps may reach a different control. Choose **No** at the digitizer warning to return to 100%.

## Critical fixes retained from Build 361

- Holding Enter or Space no longer confirms Reset or Quit in a single press. Resetting unreadable settings preserves a backup when the new settings are saved.
- Startup maintenance leaves existing startup files, registry entries and scheduled tasks alone when their names resemble QuickZoom. If you have an older custom startup entry, check for duplicates.
- QuickZoom recovers from missed activation releases and clears held input on session changes. Press **Ctrl+Shift+F11** to quit if the tray is out of reach. If the app stops responding, you can confirm a forced exit. Unsaved preferences may be lost.
- Locate Cursor on Wiggle draws an overlay and leaves the Windows pointer visible. It no longer installs blank system cursors.

## Updating

Quit QuickZoom, replace your downloaded executable and run the new copy. Complete any requested startup update. **Settings → About** should show **Version 3.5.0, Build 362**.

The executable is unsigned. Compare the output of `Get-FileHash .\QuickZoom.exe -Algorithm SHA256` with **SHA256SUMS.txt**. See **release-validation.json** for the checks performed and their limits.
