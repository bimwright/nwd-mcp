# Navisworks Host UI, Toasts, and Reports

## Activity Toast Card

Navisworks Manage displays a single non-activating activity card for MCP commands.

- **Default visibility and duration:** On by default; stays visible for `20` seconds after the latest result (configurable to `10`, `20`, `30`, or `60` seconds).
- **Hover timeline:** Hovering pauses dismissal and smoothly expands a compact three-row view of the card's individually bordered outcomes (tool name, sanitized result, success/failure, and 24-hour `HH:mm:ss` completion time). Every outcome in the active card is kept oldest-above-newest with a thin scrollbar; scrolling back holds position while returning to the bottom resumes live following.
- **Title and PID reveal:** The card title shows the Navisworks year and the latest calling agent name (for example `nwd-mcp 2025` plus the client name from `clientInfo.name`). The Navisworks process ID fades in on deliberate hover, with or without branding.
- **Branding and reduced motion:** The BIMwright wordmark stays off unless **Show branding** (**Toast Brand**) is enabled. Animations respect the Windows reduced-motion setting.
- **Privacy and memory scope:** Hover summaries live in memory only and are discarded when the card closes or resets. They do not enable call recording or retain raw requests, response JSON, or script source. `nwd_health_check` does not appear on the card.

## Pause for Today

**Pause for today** (at the foot of the expanded card or in **Status**) silences every card, including errors, across every Navisworks Manage session on the machine until local midnight.

- On the expanded card, the button switches immediately to **Resume** so an accidental click can be undone in place.
- Clicking **Toasts** on the ribbon or turning toasts back on also ends the pause.
- The pause is stored as the local date in `toastSnoozedDate`. While active, `nwd_report_task_result` saves the report to disk and returns `toast_shown: false`.

## Bimwright Ribbon Tab and Status Window

The **Bimwright** ribbon tab in Navisworks Manage provides four controls:

- **Toasts:** Toggle the activity toast on or off.
- **Toast Brand:** Toggle the BIMwright wordmark on the card.
- **Record:** Host fallback toggle for legacy gateways that do not send a per-request call-log flag (current gateways override this per request via `--enable-call-log` / `--disable-call-log`).
- **Status:** Opens the Status window for connection state, History, and toast settings.

### Toast Position and Dragging

Inside **Status**, configure horizontal (`Left` / `Right`) and vertical (`Top` / `Bottom`) placement independently (default: top-left).

- Changes apply and save immediately; changing the corner clears any saved drag offset.
- Enable **Allow dragging the toast** to drag by the title row (a normal click still dismisses the card). Disabling drag snaps back to the corner without deleting the saved offset; re-enabling restores it. **Reset position** clears the offset.
- Positions are stored relative to the Navisworks window in DIP and clamped to the monitor work area. Bottom anchors expand upward (or flip to the opposite side when space is tight).
- Settings persist to `%LOCALAPPDATA%\Bimwright\nwd-mcp\nwdmcp.config.json`. Environment variables `BIMWRIGHT_NWD_ENABLE_TOAST` and `BIMWRIGHT_NWD_RECORD_CALLS` override those switches at next launch.

## In-Memory Session History

Clicking the activity card or clicking **History** in the Status window opens a searchable in-memory call history with an outcome filter.

- Retains the latest `1,000` completed calls, including calls executed while toasts are turned off.
- Clears when the Navisworks add-in exits.
- Automated WPF UI checks for toast placement, hover timeline, Pause/Resume, and History are documented in [docs/testing/toast-parity.md](testing/toast-parity.md).

## Agent Task Reports

When an agent completes a task that modified a document or surfaced items for review, it calls `nwd_report_task_result` once with a unique `task_id`, `outcome` (`completed`, `failed`, or `cancelled`), one-line `summary` (1-120 chars), and optional Markdown `body` (up to 32 KiB UTF-8).

- Displays a summary card on the Navisworks toast (when reachable and not paused) and saves the report under `%LOCALAPPDATA%\Bimwright\nwd-mcp\reports\`.
- Saved reports retain up to `500` entries by default (unless `BIMWRIGHT_KEEP_ALL_LOGS=1` is set) and can be read back with `nwd_get_report_history`.
- Document write responses carry `_report` reminders until `nwd_report_task_result` is called for that job.
