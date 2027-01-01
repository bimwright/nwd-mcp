# Navisworks Host UI, Toasts, and Reports

## Activity Toast Card

Navisworks Manage displays a single non-activating activity card for MCP commands.

- **Glass card and counters:** An optical-glass card (300 DIP wide, the `rvt-mcp` look) rests as two lines, the app line and the latest tool, and expands on a deliberate hover. Hover over the card for the **Success / Failed / Capture / Report** counts (named without dots); clicking a counter on the expanded card shows only those calls, and clicking it again shows all. Clicking the card body does nothing; clicking `x` dismisses it.
- **Ready for the day:** The first Navisworks session of each day, by the computer's own clock, shows `nwd-mcp is ready` with the Navisworks year for 20 seconds, once per computer and only while MCP is running. A session where toasts are off or paused stays quiet and leaves the card to the next session of the day. The day is kept in `%LOCALAPPDATA%\Bimwright\nwd-mcp\ready-shown.txt`.
- **Default visibility and duration:** On by default; stays visible for `20` seconds after the latest result (configurable to `10`, `20`, `30`, or `60` seconds). A card that holds an agent report uses the same duration.
- **Hover timeline:** Hovering pauses dismissal and smoothly expands a compact three-row view of the card's individually bordered outcomes (tool name, sanitized result, success/failure, and 24-hour `HH:mm:ss` completion time). Every outcome in the active card is kept oldest-above-newest with a thin scrollbar; scrolling back holds position while returning to the bottom resumes live following.
- **Footer:** The expanded card ends with **Pause for today** on the left and a gear on the right that opens **Status**; the card stays open. Leaving the expanded card collapses it.
- **Thumbnails:** Image captures show in a 156 px slot with a thin rounded frame, without cropping or dark side bars.
- **Appearance:** **Appearance** in Status is **Light** (default) or **Dark** and also themes the Reports window; **Glass opacity** sets the card's glass from 50 % to 100 % in 2 % steps (default 80 %). Both preview live and are saved as `toastTheme` and `toastOpacity`; a legacy `auto` reads as Light.
- **App line and PID reveal:** Every card names its app, year and latest calling agent (for example `Navisworks 2025 | Claude`, with the agent from `clientInfo.name`), so toasts from several hosts are told apart at a glance. The Navisworks process ID fades in on deliberate hover, with or without branding.
- **Latest result at a glance:** The mark on the left is a green tick for a success, a blue tick for a capture, a violet tick for an agent report and a red cross for anything that failed.
- **Coming and going:** A new card slides in from above and leaves the same way. A card that opens upward comes from below instead. Later results update the same card without sliding it.
- **Time left:** A thin streak of light runs once around the card in the last 10 seconds of the idle time; the card closes when it is back at the middle of the left edge. A new result takes it away, because the card then stays longer. It is hidden while the pointer is on the card.
- **Opens where there is room:** The card opens downward. When the full card, with a capture, does not fit below it and there is more space above, it opens upward as a mirror image. The header stays under the pointer either way, and the direction is checked again after each drag or corner change.
- **Branding and reduced motion:** The BIMwright wordmark stays off unless **Show branding** (**Toast Brand**) is enabled. Animations respect the Windows reduced-motion setting and are off in a Remote Desktop session.
- **Bursts:** Results that arrive in quick succession update the card at most once every 60 ms; the last result always shows, and History records every call.
- **Own thread:** The activity card runs on its own background STA thread with no Navisworks owner window, so it keeps drawing, responds to the pointer and closes on time even while Navisworks is busy loading or updating a model. Status, History, Reports and the update window stay on Navisworks' UI thread; clicking Settings or a report row while Navisworks is busy opens that window once Navisworks is free. When Navisworks is minimized, hidden or blocked by a dialog, the card hides within about 0.1 s.
- **Privacy and memory scope:** Hover summaries live in memory only and are discarded when the card closes or resets. They do not enable call recording or retain raw requests, response JSON, or script source. `nwd_health_check` does not appear on the card.

## Pause for Today

**Pause for today** (at the foot of the expanded card or in **Status**) silences every card, including errors, across every Navisworks Manage session on the machine until local midnight.

- On the expanded card, the button switches immediately to **Resume** so an accidental click can be undone in place.
- Clicking **Toasts** on the ribbon or turning toasts back on also ends the pause.
- The pause is stored as the local date in `toastSnoozedDate`. While active, `nwd_report_task_result` saves the report to disk and returns `toast_shown: false`.

