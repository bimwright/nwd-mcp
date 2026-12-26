# Navisworks toast behavior

The toast follows the RVT activity-card behavior: an optical glass card that rests as two lines and expands on hover, downward or, without room below, upward as a mirror image; Success, Failed, Capture and Report counters, where a click on a counter filters the recent results; a status mark in the colour of the latest result; a light around the rim in the last 10 seconds; a latest-image thumbnail; a hover timeline with three visible rows; sanitized outcome and measured-duration tooltips; and motion that respects reduced-motion preferences and is off in a Remote Desktop session. The timeline follows incoming results at the bottom and preserves the reading position when scrolled back.

Toast settings provide independent horizontal/vertical corners, dragging (on unless `toastDragEnabled` is `false`) and reset. Position is relative to the owner window, persists atomically and is clamped to the monitors' work areas, also across monitors with mixed DPI. Toast display does not activate Navisworks. The status window's History button opens a searchable in-memory history with an outcome filter; a click on the card no longer opens it. History retains the latest 1,000 completed calls, including calls made with toast display disabled, and clears when the add-in exits.

The status window's Appearance (Light by default, or Dark) and Glass opacity (50-100 % in 2 % steps, default 80 %) are saved as `toastTheme` and `toastOpacity` and preview live; a legacy `auto` reads as Light. Its Reports button, and a report row on the expanded card, open the read-only Reports window over the reports the server saved, in the same theme. The gear at the right of the expanded card's footer opens the status window and keeps the card open.

The title names the app, its year and the agent of the latest call (for example `Navisworks 2025 | Claude`, the agent from the gateway's `client_name`) and also shows on the resting card; the Navisworks PID is added after it on a deliberate hover, independent of branding. The title of the History window keeps the gateway name (`nwd-mcp 2025`). **Pause for today** on the expanded card or in Status saves `toastSnoozedDate` and silences every card, errors included, in every Navisworks on the computer until local midnight. Pausing on the card keeps it open with **Resume**; Toasts on the ribbon and turning toasts on end the pause.

## Automated verification

The Status window reports a failed toast-duration save without changing the active duration. Apply remains available for retry; a successful retry clears the error and applies the saved duration.

```powershell
dotnet test tests/Bimwright.Nwd.Tests/Bimwright.Nwd.Tests.csproj
dotnet run --project tests/Bimwright.Nwd.Toast.Tests/Bimwright.Nwd.Toast.Tests.csproj
dotnet run --project tests/Bimwright.Nwd.Toast.Tests/Bimwright.Nwd.Toast.Tests.csproj -- --settings
```

The default run checks that a card shows, what it shows and where: its width, rows and text, the app and agent in the title, the latest image, the first position and the position beside the owner window, one card at a time, Pause/Resume, the Settings gear and status cards. It sends live results through the real notifier and host on the toast's own STA thread (`-- --delivery` runs only these), and verifies that the card keeps updating and closing on time while the host UI thread is blocked while History stays on the host thread (`-- --own-thread`). It also checks the "nwd-mcp is ready" card of the first session of the day (`-- --ready-card`), the Status window (`-- --settings`), History (`-- --history`), the Reports window (`-- --reports`) and the update window (`-- --update-notice`). CI runs the default harness in the `toast-wpf` job.

The card's motion and pointer behavior have no automated test in this repository: hover timing, animations, the drawing of the status mark, the rim light, scrolling, opening upward and dragging. The card files are rvt-mcp's with small changes, and rvt-mcp's CI runs those checks, on .NET 10. After porting a card change, look at the card with `-- --demo` and in Navisworks, which runs it on .NET Framework 4.8.

These checks exercise the Windows UI but do not establish live acceptance inside each Navisworks release. Build and live checks require the matching installed Autodesk SDK/application.
