# Lyra HR — Windows Attendance Application
## Product Requirements, Architecture & Delivery Specification

- **Document status:** Baseline specification (Phase 0 — documentation only)
- **Product:** Lyra HR Desktop
- **Repository:** `neovachain-eng/lyra-hr`
- **Target platform:** Windows 10/11, x64
- **Hardware protocol baseline:** The supplied ESP32 MicroPython firmware for AS608
- **Language/UI:** Persian (RTL) first; extensible for other locales
- **Connectivity model:** Local/offline-first; no cloud dependency in the initial release

---

## 1. Purpose and scope

Lyra HR is a Windows desktop application for employee management and fingerprint-based attendance. It communicates with an ESP32 running MicroPython and an AS608 fingerprint sensor over the ESP32 USB serial connection.

This document defines the product behavior, data model, serial protocol contract, attendance rules, reporting/export requirements, security expectations, packaging strategy, test plan, and implementation roadmap. It is a specification, not a claim that the desktop application or installer has already been implemented.

### 1.1 Main goals

1. Manage employees and their employment status.
2. Enroll and remove employee fingerprints through the connected AS608 sensor.
3. Record employee attendance events received from ESP32.
4. Interpret raw fingerprint matches as attendance entry/exit events using configurable rules.
5. Correct and audit attendance records with permissions and reason tracking.
6. Produce simple, filterable reports and export them to common formats.
7. Work without an internet connection and preserve data locally.
8. Deliver a Windows installer and a runnable application that does not require the end user to install Python.

### 1.2 Out of scope for the first release

- Payroll calculation, tax, insurance, salary advances, and payslips.
- Face recognition, GPS/geofencing, cloud synchronization, or mobile applications.
- Network-wide multi-terminal synchronization.
- Capturing or storing raw fingerprint images/templates in the desktop database.
- Changing the ESP32 firmware protocol without a documented versioned change.
- Automatic firmware flashing or OTA updates.

---

## 2. Source-of-truth hardware and firmware

The current hardware firmware is MicroPython on a classic ESP32 / ESP32-WROOM connected to an AS608 sensor.

### 2.1 Wiring documented by the firmware

| AS608 | ESP32 |
|---|---|
| TX | GPIO16 (UART2 RX) |
| RX | GPIO17 (UART2 TX) |
| GND | GND |
| VCC | External supply matching the exact sensor-board specification |

The sensor UART is initialized on UART2. The firmware starts by trying common baud rates (57600, 115200, 38400, 19200, 9600), verifies the sensor password, reads parameters, and attempts to set the sensor to 115200 baud. The USB serial host protocol is intended to operate at 115200 baud.

**Electrical caution:** The sensor supply voltage must be confirmed from the exact AS608 board. Do not assume that every AS608 breakout has the same power requirements. TX/RX are crossed between devices and grounds must be common.

### 2.2 Responsibility boundary

- **ESP32 + AS608:** acquire a fingerprint, search the sensor's template store, and emit the matched numeric fingerprint ID and confidence score.
- **Windows application:** map fingerprint IDs to employees, timestamp and classify attendance, persist records, manage employees, show status, apply corrections, and generate reports.
- The firmware does not know employee names, departments, shifts, or whether a match represents entry or exit.
- The current firmware stores biometric templates in the sensor. The desktop application stores the mapping between a sensor fingerprint ID and an employee record; it must not pretend that the employee database contains the biometric template.

### 2.3 Firmware limitations observed in the supplied source

The current `main.py` implements `ping`, `enroll`, and `delete` commands. It does **not** implement a command to list all enrolled sensor IDs, export templates, clear all sensor templates, set the clock, or explicitly mark entry versus exit. The desktop application must not send undocumented commands or assume those capabilities exist.

The firmware declares `HOST_BAUDRATE = 115200`; the host application should use 115200 baud as the protocol setting. Actual USB serial behavior must be validated on the target ESP32/MicroPython build.

---

## 3. Serial communication contract (current protocol)

### 3.1 Transport and framing

