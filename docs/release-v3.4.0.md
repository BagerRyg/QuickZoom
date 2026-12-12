# QuickZoom 3.4.0 (Build 358)

Download **QuickZoom.exe** for Windows 10 or 11 x64. This standalone build includes .NET 10.0.16 and all five interface languages.

## Mouse shortcuts

1. Open **Settings → Shortcuts** and select **Mouse only** or **Both**.
2. Select **Activation key** and press **Mouse 4** (Back) or **Mouse 5** (Forward).
3. Hold the side button and scroll to zoom. With **Invert colours** enabled, hold the same button and click the wheel to toggle inversion.

A side-button tap on its own still works as Back or Forward. You can also bind a side button to inversion or pause/resume following. QuickZoom checks for conflicting assignments. Your mouse software must send the standard Windows side-button events.

## Other changes

- QuickZoom now applies zoom and inversion after the input callback returns. It also consumes the matching middle-button release, even if you release the activation button first.
- The tray reuses display options between changes and releases old controls when the list changes.
- The standalone package drops an unused WPF reference and duplicate translation files.

## Updating

Quit the running copy from the tray, save the new executable on a local fixed drive and run it. Complete any requested startup update. **Settings → About** should show **Version 3.4.0, Build 358**.

The executable is unsigned. Compare the output of `Get-FileHash .\QuickZoom.exe -Algorithm SHA256` with **SHA256SUMS.txt**.

## Validation

The full Windows release suite passed, including native magnifier and input hook checks. The packaged assembly passed 202 input checks. A separate simulation completed 100 smooth-zoom and inversion cycles.

We haven't tested that sequence with a physical mouse. The exact cause of the freeze reported in Build 357 remains unconfirmed. See **release-validation.json** for the test scope.
