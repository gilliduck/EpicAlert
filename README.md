# EpicAlert

Lightweight Windows 11 background tray application that monitors the Epic Games Store's public `freeGamesPromotions` API and sends native Windows 11 toast notifications (via **Windows App SDK**) whenever a new free game goes live.

## Features

- **No window clutter:** Runs quietly in the Windows 11 system tray with zero main window and no administrator privileges required.
- **Native Windows 11 Toasts (`Microsoft.WindowsAppSDK`):** Rich notifications with cached cover art, original price → local expiration time, and **Claim Free Game** / **All Free Games** action buttons.
- **Launcher-first click handling:** Opens `com.epicgames.launcher://store/...` when the Epic Games Launcher protocol is registered and its executable exists; automatically falls back to your default browser (`https://store.epicgames.com/...`) if unavailable or if launching throws an error.
- **Adaptive Scheduling:**
  - **Normal mode (30 min safety poll):** Routine weekly Thursday free games.
  - **Rapid mode (auto-enabled, 10 min safety poll):** Automatically activates whenever any active or upcoming offer has a window **≤ 48 hours** (e.g., Holiday 24-hour Mystery Games or multi-hour flash drops), when a `"Mystery Game"` placeholder is awaiting reveal, or within 30 minutes of a scheduled transition.
  - **Exact rollover wake-ups:** Sleeps until `startDate` / `endDate + 2m` (for Akamai CDN cache propagation), with fast `+2m / +3m / +5m` verification retries if a mystery reveal lags.
  - **Sleep/Wake & Reconnect Recovery:** Triggers a debounced check 10 seconds after Modern Standby/sleep resume or network reconnection, with exponential backoff (`1m → 2m → 5m → 15m → 30m`) on transient failures.
- **Deduplication & First Run:** Stores notified `"{offerId}::{startDateUtc}"` keys atomically in `%LocalAppData%\EpicAlert\state.json` so you never get duplicate alerts across restarts (while still alerting if Epic repeats a game in a future giveaway). First launch alerts on currently active free games by default.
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
| `settings.json` | Optional overrides (`Country`, `Locale`, `NormalPollMinutes`, `RapidPollMinutes`, `RolloverGraceMinutes`, `NotifyOnFirstRun`). |
| `state.json` | Persisted notification history and last successful check timestamp. |
| `cache\` | Locally cached hero images for Windows toast notifications (auto-pruned after 14 days). |
| `logs\epicalert.log` | Rolling diagnostic log (rotates at 2 MB). |