- Physical link: ESP32 USB serial port (COMx on Windows).
- Encoding: UTF-8 JSON.
- Framing: one JSON object per line, terminated by newline.
- Host baud rate: 115200.
- Host sends command objects to the ESP32.
- ESP32 sends event objects to the host.
- The desktop must use a single serial reader loop and must not allow UI code to read from the port concurrently.
- Ignore blank lines. Handle partial reads, multiple lines in one read, malformed JSON, and reconnects without crashing.
- Preserve the raw line in diagnostic logs when parsing fails, with secrets excluded (the current protocol contains no host credential).

### 3.2 Commands sent by Windows to ESP32

| Command | JSON line | Purpose | Expected response |
|---|---|---|---|
| Ping | `{"cmd":"ping"}` | Check command channel and ask sensor template count | `ready` and possibly `sensor_warning` |
| Enroll | `{"cmd":"enroll","id":12}` | Enroll a new fingerprint under numeric ID 12 | `enroll_started`, progress events, then success/error |
| Delete | `{"cmd":"delete","id":12}` | Delete fingerprint template with ID 12 | `delete_success` or `delete_error` |

The ID must be an integer within the sensor capacity reported by the firmware. The current code defaults capacity to 300 and validates IDs as zero-based values from 0 to capacity minus one. The application must use the actual reported capacity and must not hard-code 300 as guaranteed hardware capacity.

### 3.3 Events emitted by ESP32

| Event | Important fields | Desktop behavior |
|---|---|---|
| `boot` | `message` | Show device starting state |
| `ready` | `capacity`, `baudrate`, `template_count`, `command_reader` | Mark device ready only when command channel is available; show reported values |
| `sensor_error` | `message` | Show sensor/connection fault; keep UI alive and continue monitoring |
| `sensor_warning` | `message` | Show non-fatal warning and add diagnostic entry |
| `fingerprint` | `id`, `confidence` | Resolve ID to employee and record a raw match |
| `unknown_fingerprint` | none | Show unknown fingerprint; do not create an employee attendance record |
| `enroll_started` | `id` | Start enrollment workflow |
| `enroll_progress` | `stage`, `message` | Display guided instruction to the operator |
| `enroll_success` | `id`, `template_count` | Commit/confirm employee-to-ID mapping after verifying operation |
| `enroll_error` | `id`, `message` | Keep mapping unchanged and show actionable error |
| `delete_success` | `id`, `template_count` | Mark mapping as removed only after device confirmation |
| `delete_error` | `id`, `message` | Keep mapping and report failure |
| `command_error` | `message` | Show protocol/command error |

### 3.4 Enrollment stages

The firmware emits progress stages including:
- `first_scan`: place finger on the sensor.
- `remove`: remove finger fully.
- `second_scan`: place the same finger again.
- `matching`: firmware compares the two captures.
- `saving`: template is stored in sensor memory.
- `remove_after_enroll`: remove finger so normal scanning resumes.

The UI must display the firmware's `message` field as the primary instruction, and must not report enrollment as successful until `enroll_success` is received.

### 3.5 Serial state machine and resilience

Recommended states: Disconnected → Connecting → PortOpen/WaitingForBoot → Ready; on fault, transition to Recovering and retry with bounded backoff. The UI should distinguish:
- COM port not found / device unplugged.
- Port busy (another program such as Thonny or a serial monitor has it open).
- Port open but no valid firmware events.
- ESP32 booted but command reader unavailable.
- Sensor not responding.
- Ready.

On disconnect, close and dispose the serial handle, mark the terminal unavailable, and retry only according to user settings. Do not silently drop queued enrollment/deletion operations. A command in progress that loses its response must be shown as **unknown outcome** and reconciled with the sensor before retrying; blindly retrying enrollment can create inconsistent mappings.

---

## 4. Attendance semantics

### 4.1 Critical protocol constraint

The firmware emits a `fingerprint` match only. It does not emit `entry` or `exit`. The desktop application must derive the event direction using an explicit attendance policy. The UI must always show whether direction was automatically inferred or manually corrected.

### 4.2 Initial direction policy

Provide configurable policies, with a safe default:
1. **Alternating mode:** first valid scan in an attendance day/shift is Entry, next is Exit, then Entry, and so on.
2. **Entry-only terminal / Exit-only terminal:** administrator assigns a terminal role; useful when separate devices exist.
3. **Manual classification:** operator chooses Entry or Exit for a captured match.

For the initial single-terminal deployment, alternating mode is the default proposal. It must include a configurable duplicate-scan suppression interval and a minimum interval between a person's accepted events. The interval is an application setting, not a firmware guarantee.

