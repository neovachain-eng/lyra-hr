# Lyra HR — Implementation Status

**Current work branch:** feature/windows-desktop-mvp  
**Desktop PR:** #2  
**Build target:** Windows x64, .NET 8 WPF  
**Status:** Manual timestamped attendance, pending-entry correction, automatic end-of-day checkout, and automated attendance workflow tests implemented; latest Windows CI run #103 successful.

## Implemented in the current branch

- Modern Persian RTL WPF interface with gradient cards, icon labels, rounded surfaces, updated typography, and modernized tables.
- Local SQLite database under the current Windows user's LocalAppData.
- Employee create, edit, archive, and search.
- Fingerprint slot mapping is assigned only after the firmware reports enrollment success; employee form shows the assigned ID read-only.
- ESP32 serial JSON-lines adapter at 115200 baud.
- Parsing for the firmware event names and snake_case fields.
- Device status, ping, fingerprint match, unknown fingerprint, enrollment progress/success/error, and delete success/error.
- Enrollment and delete controls require an active serial connection and firmware command-reader availability.
- Entry/Exit is inferred by alternating the last event per employee for the local calendar day.
- Eight-second duplicate suppression per fingerprint ID.
- Manual attendance entry with a mandatory reason, Jalali date selection, and an explicitly selected 24-hour time.
- A dedicated management list for unmatched same-day entries, with a manual same-day checkout time correction action.
- Optional automatic checkout at a configurable daily time. The event is timestamped at the configured time on the original attendance date, including catch-up after midnight or app restart.
- Automatic checkout is disabled by default and only applies to entries dated on or after the date the setting was enabled.
- Date-filtered attendance event list.
- Per-employee work-hours report with daily, current-month-to-date, and custom date range selection.
- Work-hours report shows each employee separately: employee number, name, department, completed workdays, completed hours, unmatched entries, and review status.
- Work-hours report export to CSV and XLSX; raw event exports remain available.
- SQLite backup with WAL checkpoint.
- Windows x64 self-contained publish and Inno Setup per-user installer workflow.
- Optional per-user auto-start at Windows sign-in (enabled by default in the installer and configurable from the tray menu).
- Persistent System Tray mode: closing the window hides it without terminating attendance capture; full exit is an explicit tray-menu action.
- Automatic ESP32 COM-port discovery, periodic ready/ping health checks, and unattended reconnection after USB disconnect/reconnect.

## Work-hours calculation rules

Completed Entry→Exit intervals are accumulated for each employee. An unfinished entry from today is displayed as live elapsed time and marked as currently working. Unmatched historical entries are flagged rather than silently counted. Overnight shifts and range-boundary proration are not implemented yet.

## CI

GitHub Actions workflow: .github/workflows/windows-desktop.yml

