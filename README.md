# EpicAlert

Lightweight Windows 11 background tray application that monitors the Epic Games Store's public `freeGamesPromotions` API and displays persistent, non-focus-stealing alerts whenever a new free game goes live.

## Features

- **No window clutter:** Runs quietly in the Windows 11 system tray with zero main window and no administrator privileges required.
- **Persistent Custom Alert Window (pure WinForms, no Windows App SDK):** Rounded Windows 11 card (follows system Light/Dark mode) anchored bottom-right that **stays on screen until you Claim, Snooze, or Dismiss it** (or the offer expires). Uses `WS_EX_NOACTIVATE` + `ShowWithoutActivation` so it never steals focus while you type.
  - Displays cached cover art, original price → free countdown, and **Claim Free Game**, **Snooze (1h / 4h / 12h)**, **Dismiss**, and **All Free Games** actions (plus **Snooze All** / **Dismiss All** when multiple offers are active).
  - **Auto-dismiss on Claim:** Clicking **Claim Free Game** opens the offer and automatically clears the alert (configurable via `DismissOnClaim`).
  - **Fullscreen & Lock-Screen Deferral:** Defers popups during fullscreen games, videos, presentations, or locked sessions (`SHQueryUserNotificationState`) and surfaces them automatically when you return/unlock.
  - **Badged Tray Icon:** Shows a live unread count badge on the tray icon whenever alerts are pending (even while snoozed or deferred). Clicking the badged icon or **Show Pending Alerts (N)** brings the alert window right back.
- **Launcher-first click handling:** Opens `com.epicgames.launcher://store/...` when the Epic Games Launcher protocol is registered and its executable exists; automatically falls back to your default browser (`https://store.epicgames.com/...`) if unavailable or if launching throws an error.
- **Adaptive Scheduling:**
  - **Normal mode (30 min safety poll):** Routine weekly Thursday free games.
  - **Rapid mode (auto-enabled, 10 min safety poll):** Automatically activates whenever any active or upcoming offer has a window **≤ 48 hours** (e.g., Holiday 24-hour Mystery Games or multi-hour flash drops), when a `"Mystery Game"` placeholder is awaiting reveal, or within 30 minutes of a scheduled transition.
  - **Exact rollover wake-ups:** Sleeps until `startDate` / `endDate + 2m` (for Akamai CDN cache propagation), with fast `+2m / +3m / +5m` verification retries if a mystery reveal lags.
  - **Sleep/Wake & Reconnect Recovery:** Triggers a debounced check 10 seconds after Modern Standby/sleep resume or network reconnection, with exponential backoff (`1m → 2m → 5m → 15m → 30m`) on transient failures.
- **Crash/Reboot-Safe Alert State & Deduplication:** Unacknowledged offers are stored in `PendingAlerts` inside `%LocalAppData%\EpicAlert\state.json` and reappear after restarts or reboots until claimed, dismissed, or expired. Once acknowledged, `"{offerId}::{startDateUtc}"` keys prevent duplicate alerts across restarts (while still alerting if Epic repeats a game in a future giveaway). First launch alerts on currently active free games by default.
- **Auto-detected region:** Uses your Windows region (`RegionInfo.CurrentRegion`) and UI culture unless overridden in `settings.json`.

## Build, Test & Publish

Requires the **.NET 10 SDK** on Windows 10/11 (x64).

```powershell
# Build entire solution
dotnet build EpicAlert.slnx

# Run unit tests
dotnet test EpicAlert.slnx

# One-shot live API check (prints active/upcoming offers and next scheduled poll)
dotnet run --project src\EpicAlert.App -- --check-once

# Publish Release build to .\publish
.\publish.ps1
```

Once published, run `publish\EpicAlert.App.exe` and use the tray icon right-click menu to toggle **Start with Windows** (adds/removes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\EpicAlert`).

## Configuration & Logs

All runtime files live under `%LocalAppData%\EpicAlert\`:

| File | Purpose |
| :--- | :--- |
| `settings.json` | Optional overrides (`Country`, `Locale`, `NormalPollMinutes`, `RapidPollMinutes`, `RolloverGraceMinutes`, `NotifyOnFirstRun`, `DeferDuringFullscreen`, `DismissOnClaim`, `DefaultSnoozeMinutes`). |
| `state.json` | Persisted unacknowledged `PendingAlerts`, acknowledged `NotifiedOffers` history, and last successful check timestamp. |
| `cache\` | Locally cached hero images for alert cards (auto-pruned after 14 days). |
| `logs\epicalert.log` | Rolling diagnostic log (rotates at 2 MB). |