If the employee has an unmatched Entry from the current shift/day, the next accepted scan may be Exit. If there is no open attendance interval, classify as Entry. Never create a negative duration. Ambiguous or out-of-order scans must be flagged for review rather than silently rewriting history.

### 4.3 Attendance record fields

Each accepted event should preserve:
- Employee ID and display name snapshot.
- Fingerprint slot ID.
- Event type: Entry or Exit.
- Local timestamp with timezone/offset stored consistently.
- Source terminal/device identifier.
- Confidence score as received from firmware.
- Origin: fingerprint, manual entry, or correction.
- Status: normal, duplicate-suppressed, pending-review, corrected, or voided.
- Operator and reason for manual correction, when applicable.
- Created-at and updated-at timestamps.

Raw sensor events and accepted attendance events should be separate records so diagnostics and duplicate handling do not erase evidence.

### 4.4 Time and calendar

- Store timestamps in a consistent machine-readable representation (UTC or offset-aware ISO 8601) and render in the configured local timezone.
- Persian UI should support Jalali date display and Jalali date-range filtering.
- Export must state the timezone and calendar used.
- Handle daylight-saving/timezone changes and system-clock corrections explicitly.
- The ESP32 firmware does not supply timestamps; the Windows host clock is authoritative for the current protocol. A warning should be available if Windows time appears incorrect.

### 4.5 Missing or exceptional events

Support manual attendance insertion and correction for:
- Missing Entry or Exit.
- Forgotten fingerprint / sensor unavailable.
- Wrong inferred direction.
- Duplicate event.
- Employee working outside the normal shift.
- Approved absence, leave, mission, or holiday annotation (full leave workflow can be staged).

Every manual change requires a reason and is written to an audit log. Never overwrite the original raw event.

---

## 5. Employee management

### 5.1 Employee directory

Fields:
- Employee number (unique, required).
- First and last name (required).
- Optional display name.
- Mobile and email.
- Department/team and job title.
- Hire date.
- Employment status: active, inactive, suspended, archived.
- Optional notes.
- Created/updated timestamps.

Employee deletion should be soft-delete/archive by default so historical attendance remains intact.

### 5.2 Fingerprint assignment

- An employee may have one or more fingerprint slots if enabled by product settings; first release may start with one slot per employee.
- A sensor slot ID must be unique among active mappings for the connected device.
- Enrollment starts from an employee record and a selected free slot.
- Mapping is persisted only after `enroll_success`.
- Deletion requires explicit confirmation and successful `delete_success`.
- If a sensor operation succeeds but the desktop crashes before persisting its mapping, recovery must provide a reconciliation workflow. Since the current firmware cannot list IDs, the operator may need to consult known assignments and perform controlled re-enrollment/deletion.
- Display the sensor-reported capacity and template count, but explain that template count is not a full inventory of IDs.

### 5.3 Employee lifecycle

Deactivating an employee blocks new enrollment and marks their record inactive but does not delete historical attendance. Removing a fingerprint from the sensor is a separate, explicit action.

---

## 6. Shifts, schedules, and attendance calculations

The first release should support a simple configurable schedule model:
- Workweek and working days.
- Shift start and end.
- Grace period for lateness.
- Early departure threshold.
- Break duration (optional in first release).
- Overnight shifts crossing midnight.
- Holiday calendar and exception days.
- Per-employee or per-department schedule assignment.

Calculations:
- First Entry and last Exit per shift.
- Worked duration from valid Entry/Exit pairs.
- Missing Entry/Exit flags.
- Late arrival and early departure.
- Overtime as a reportable value, not payroll.
- Daily, weekly, monthly, and custom-period summaries.

All calculation rules must be configurable and versioned. Changing a shift rule must not silently mutate historical raw events; recalculation should be explicit and auditable.

---

## 7. Desktop application screens

### 7.1 Dashboard

- Today's attendance overview: present, absent (only where schedule data makes this meaningful), late, currently inside, missing Exit.
- Device connection and sensor health.
- Recent attendance stream.
- Quick employee search.
- Warnings requiring review.

### 7.2 Employees

- Search, filter, add, edit, archive, and view employee.
- Employee detail with fingerprint assignment status and attendance history.
- Bulk import from CSV/XLSX with validation and duplicate detection.
- Do not silently merge employees with matching names.