It restores and runs `tests/LyraHR.Tests`, then builds, publishes a self-contained win-x64 app, creates the installer, and uploads build artifacts. Latest verified run: [#103](https://github.com/neovachain-eng/lyra-hr/actions/runs/46422235692), successful including test execution, build, self-contained publish, installer creation, and artifact upload. A successful CI run proves compilation, packaging, and the covered workflow rules, not physical hardware operation.

## Not yet implemented

- Real hardware acceptance on the exact ESP32 + MicroPython + AS608 board.
- Robust command correlation IDs/timeouts and sensor-side ID inventory/reconciliation.
- Device-side fingerprint slot inventory/reconciliation.
- Employee bulk import.
- Shift calendars, overnight shifts, grace periods, late/early/absence/overtime calculations.
- PDF report export.
- Attendance edit/void with before/after audit history.
- Login, user management, roles and permissions.
- Backup restore wizard and automated retention policy.
- Multi-device/network mode.

## Operational caution

The firmware does not label fingerprint matches as Entry or Exit. The current desktop MVP infers direction using an alternating rule. Do not rely on this inference for payroll or legal timekeeping until shifts, exceptions, correction controls, and hardware acceptance tests are complete.


## Background service behavior

The application starts at the signed-in Windows user's session when the installer startup task is enabled. Closing the window keeps the process alive in the notification area; select the tray menu's full-exit action to terminate it. COM-port discovery and reconnection run automatically in the background. Hardware disconnect/reconnect behavior still requires validation on the actual ESP32 + AS608 setup.


## نُوا — هویت بصری، صفحه عمومی و امنیت مدیریت
- نام نمایشی نرم‌افزار «نُوا» و عنوان محصول «سامانه هوشمند مدیریت تردد با اثر انگشت» است.
- صفحه عمومی بدون رمز، ساعت و تاریخ جلالی را نشان می‌دهد و در اولین اجرای برنامه، کاربر ابتدا رمز مدیریت را تنظیم می‌کند.
- پنل مدیریت فقط پس از تأیید رمز مدیریت باز می‌شود؛ بازیابی رمز با مجوز توسعه‌دهنده در صفحه ورود قرار دارد.
- لوگو از پوشه `assets/branding` هنگام کامپایل در برنامه بسته‌بندی می‌شود و از داخل برنامه قابل تغییر نیست. فایل‌های `nova-logo.png` و `nova-logo.ico` ورودی‌های ثابت Build هستند.
- امکان ثبت تردد با شماره پرسنلی در صفحه عمومی از تنظیمات قابل فعال/غیرفعال‌سازی است و به‌صورت پیش‌فرض خاموش است.
- هویت بصری لایرا در پایین صفحات اصلی و پنل با عبارت‌های Lyra، lyradev.ir و «طراحی و توسعه نرم‌افزار: لایرا» نمایش داده می‌شود.

## موارد نیازمند آزمون پذیرش
- نصب تمیز و ارتقای نسخه روی سیستمی که قبلاً Lyra HR نصب داشته است؛ اطمینان از حفظ دیتابیس موجود.
- اولین راه‌اندازی و تنظیم رمز مدیریت، ورود صحیح/غلط، بازیابی توسعه‌دهنده و تغییر رمز پس از بازیابی.
- نمایش لوگوی PNG و ICO در صفحه عمومی، پنل، نوار عنوان و System Tray.
- ثبت تردد از صفحه عمومی در حالت فعال و اطمینان از غیرفعال بودن آن پس از خاموش کردن گزینه در پنل.
- آزمون هم‌زمان صفحه عمومی، پنل، اتصال USB و ثبت اثر انگشت روی سخت‌افزار واقعی.


## اصلاحات لوگو و تقویم شمسی
- انتخاب‌گرهای تاریخ فیلتر تردد و گزارش کارکرد به انتخاب‌گر مستقل شمسی تبدیل شده‌اند؛ انتخاب سال، ماه و روز با PersianCalendar انجام می‌شود.
- تاریخ رویدادها در داشبورد و فهرست ترددها، تاریخ صفحه عمومی، خروجی CSV و Excel و نام فایل‌های خروجی شمسی نمایش داده می‌شوند.
- دوره «ماه جاری» از ابتدای ماه شمسی آغاز می‌شود، نه ماه میلادی.
- تاریخ‌های ذخیره‌شده در SQLite بدون مهاجرت و به‌صورت DateTime استاندارد باقی می‌مانند تا داده‌های قدیمی حفظ شوند.
- برای لوگوی نهایی باید فایل‌های nova-logo.png و nova-logo.ico در assets/branding قبل از Build قرار بگیرند؛ این امکان در UI مدیریت وجود ندارد.


## Automated attendance workflow coverage
- Entry without an exit stays pending and contributes zero completed work time.
- Valid entry/exit pairs calculate only the actual completed interval.
- Automatic checkout respects the enable/disable flag, configured time, activation date, and an entry occurring after the configured cutoff.
- A 17:00 entry with a 23:00 cutoff is stored as a 23:00 exit on that same date even when the process checks it after midnight.
- A following-day fingerprint event starts a new day's entry while yesterday's unresolved entry remains pending.
- Manual exit validation rejects an earlier time or a different calendar date.
- Persian and Arabic numerals are accepted in the 24-hour time input; invalid time values are rejected.
