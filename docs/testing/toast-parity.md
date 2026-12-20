# Navisworks toast behavior

The toast follows the RVT activity-card behavior: an optical glass card that rests as one row and expands on hover; Success, Failed, Capture and Report counters, where a click on a counter filters the recent results; a latest-image thumbnail; a hover timeline with three visible rows; sanitized outcome and measured-duration tooltips; and motion that respects reduced-motion preferences and is off in a Remote Desktop session. The timeline follows incoming results at the bottom and preserves the reading position when scrolled back.

Toast settings provide independent horizontal/vertical corners, dragging (on unless `toastDragEnabled` is `false`) and reset. Position is relative to the owner window, persists atomically and is clamped to the monitors' work areas, also across monitors with mixed DPI. Toast display does not activate Navisworks. The status window's History button opens a searchable in-memory history with an outcome filter; a click on the card no longer opens it. History retains the latest 1,000 completed calls, including calls made with toast display disabled, and clears when the add-in exits.

The status window's Appearance (Light by default, or Dark) and Glass opacity (50-100 % in 2 % steps, default 80 %) are saved as `toastTheme` and `toastOpacity` and preview live; a legacy `auto` reads as Light. Its Reports button, and a report row on the expanded card, open the read-only Reports window over the reports the server saved, in the same theme. The gear at the right of the expanded card's footer opens the status window and keeps the card open.

The title names the Navisworks year and the agent of the latest call (for example `nwd-mcp 2025` and `Claude`, from the gateway's `client_name`); the Navisworks PID is laid out after it but stays transparent until a deliberate hover, independent of branding. **Pause for today** on the expanded card or in Status saves `toastSnoozedDate` and silences every card, errors included, in every Navisworks on the computer until local midnight. Pausing on the card keeps it open with **Resume**; Toasts on the ribbon and turning toasts on end the pause.

## Automated verification

The Status window reports a failed toast-duration save without changing the active duration. Apply remains available for retry; a successful retry clears the error and applies the saved duration.

```powershell
dotnet test tests/Bimwright.Nwd.Tests/Bimwright.Nwd.Tests.csproj
dotnet run --project tests/Bimwright.Nwd.Toast.Tests/Bimwright.Nwd.Toast.Tests.csproj
dotnet run --project tests/Bimwright.Nwd.Toast.Tests/Bimwright.Nwd.Toast.Tests.csproj -- --settings
```

The default run also checks the agent title, the PID reveal on deliberate hover, the card's Pause/Resume button and Settings gear through the window and the manager, the report rows and counters, the Status switch and appearance controls (`-- --settings` runs the Status checks alone), and the Reports window (`-- --reports`). `-- --lightweight` runs only the rendering limits (no WPF effects or opacity masks, at most two window resizes per expand and collapse, coalesced bursts, off-thread image decoding, appended timeline rows). `-- --delivery` runs only the live-result path through the real notifier and host, on the Navisworks dispatcher and on the fallback thread, with the display-change subscription and the scroll-bar styles shared with the update notice. Use `-- --history` to run only the notifier, card-click and History lifecycle check. CI runs the default harness in the `toast-wpf` job. The WPF executable checks hover/collapse, live arrivals, scrolling, reduced motion, four corners, dragging/reset and History. These checks exercise the Windows UI but do not establish live acceptance inside each Navisworks release. Build and live checks require the matching installed Autodesk SDK/application.
