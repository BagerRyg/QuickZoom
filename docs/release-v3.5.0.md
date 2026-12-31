# QuickZoom 3.5.0 (Build 361)

Download **QuickZoom.exe** for Windows 10 or 11 x64. The standalone app includes .NET 10 and all five interface languages.

## Critical fixes

- Holding Enter or Space no longer confirms Reset or Quit in a single press. Resetting unreadable settings preserves a backup when the new settings are saved.
- Startup maintenance leaves existing startup files, registry entries and scheduled tasks alone when their names resemble QuickZoom. If you have an older custom startup entry, check for duplicates.
- QuickZoom recovers from missed activation releases and clears held input on session changes. Press **Ctrl+Shift+F11** to quit if the tray is out of reach. If the app stops responding, you can confirm a forced exit. Unsaved preferences may be lost.
- Locate Cursor on Wiggle draws an overlay and leaves the Windows pointer visible. It no longer installs blank system cursors.

## Updating

Quit QuickZoom, replace your downloaded executable and run the new copy. Complete any requested startup update. **Settings → About** should show **Version 3.5.0, Build 361**.

The executable is unsigned. Compare the output of `Get-FileHash .\QuickZoom.exe -Algorithm SHA256` with **SHA256SUMS.txt**. See **release-validation.json** for the checks performed and their limits.
