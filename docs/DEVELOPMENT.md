# Lyra HR Desktop — Developer Notes

## Local build

Requirements: Windows 10/11 x64 and .NET 8 SDK.

    dotnet restore src/LyraHR.Desktop/LyraHR.Desktop.csproj
    dotnet build src/LyraHR.Desktop/LyraHR.Desktop.csproj -c Release
    dotnet run --project src/LyraHR.Desktop/LyraHR.Desktop.csproj

## Self-contained publish

    dotnet publish src/LyraHR.Desktop/LyraHR.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts/publish

The Windows GitHub Actions workflow builds the app and creates an Inno Setup installer. The installer is a per-user installation and intentionally leaves the user's LocalAppData database directory untouched during uninstall.

## Current MVP features

- Modern Persian RTL WPF desktop UI with gradient dashboard cards, icon-led navigation, rounded panels, and styled data grids.
- Local SQLite employee and attendance database.
- Employee create/edit/archive/search.
- ESP32 JSON-lines serial transport (115200 baud).
- Device ping/status, fingerprint event processing, enrollment and deletion workflow.
- Alternating Entry/Exit policy with an 8-second per-fingerprint duplicate guard.
- Manual attendance entry with a mandatory reason.
- Date-filtered attendance event list.
- Per-employee work-hours summary for today, current month-to-date, or a custom date range.
- Work-hours summary includes employee number, name, department, number of days with completed work sessions, accumulated duration, unmatched entry count, and current-working status.
- Work-hours summary export to CSV and XLSX; raw attendance event export remains available.
- SQLite backup.

## Work-hours calculation rules

- For each employee, chronological Entry and Exit events are paired.
- Completed Entry→Exit intervals are accumulated for that employee; workdays are based on the Entry date.
- If the selected period includes today and an Entry has no Exit yet, elapsed time up to the current local time is shown and marked as currently working.
- Unmatched historical entries are not silently converted into hours; they are counted as incomplete and flagged for review.
- An Exit without a preceding Entry in the selected range is ignored.
- Overnight shifts crossing the selected range boundary are not yet prorated and require a future shift-aware calculation.

## Hardware validation still required

The CI build cannot validate the ESP32, MicroPython stdin polling, AS608 UART, fingerprint matching, or actual enrollment/deletion. These must be tested with the exact board, firmware, sensor, wiring, and Windows COM driver. The current firmware reports fingerprint IDs, not explicit Entry/Exit; direction is inferred by the desktop app.

## Current limitations

- Shift schedules, lateness/overtime/absence calculation.
- Overnight shift pairing and boundary proration.
- Jalali calendar controls and Persian PDF output.
- Employee CSV/XLSX import.
- User login, role-based permissions, and audit-log viewer.
- Editing/voiding attendance events with full before/after audit.
- Multi-device synchronization and network mode.
- Sensor-side ID inventory/reconciliation (the current firmware does not expose a list-IDs command).
- Robust command correlation IDs/timeouts and automatic reconnect strategy.

Do not treat this MVP as payroll software or a production-certified time clock until the outstanding items and physical-device tests are complete.


## Background operation and automatic device discovery

- The installer enables a per-user Windows startup entry by default. The tray menu can enable or disable this behavior later.
- Closing the main window hides it in the Windows notification area; attendance capture and the serial monitor continue running. Use the tray menu's explicit exit command to stop the application completely.
- The serial monitor scans available COM ports automatically and identifies the ESP32 from its JSON `boot` or `ready` message; it does not rely on a manually selected COM number.
- While connected and ready, the desktop sends periodic `ping` heartbeats. If the device stops responding or USB is removed, the port is closed and the monitor keeps scanning until the ESP32 returns.
- Heartbeats are paused while fingerprint enrollment or deletion is in progress so they do not interfere with firmware command handling.