### 7.3 Device and fingerprint center

- COM-port selection and refresh.
- Connect/disconnect and connection status.
- Ping and display capacity, baud rate, template count, command-reader status.
- Enrollment wizard with live progress.
- Delete fingerprint wizard with confirmation.
- Unknown fingerprint event display.
- Serial diagnostic log with copy/export.
- No arbitrary command console in the normal user UI.

### 7.4 Attendance

- Live attendance feed.
- Day/week/month/custom date filters.
- Entry/Exit timeline per employee.
- Manual add/correct/void with mandatory reason.
- Review queue for ambiguous events.
- Search by employee number/name/fingerprint ID.

### 7.5 Reports

- Daily attendance register.
- Employee attendance card for a date range.
- Monthly summary.
- Late arrivals and early departures.
- Missing Entry/Exit.
- Absence report based on assigned schedules.
- Overtime summary.
- Device/unknown fingerprint diagnostics.
- Export current filtered view and report.

### 7.6 Settings and administration

- Company/organization profile.
- Local timezone and calendar display.
- Attendance direction policy and duplicate interval.
- Workweek, shifts, grace periods, holidays.
- COM port and serial settings (default 115200).
- Database backup/restore.
- User accounts and permissions.
- Audit log and application diagnostics.

---

## 8. Data storage and backup

### 8.1 Initial storage recommendation

Use a local SQLite database. It is suitable for a single-PC, offline-first desktop deployment and avoids a separate database server. The database must be stored under the user's application data directory, not beside the executable or inside a temporary installer folder.

Recommended logical tables:
- `employees`
- `departments`
- `fingerprint_slots`
- `devices`
- `raw_device_events`
- `attendance_events`
- `shifts`
- `employee_shift_assignments`
- `holidays`
- `attendance_adjustments`
- `app_users`
- `roles_permissions`
- `audit_logs`
- `app_settings`
- `schema_migrations`

Use foreign keys, transactions, indexes for employee/date queries, and schema migrations. Attendance and audit data must not be physically deleted by routine UI operations.

### 8.2 Backup and restore

- One-click backup to a user-selected location.
- Automatic rolling backups with configurable retention.
- Backup should include database and required configuration, not transient logs by default.
- Restore must validate file integrity and schema version before replacing active data.
- Before restore, create a safety backup of the current database.
- Provide CSV/XLSX exports separately; exports are not a substitute for a restorable database backup.

---

## 9. Reports and export UX

Export must be simple and discoverable: every report has an **Export** action and remembers the last used folder (where safe).

Formats:
- CSV (UTF-8; Excel-compatible encoding option if needed).
- XLSX (formatted headers, date/time columns, filters, frozen header row).
- PDF (print-ready Persian RTL layout, page numbers, report title, date range, generation time).
- Optional print preview.

Export rules:
- Respect current filters and sort order.
- Include applied date range, timezone, and calendar in report metadata.
- Show a preview/row count before writing.
- Never silently truncate; warn if a format has limits.
- Use Persian digits in display where configured, but stable numeric values in machine-oriented CSV fields.
- Provide a clear success message and an Open Folder action.

---

## 10. Users, roles, and audit

Initial roles:
- **Administrator:** full settings, users, employees, devices, attendance, backup/restore.
- **HR operator:** employees, enrollment, attendance review and reports; no system-level settings unless granted.
- **Viewer:** read-only dashboards, employee data permitted by policy, and reports.

Require login/PIN or password for privileged operations. Store password hashes using a modern password-hashing algorithm; never store plaintext passwords. Provide automatic lock after inactivity as a configurable setting.

Audit events include login/logout, employee create/update/archive, fingerprint enroll/delete, manual attendance add/edit/void, shift/rule changes, exports, backup/restore, and user/permission changes.

---

## 11. Proposed implementation architecture

### 11.1 Recommended stack

The existing repository history/context identifies this as a Windows desktop HR project. The implementation should preserve a native Windows experience rather than turn the product into a web app.

**Proposed baseline:** C# / .NET 8 WPF, MVVM, SQLite, and `System.IO.Ports` for serial communication. Persian RTL support should be designed into the UI from the start. This is a proposed implementation choice to confirm during implementation, not a feature already present in the repository.