## Bimwright Ribbon Tab and Status Window

The **Bimwright** ribbon tab in Navisworks Manage provides three controls:

- **Toasts:** Toggle the activity toast on or off.
- **Toast Brand:** Toggle the BIMwright wordmark on the card.
- **Status:** Opens the Status window.

The Status window has three tabs and does not block Navisworks. It follows changes made on the ribbon or the card while it is open. Every choice applies and is saved at once; a choice that cannot be saved says so on its row. Escape closes the window.

- **General:** whether the add-in listens, the time of the last MCP call, target id and port, buttons for **Call history** and **Reports**, whether this Navisworks allows `send_code` and is locked read-only (a gateway can restrict its own calls further), and the config file path. The gateway opens a connection for each call and closes it, so the window shows the last call rather than a permanent "connected" state.
- **Toast:** notifications, Pause for today, branding, appearance, glass opacity, position and duration. The gear on the card opens this tab.
- **About:** version, license and links.

Call log files are turned on by the MCP client with `--enable-call-log`, not in Navisworks; see [configuration.md](configuration.md#call-logging-and-retention).

### Toast Position and Dragging

On the **Toast** tab of **Status**, configure horizontal (`Left` / `Right`) and vertical (`Top` / `Bottom`) placement independently (default: top-left).

- Changes apply and save immediately; changing the corner clears any saved drag offset.
- **Allow dragging the card** is on by default. Turning it off snaps back to the corner without deleting the saved offset; turning it on restores it. **Reset position** clears the offset. A drop is kept even when the mouse capture is lost after the drag started.
- The card can be dragged to any monitor, including mixed DPI and monitors left of or above the main one. Positions are stored relative to the Navisworks window in DIP and clamped to the monitors' work areas; a card left on a monitor that was unplugged comes back inside the nearest work area. The place of the card decides whether it opens downward or upward, not the corner.
- Settings persist to `%LOCALAPPDATA%\Bimwright\nwd-mcp\nwdmcp.config.json`. The environment variable `BIMWRIGHT_NWD_ENABLE_TOAST` overrides the notifications switch at next launch.

## In-Memory Session History

**Call history** in the Status window opens a searchable in-memory call history with an outcome filter.

- Retains the latest `1,000` completed calls, including calls executed while toasts are turned off.
- Clears when the Navisworks add-in exits.
- Automated WPF UI checks for toast content and placement, Pause/Resume, appearance, History, and the Reports window are documented in [docs/testing/toast-parity.md](testing/toast-parity.md).

## Agent Task Reports

When an agent completes a task that modified a document or surfaced items for review, it calls `nwd_report_task_result` once with a unique `task_id`, `outcome` (`completed`, `failed`, or `cancelled`), one-line `summary` (1-120 chars), and optional Markdown `body` (up to 32 KiB UTF-8).

- Saves the report under `%LOCALAPPDATA%\Bimwright\nwd-mcp\reports\`, then shows it as a row on the Navisworks toast (when reachable and not paused). The row counts under **Success** and the violet **Report** counter; clicking it opens that report in the **Reports** window and keeps the card open.
- The read-only **Reports** window (also **Reports** in Status) lists the saved reports by day, filters by the open document or shows all documents, and shows each report's Markdown body with the write tools recorded for it. **Share** exports a portable `.bwreport` file (agent-written body only, without local recorded calls or session paths; secrets masked; 2 MiB max; remembered **From** name saved as `reportsShareFrom`); **Import** or dragging `.bwreport` files onto the window stores them under `%LOCALAPPDATA%\Bimwright\nwd-mcp\reports\imported\` (up to 200 files, matched by normalized model filename for the **Open document** filter, invisible to `nwd_get_report_history`). **Copy text** copies a report; **Delete** asks to confirm. It follows the toast's Light/Dark appearance, and its size, place, view mode and text size are saved as `reportsWindow`.
- Saved reports retain up to `500` entries by default (unless `BIMWRIGHT_KEEP_ALL_LOGS=1` is set) and can be read back with `nwd_get_report_history`. Note: `nwd-mcp` reports do not carry element hyperlinks in v1, so shared reports are read-only for review.
- Document write responses carry `_report` reminders until `nwd_report_task_result` is called for that job.
