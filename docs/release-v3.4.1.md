# QuickZoom 3.4.1 (Build 360)

Download **QuickZoom.exe** for Windows 10 or 11 x64. The standalone app includes .NET 10 and all five interface languages.

## What changed

- **Automatic following** keeps the typing cursor near the centre of the magnified view in Fullscreen, Lens and Docked modes. On multiple displays, QuickZoom centres the view on the screen where you type.
- Small mouse movements are less likely to interrupt typing. Moving the mouse deliberately, clicking or scrolling still returns control to the pointer.
- **Alt+Z** and the two-button mouse shortcut now finish handling input before switching zoom modes. This prevents a key release during a switch from causing QuickZoom to miss the next press.

Choose **Follow → Automatic** in the tray. **Alt+F** pauses or resumes following. Near a screen edge, the typing cursor may be off-centre. Following depends on the editor reporting the cursor position to Windows.

## Updating

Quit QuickZoom from the tray, replace your downloaded executable and run the new copy. Complete any requested startup update. **Settings → About** should show **Version 3.4.1, Build 360**.

The executable is unsigned. You can compare the output of `Get-FileHash .\QuickZoom.exe -Algorithm SHA256` with **SHA256SUMS.txt**. See **release-validation.json** for test coverage.