Why:
- Native Windows desktop behavior and reliable COM-port access.
- Strong typing for the serial protocol and attendance domain.
- Straightforward Windows installer and self-contained deployment.
- No need to install Python or run a local web server on the customer PC.

Suggested layers:
- Presentation: WPF views, view models, navigation, RTL resources.
- Application: use cases and validation.
- Domain: employee, device, fingerprint assignment, attendance, shift, report rules.
- Infrastructure: serial adapter, SQLite repositories, export services, logging, backup.
- Installer/build: Windows x64 self-contained publish plus installer packaging.

### 11.2 Serial adapter design

Define an interface such as `IFingerprintDevice` with connect, disconnect, ping, enroll, delete, and event stream. Implement `Esp32MicroPythonSerialDevice` for the current JSON-lines protocol. Keep protocol parsing independent from UI and database code.

The serial reader should:
1. Open the selected COM port at 115200.
2. Read bytes continuously on a background task.
3. Split by newline and parse each complete JSON object.
4. Validate `event` and required fields.
5. Publish typed events to the application layer.
6. Log malformed or unknown messages without terminating the reader.
7. Close cleanly on application exit and recover from unplug/replug.

Only one component owns the serial port. UI commands go through a serialized command queue to avoid interleaving JSON lines.

### 11.3 Attendance processing pipeline

Raw serial event → protocol validation → fingerprint slot lookup → employee lookup → duplicate suppression → direction policy → attendance event transaction → dashboard/report refresh → audit/diagnostic record.

Unknown IDs and unknown fingerprints must not create attendance for an arbitrary employee. If a slot is mapped to an inactive employee, flag it for review.

---

## 12. Windows installer and release packaging

Target deliverable:
- A signed or clearly identified Windows x64 installer (code signing can be added when a certificate is available).
- Start Menu shortcut and optional desktop shortcut.
- Uninstaller.
- Application data remains after uninstall unless the user explicitly selects data removal.
- Upgrade path preserves database and settings.
- No Python installation required on end-user computers.

Proposed packaging:
1. Publish the WPF app as a self-contained Windows x64 deployment.
2. Build an installer using a Windows installer authoring tool such as Inno Setup.
3. Build and test on Windows CI; do not assume a Linux build can produce a valid Windows executable.
4. Include version, publisher, release notes, and checksum.
5. Test clean install, upgrade, uninstall, and reinstall while preserving the database.

The installer and EXE are future deliverables; this documentation-only phase does not create them.

---

## 13. Reliability, privacy, and security

- Keep attendance storage local and functional offline.
- Do not transmit employee or attendance data to a cloud service in the first release.
- Do not store fingerprint images or biometric templates in SQLite.
- Restrict access to database files using Windows user-profile permissions.
- Validate all serial event fields and numeric ranges.
- Protect against malformed JSON, partial lines, COM-port contention, unplug events, and application shutdown during writes.
- Use database transactions for employee/fingerprint mapping and attendance changes.
- Avoid duplicate events and retain rejected/ignored event diagnostics.
- Provide explicit confirmation for destructive device operations.
- Keep diagnostic logs bounded and rotate them.
- Backups may contain personal data; warn users before exporting or sharing them.

---

## 14. Acceptance criteria

### Hardware/protocol
- [ ] App detects available COM ports and can connect to the target ESP32.
- [ ] App sends `{"cmd":"ping"}` and parses `ready`.
- [ ] Device status distinguishes unavailable command reader from a ready device.
- [ ] App handles boot, sensor warnings/errors, malformed JSON, and disconnect/reconnect.
- [ ] Enrollment UI follows all progress stages and commits mapping only on success.
- [ ] Delete mapping changes only after device confirmation.
- [ ] A matched fingerprint resolves to the correct employee ID.
- [ ] Unknown fingerprint and unmapped ID never create a false employee record.

### HR/attendance
- [ ] Employee CRUD, archive, search, and import work.
- [ ] Entry/Exit inference follows configured policy and is visible to operators.
- [ ] Duplicate scans are suppressed according to configuration.
- [ ] Manual correction requires a reason and is audited.
- [ ] Daily/monthly/custom reports match stored attendance events.
- [ ] Overnight shifts and missing Entry/Exit are handled.

### Export/backup
- [ ] CSV and XLSX export preserve filters and Persian text.
- [ ] PDF is readable in Persian RTL.
- [ ] Database backup can be restored in a clean installation.
- [ ] Upgrade/uninstall does not accidentally delete user data.

### Packaging
- [ ] Windows x64 installer works on a clean Windows 10/11 machine.
- [ ] End user does not need Python or developer tools.
- [ ] COM port permissions and driver troubleshooting are documented.
- [ ] App starts and operates without internet access.

---

## 15. Test strategy

1. **Protocol unit tests:** valid event lines, missing fields, wrong types, malformed JSON, unknown event names, partial/multiple lines.
2. **Serial integration tests:** actual ESP32, device unplug/replug, COM port busy, ESP32 reset, sensor absent, wrong wiring, sensor baud mismatch.
3. **Enrollment tests:** success, first scan timeout, removal timeout, second scan mismatch, full sensor capacity, duplicate slot.
4. **Attendance tests:** first scan, second scan, duplicate suppression, unknown fingerprint, inactive employee, out-of-order event, overnight shift, manual correction.
5. **Persistence tests:** process crash during write, backup/restore, schema migration, archive without losing history.
6. **Export tests:** Persian names, Persian dates, large result sets, empty report, CSV quoting, XLSX formatting, RTL PDF.
7. **Installer tests:** clean install, upgrade, repair/reinstall, uninstall with data retained, Windows user without admin rights where supported.

A physical-device acceptance run is mandatory before calling the product production-ready. Emulator or mocked serial tests do not replace testing with the exact ESP32, MicroPython build, AS608 board, wiring, and Windows COM driver.

---

## 16. Delivery roadmap

### Phase 0 — Specification and source capture (current)
- Record product requirements and architecture.
- Preserve the exact supplied firmware files in the repository.
- Establish the protocol contract and its current limitations.

### Phase 1 — Foundation
- Create solution structure, app shell, Persian RTL navigation, SQLite schema/migrations, logging, and settings.
- Implement serial protocol parser and device state machine with mock transport.

### Phase 2 — Device integration
- Implement COM-port connection, ping, event stream, diagnostics, reconnect.
- Validate on real ESP32 + AS608.

### Phase 3 — Employee and fingerprint management
- Employee directory and detail.
- Enroll/delete workflows and safe mapping recovery.

### Phase 4 — Attendance engine
- Raw event pipeline, Entry/Exit policy, duplicate suppression, manual correction, audit log.

### Phase 5 — Reports and exports
- Dashboard, attendance views, CSV/XLSX/PDF, import, backup/restore.

### Phase 6 — Installer and release
- Windows x64 publish, installer, upgrade/uninstall tests, release artifact and checksum.

---

## 17. Open decisions to confirm during implementation

These are intentionally not invented by the firmware source:
1. Whether the production terminal is one shared device or separate Entry and Exit devices.
2. Exact attendance day boundary and whether shifts can cross midnight.
3. Default duplicate-suppression interval.
4. Whether one employee may register multiple fingers in the first release.
5. Required employee fields and whether employee import template should match an existing HR spreadsheet.
6. Whether Persian/Jalali is mandatory for all reports or a selectable display option.
7. Whether the app is single-user on one PC or requires multiple Windows accounts/roles.
8. Exact AS608 board power specification and final sensor capacity.
9. Whether the current ESP32 firmware is the deployed, production-approved version.

---

## 18. Firmware source files

The exact files supplied for this specification are preserved under `docs/firmware/`:

- [`boot.py`](firmware/boot.py) — MicroPython boot hook supplied by the user.
- [`main.py`](firmware/main.py) — complete AS608 attendance firmware supplied by the user (the uploaded filename was `main(1).py`; repository copy is normalized to `main.py` because the firmware comments instruct saving it to the ESP32 as `main.py`).

Do not edit these copies as part of desktop-app work unless a firmware change is explicitly requested. Any future firmware revision must be versioned, reviewed against the protocol tables in this document, and accompanied by compatibility tests.

---

## 19. External technical reference

- [PyInstaller documentation](https://pyinstaller.org/en/stable/) is relevant only if a Python desktop implementation is selected. The proposed native WPF/.NET architecture does not require PyInstaller. A self-contained .NET publish and Windows installer are the current recommendation.
