using ClosedXML.Excel;
using Microsoft.Win32;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace LyraHR;

public partial class MainWindow : Window
{
    private readonly Database _db;
    private readonly DeviceService _device = new();
    private Employee? _enrollingEmployee;
    private readonly Dictionary<int, DateTime> _lastFingerprint = new();
    private int? _deviceCapacity;
    private bool _commandReaderAvailable;
    private bool _deviceOperationInProgress;
    private bool _monitorStarted;
    private bool _exitRequested;
    private bool _closeNoticeShown;
    private bool _wifiFirstSwitchAttemptedForUsbSession;
    private DateTime _lastWifiAttemptUtc = DateTime.MinValue;
    private DateTime _lastUsbPriorityProbeUtc = DateTime.MinValue;
    private readonly CancellationTokenSource _monitorCancellation = new();
    private readonly SemaphoreSlim _scanRequested = new(0, 1);
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ContextMenuStrip? _trayMenu;
    private Forms.ToolStripMenuItem? _autoStartMenuItem;
    private System.Drawing.Icon? _trayBrandIcon;
    private const string AutoStartRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutoStartValueName = "LyraHR";

    public MainWindow(Database? database = null)
    {
        _db = database ?? new Database();
        InitializeComponent();
        FromDate.SelectedDate = DateTime.Today;
        ToDate.SelectedDate = DateTime.Today;
        WorkFromDate.SelectedDate = JalaliDate.StartOfCurrentMonth(DateTime.Today);
        WorkToDate.SelectedDate = DateTime.Today;
        WorkPeriodBox.SelectedIndex = 1;
        DatabaseText.Text = "پایگاه داده: " + _db.DatabasePath;
        PublicAttendanceEnabledCheckBox.IsChecked = string.Equals(_db.GetSetting("public_attendance_enabled"), "true", StringComparison.OrdinalIgnoreCase);
        AutoCheckoutEnabledCheckBox.IsChecked = string.Equals(_db.GetSetting("automatic_checkout_enabled"), "true", StringComparison.OrdinalIgnoreCase);
        AutoCheckoutTimeBox.Text = _db.GetSetting("automatic_checkout_time") ?? "23:00";
        var connectionPriority = _db.GetSetting("connection_priority") ?? "wifi_first";
        ConnectionPriorityBox.SelectedIndex = string.Equals(connectionPriority, "usb_first", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _device.MessageReceived += Device_MessageReceived;
        _device.StatusChanged += Device_StatusChanged;
        RefreshPorts(); RefreshEmployees(); RefreshAttendance(); RefreshPendingEntries(); RefreshDashboard(); RefreshWorkHours();
        CreateTrayIcon();
        LoadBundledBranding();
        Closing += MainWindow_Closing;
        System.Windows.Application.Current.SessionEnding += (_, _) =>
        {
            _exitRequested = true;
            _monitorCancellation.Cancel();
            _device.Dispose();
            DisposeTrayIcon();
        };
        Loaded += (_, _) => StartBackgroundServices();
    }


    public DeviceService Device => _device;

    public void StartBackgroundServices()
    {
        if (_monitorStarted) return;
        _monitorStarted = true;
        _ = MonitorDeviceAsync(_monitorCancellation.Token);
    }

    public void ShowAdminPanel()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ShowInTaskbar = true;
        Activate();
        _closeNoticeShown = false;
    }

    private void LoadBundledBranding()
    {
        var logo = BrandingAssets.LoadLogoImage();
        BrandLogoImage.Source = logo;
        BrandLogoPlaceholder.Visibility = logo is null ? Visibility.Visible : Visibility.Collapsed;
        Icon = BrandingAssets.LoadWindowIcon();

        _trayBrandIcon?.Dispose();
        _trayBrandIcon = BrandingAssets.LoadTrayIcon();
        if (_trayIcon is not null)
            _trayIcon.Icon = _trayBrandIcon ?? System.Drawing.SystemIcons.Application;
    }

    private void SavePublicSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!AttendanceWorkflow.TryParseClockTime(AutoCheckoutTimeBox.Text, out var checkoutTime))
        {
            System.Windows.MessageBox.Show("ساعت خروج خودکار را با قالب ۲۴ ساعته HH:mm وارد کنید؛ مثلاً 23:00.");
            AutoCheckoutTimeBox.Focus();
            return;
        }

        var publicEnabled = PublicAttendanceEnabledCheckBox.IsChecked == true;
        var autoEnabled = AutoCheckoutEnabledCheckBox.IsChecked == true;
        var wasAutoEnabled = string.Equals(_db.GetSetting("automatic_checkout_enabled"), "true", StringComparison.OrdinalIgnoreCase);

        _db.SetSetting("public_attendance_enabled", publicEnabled ? "true" : "false");
        _db.SetSetting("automatic_checkout_enabled", autoEnabled ? "true" : "false");
        _db.SetSetting("automatic_checkout_time",
            $"{(int)checkoutTime.TotalHours:00}:{checkoutTime.Minutes:00}");

        var connectionPriority = (ConnectionPriorityBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "wifi_first";
        var previousConnectionPriority = _db.GetSetting("connection_priority") ?? "wifi_first";
        _db.SetSetting("connection_priority", connectionPriority);
        if (!string.Equals(connectionPriority, previousConnectionPriority, StringComparison.OrdinalIgnoreCase))
        {
            _wifiFirstSwitchAttemptedForUsbSession = false;
            _device.Disconnect();
            RequestDeviceScan();
        }

        // A newly enabled rule must not rewrite older unresolved attendance records.
        if (autoEnabled && !wasAutoEnabled)
            _db.SetSetting("automatic_checkout_enabled_since", DateTime.Today.ToString("O"));
        else if (autoEnabled && string.IsNullOrWhiteSpace(_db.GetSetting("automatic_checkout_enabled_since")))
            _db.SetSetting("automatic_checkout_enabled_since", DateTime.Today.ToString("O"));

        System.Windows.Application.Current.Windows.OfType<HomeWindow>().FirstOrDefault()?.RefreshSettings();
        SetFooter("تنظیمات نُوا ذخیره شد.");
        ProcessAutomaticCheckouts(DateTime.Now);
        RefreshPendingEntries();
    }

    private void SetFooter(string text) => FooterText.Text = text;
    private void AddLog(string text)
    {
        DeviceLog.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}");
        while (DeviceLog.Items.Count > 250) DeviceLog.Items.RemoveAt(DeviceLog.Items.Count - 1);
    }
    private void RefreshDashboard()
    {
        var stats = _db.GetDashboard();
        EmployeesCount.Text = stats.Employees.ToString("N0");
        TodayCount.Text = stats.Today.ToString("N0");
        PresentCount.Text = stats.Present.ToString("N0");
        RecentGrid.ItemsSource = _db.GetAttendance(DateTime.Today, DateTime.Today).Take(20).ToList();
    }
    private void RefreshEmployees() => EmployeesGrid.ItemsSource = _db.GetEmployees(EmployeeSearchBox?.Text);
    private void RefreshAttendance() => AttendanceGrid.ItemsSource = _db.GetAttendance(FromDate?.SelectedDate, ToDate?.SelectedDate, AttendanceSearchBox?.Text);
    private void RefreshPendingEntries() => PendingAttendanceGrid.ItemsSource = _db.GetOpenAttendanceEntries();

    private void RefreshPendingEntries_Click(object sender, RoutedEventArgs e) => RefreshPendingEntries();

    private void ProcessAutomaticCheckouts(DateTime now)
    {
        if (!string.Equals(_db.GetSetting("automatic_checkout_enabled"), "true", StringComparison.OrdinalIgnoreCase))
            return;

        if (!AttendanceWorkflow.TryParseClockTime(_db.GetSetting("automatic_checkout_time") ?? "23:00", out var checkoutTime))
            return;

        DateTime? enabledSince = null;
        var sinceText = _db.GetSetting("automatic_checkout_enabled_since");
        if (DateTime.TryParse(sinceText, out var parsedSince))
            enabledSince = parsedSince;

        var events = _db.GetAttendance();
        var candidates = AttendanceWorkflow.GetAutomaticCheckoutCandidates(
            events, enabled: true, checkoutTime: checkoutTime, now: now, enabledSince: enabledSince);

        var changed = false;
        foreach (var candidate in candidates)
        {
            if (!_db.TryAddAutomaticCheckout(candidate.Entry, candidate.ExitAt))
                continue;

            changed = true;
            AddLog($"{candidate.Entry.EmployeeName} | خروج خودکار در {JalaliDate.FormatDateTime(candidate.ExitAt)}");
        }

        if (changed)
        {
            RefreshAttendance();
            RefreshPendingEntries();
            RefreshDashboard();
            RefreshWorkHours();
        }
    }
    private void RefreshPorts()
    {
        PortBox.ItemsSource = DeviceService.AvailablePorts();
        if (PortBox.Items.Count > 0) PortBox.SelectedIndex = 0;
    }
    private void RefreshPorts_Click(object sender, RoutedEventArgs e)
    {
        RefreshPorts();
        RequestDeviceScan();
    }
    private void RefreshEmployees_Click(object sender, RoutedEventArgs e) => RefreshEmployees();
    private void EmployeeSearch_Changed(object sender, TextChangedEventArgs e) { if (IsLoaded) RefreshEmployees(); }
    private void FilterAttendance_Click(object sender, RoutedEventArgs e) => RefreshAttendance();

    private void WorkPeriod_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || WorkPeriodBox.SelectedIndex < 0) return;
        if (WorkPeriodBox.SelectedIndex == 0)
        {
            WorkFromDate.SelectedDate = DateTime.Today;
            WorkToDate.SelectedDate = DateTime.Today;
        }
        else if (WorkPeriodBox.SelectedIndex == 1)
        {
            WorkFromDate.SelectedDate = JalaliDate.StartOfCurrentMonth(DateTime.Today);
            WorkToDate.SelectedDate = DateTime.Today;
        }
    }

    private void RefreshWorkHours_Click(object sender, RoutedEventArgs e) => RefreshWorkHours();

    private void RefreshWorkHours()
    {
        if (WorkHoursGrid is null || WorkFromDate.SelectedDate is null || WorkToDate.SelectedDate is null) return;
        var from = WorkFromDate.SelectedDate.Value.Date;
        var to = WorkToDate.SelectedDate.Value.Date;
        if (to < from) { System.Windows.MessageBox.Show("تاریخ پایان نمی‌تواند قبل از تاریخ شروع باشد."); return; }

        var employees = _db.GetEmployees(WorkSearchBox.Text);
        var events = _db.GetAttendance(from, to).OrderBy(x => x.Timestamp).ToList();
        var rows = new List<WorkHoursRow>();
        foreach (var employee in employees)
        {
            var employeeEvents = events.Where(x => x.EmployeeId == employee.Id).ToList();
            var calculation = AttendanceWorkflow.CalculateWork(employeeEvents);

            rows.Add(new WorkHoursRow
            {
                EmployeeNumber = employee.EmployeeNumber,
                EmployeeName = employee.FullName,
                Department = employee.Department,
                WorkDays = calculation.WorkDays,
                TotalWork = calculation.CompletedWork,
                IncompleteEntries = calculation.IncompleteEntries,
                // Open entries are deliberately not counted as elapsed work.
                IsCurrentlyWorking = false
            });
        }

        WorkHoursGrid.ItemsSource = rows.OrderByDescending(x => x.TotalWork).ThenBy(x => x.EmployeeName).ToList();
        WorkTotalEmployeesText.Text = rows.Count.ToString("N0");
        WorkTotalHoursText.Text = FormatDuration(TimeSpan.FromTicks(rows.Sum(x => x.TotalWork.Ticks)));
        WorkIncompleteText.Text = rows.Sum(x => x.IncompleteEntries).ToString("N0");
    }

    private static string FormatDuration(TimeSpan value) => $"{(int)value.TotalHours:00}:{value.Minutes:00}";

    private void AddEmployee_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new EmployeeDialog { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        try { _db.SaveEmployee(dialog.Result); RefreshEmployees(); RefreshDashboard(); RefreshWorkHours(); SetFooter("کارمند ذخیره شد."); }
        catch (Exception ex) { System.Windows.MessageBox.Show("ذخیره کارمند انجام نشد: " + ex.Message); }
    }
    private void EditEmployee_Click(object sender, RoutedEventArgs e)
    {
        if (EmployeesGrid.SelectedItem is not Employee selected) { System.Windows.MessageBox.Show("ابتدا یک کارمند انتخاب کنید."); return; }
        var dialog = new EmployeeDialog(selected) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        try { _db.SaveEmployee(dialog.Result); RefreshEmployees(); RefreshDashboard(); RefreshWorkHours(); }
        catch (Exception ex) { System.Windows.MessageBox.Show("ذخیره تغییرات انجام نشد: " + ex.Message); }
    }
    private void ArchiveEmployee_Click(object sender, RoutedEventArgs e)
    {
        if (EmployeesGrid.SelectedItem is not Employee selected) { System.Windows.MessageBox.Show("ابتدا یک کارمند انتخاب کنید."); return; }
        if (System.Windows.MessageBox.Show($"کارمند {selected.FullName} بایگانی شود؟ سوابق حضور و غیاب حفظ می‌شود.", "تأیید", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _db.ArchiveEmployee(selected.Id); RefreshEmployees(); RefreshDashboard();
    }

    private void ConnectDevice_Click(object sender, RoutedEventArgs e)
    {
        RefreshPorts();
        RequestDeviceScan();
        SetFooter("جست‌وجوی خودکار پورت دستگاه درخواست شد.");
    }

    private void RequestDeviceScan()
    {
        if (_scanRequested.CurrentCount == 0)
        {
            try { _scanRequested.Release(); } catch (SemaphoreFullException) { }
        }
    }

    private async Task MonitorDeviceAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                ProcessAutomaticCheckouts(DateTime.Now);

                if (!_device.IsConnected)
                {
                    await ScanConnectionsAsync(cancellationToken);
                }
                else
                {
                    if (_device.IsWifiConnected &&
                        string.Equals(_db.GetSetting("connection_priority") ?? "wifi_first", "usb_first", StringComparison.OrdinalIgnoreCase) &&
                        DateTime.UtcNow - _lastUsbPriorityProbeUtc >= TimeSpan.FromSeconds(30) &&
                        !_deviceOperationInProgress)
                    {
                        _lastUsbPriorityProbeUtc = DateTime.UtcNow;
                        var candidatePorts = DeviceService.AvailablePorts();
                        if (candidatePorts.Length > 0)
                        {
                            // A USB cable may have been attached while Wi-Fi was active.
                            // Try the preferred transport at a low frequency; on failure
                            // the Wi-Fi path is immediately restored as fallback.
                            _device.Disconnect();
                            await ScanSerialPortsAsync(cancellationToken);
                            if (!_device.IsConnected)
                                await TryConnectWifiAsync(cancellationToken, force: true);
                        }
                    }

                    if (_device.IsUsbConnected &&
                        string.Equals(_db.GetSetting("connection_priority") ?? "wifi_first", "wifi_first", StringComparison.OrdinalIgnoreCase) &&
                        !_wifiFirstSwitchAttemptedForUsbSession &&
                        !string.IsNullOrWhiteSpace(_db.GetSetting("wifi_ssid")) &&
                        !string.IsNullOrWhiteSpace(_db.GetSetting("wifi_password")) &&
                        !_deviceOperationInProgress)
                    {
                        // First USB discovery provisions the per-device Wi-Fi credentials.
                        // With Wi-Fi-first selected, move to the AP once those credentials
                        // are available, while retaining USB as the automatic fallback.
                        _wifiFirstSwitchAttemptedForUsbSession = true;
                        _device.Disconnect();
                        if (!await TryConnectWifiAsync(cancellationToken, force: true))
                            await ScanSerialPortsAsync(cancellationToken);
                    }

                    var activePort = _device.PortName;
                    var availablePorts = DeviceService.AvailablePorts();
                    if (!string.IsNullOrWhiteSpace(activePort) &&
                        !availablePorts.Contains(activePort, StringComparer.OrdinalIgnoreCase))
                    {
                        _device.Disconnect();
                        _deviceOperationInProgress = false;
                        _enrollingEmployee = null;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            EnrollmentStatus.Text = "ارتباط هنگام عملیات قطع شد؛ عملیات متوقف شد و دستگاه دوباره جست‌وجو می‌شود.";
                        }));
                        SetSearchingState();
                    }
                    else if (!_deviceOperationInProgress)
                    {
                        if (_device.IsReady)
                    {
                        var responsive = await _device.ProbeAsync(TimeSpan.FromSeconds(5), cancellationToken);
                        if (!responsive)
                        {
                            _device.Disconnect();
                            SetSearchingState();
                        }
                    }
                    else
                    {
                        var lastMessage = _device.LastMessageUtc;
                        if (!lastMessage.HasValue || DateTime.UtcNow - lastMessage.Value > TimeSpan.FromSeconds(10))
                        {
                            _device.Disconnect();
                            SetSearchingState();
                        }
                    }
                    }
                }

                var intervalSeconds = _deviceOperationInProgress ? 2 : (_device.IsConnected ? 8 : 3);
                await _scanRequested.WaitAsync(TimeSpan.FromSeconds(intervalSeconds), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    DeviceDetails.Text = "پایش خودکار دستگاه با خطا روبه‌رو شد: " + ex.Message;
                    AddLog(DeviceDetails.Text);
                }));
                await Task.Delay(2000, cancellationToken);
            }
        }
    }

    private async Task ScanConnectionsAsync(CancellationToken cancellationToken)
    {
        var wifiFirst = string.Equals(
            _db.GetSetting("connection_priority") ?? "wifi_first",
            "wifi_first",
            StringComparison.OrdinalIgnoreCase);

        if (wifiFirst)
        {
            if (await TryConnectWifiAsync(cancellationToken))
                return;
            await ScanSerialPortsAsync(cancellationToken);
            return;
        }

        await ScanSerialPortsAsync(cancellationToken);
        if (!_device.IsConnected)
            await TryConnectWifiAsync(cancellationToken);
    }

    private async Task<bool> TryConnectWifiAsync(CancellationToken cancellationToken, bool force = false)
    {
        var ssid = _db.GetSetting("wifi_ssid");
        var password = _db.GetSetting("wifi_password");
        if (string.IsNullOrWhiteSpace(ssid) || string.IsNullOrWhiteSpace(password))
            return false;

        // Avoid blocking the monitor repeatedly while a powered-off or
        // out-of-range access point is unavailable.
        if (!force && DateTime.UtcNow - _lastWifiAttemptUtc < TimeSpan.FromSeconds(12))
            return false;
        _lastWifiAttemptUtc = DateTime.UtcNow;

        var host = _db.GetSetting("wifi_host");
        if (string.IsNullOrWhiteSpace(host)) host = "192.168.4.1";
        if (!int.TryParse(_db.GetSetting("wifi_port"), out var port) || port is < 1 or > 65535)
            port = 8765;

        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                DeviceDetails.Text = "در حال اتصال ویندوز به شبکه اختصاصی دستگاه: " + ssid;
                DeviceStatusText.Text = "در حال اتصال Wi-Fi";
                DeviceDot.Fill = System.Windows.Media.Brushes.Goldenrod;
            }));

            await WifiNetworkService.ConnectToDeviceAccessPointAsync(ssid, password, cancellationToken);
            var connected = await _device.ConnectWifiAndIdentifyAsync(
                host, port, TimeSpan.FromSeconds(12), cancellationToken);

            if (!connected)
            {
                _device.Disconnect(notify: false);
                return false;
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                var sensorReady = _device.IsReady;
                DeviceDetails.Text = sensorReady
                    ? $"دستگاه از طریق Wi-Fi آماده است | {ssid} | {host}:{port}"
                    : $"ارتباط Wi-Fi برقرار است؛ حسگر در حال راه‌اندازی است | {ssid} | {host}:{port}";
                DeviceStatusText.Text = sensorReady ? "Wi-Fi متصل و آماده" : "Wi-Fi متصل؛ حسگر در حال راه‌اندازی";
                DeviceDot.Fill = sensorReady
                    ? System.Windows.Media.Brushes.LimeGreen
                    : System.Windows.Media.Brushes.Goldenrod;
                SetFooter(sensorReady ? "ارتباط بی‌سیم با دستگاه آماده است." : "شبکه متصل است؛ منتظر آماده‌شدن حسگر.");
                AddLog("ارتباط Wi-Fi برقرار شد.");
            }));
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _device.Disconnect(notify: false);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                DeviceDetails.Text = "اتصال Wi-Fi برقرار نشد؛ مسیر جایگزین بررسی می‌شود. " + ex.Message;
                AddLog("اتصال Wi-Fi ناموفق بود: " + ex.Message);
            }));
            return false;
        }
    }

    private async Task ScanSerialPortsAsync(CancellationToken cancellationToken)
    {
        string[] ports;
        try { ports = DeviceService.AvailablePorts(); }
        catch { ports = Array.Empty<string>(); }

        Dispatcher.BeginInvoke(new Action(() =>
        {
            var selected = PortBox.SelectedItem as string;
            PortBox.ItemsSource = ports;
            if (selected is not null && ports.Contains(selected, StringComparer.OrdinalIgnoreCase))
                PortBox.SelectedItem = selected;
            else if (ports.Length > 0)
                PortBox.SelectedIndex = 0;
        }));

        if (ports.Length == 0)
        {
            SetSearchingState();
            return;
        }

        foreach (var port in ports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_device.IsConnected) return;
            try
            {
                var identified = await _device.ConnectAndIdentifyAsync(
                    port, TimeSpan.FromSeconds(12), cancellationToken);
                if (identified)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        PortBox.SelectedItem = port;
                        DeviceDetails.Text = $"دستگاه ESP32 از طریق USB روی {port} شناسایی شد؛ اطلاعات Wi-Fi دریافت می‌شود.";
                        SetFooter($"دستگاه روی {port} شناسایی شد.");
                    }));
                    try { await _device.RequestWifiInfoAsync(cancellationToken); } catch { }
                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                _device.Disconnect(notify: false);
            }
        }

        if (!_device.IsConnected) SetSearchingState();
    }

    private void SetSearchingState()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_device.IsConnected) return;
            DeviceDot.Fill = System.Windows.Media.Brushes.Orange;
            DeviceStatusText.Text = "در جست‌وجوی دستگاه";
            DeviceDetails.Text = "دستگاه متصل نیست. برنامه بر اساس اولویت انتخاب‌شده، شبکه Wi-Fi اختصاصی و پورت‌های USB را خودکار بررسی می‌کند.";
            SetFooter("در انتظار اتصال خودکار ESP32...");
        }));
    }

    private void CreateTrayIcon()
    {
        _trayMenu = new Forms.ContextMenuStrip();
        _trayMenu.Items.Add("نمایش صفحه اصلی نُوا", null, (_, _) =>
            Dispatcher.BeginInvoke(new Action(ShowFromTray)));
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _autoStartMenuItem = new Forms.ToolStripMenuItem("اجرای خودکار با ورود به ویندوز")
        {
            Checked = IsAutoStartEnabled(),
            CheckOnClick = false
        };
        _autoStartMenuItem.Click += (_, _) =>
        {
            var enable = !_autoStartMenuItem.Checked;
            try
            {
                SetAutoStartEnabled(enable);
                _autoStartMenuItem.Checked = enable;
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show("تغییر تنظیم اجرای خودکار انجام نشد: " + ex.Message);
            }
        };
        _trayMenu.Items.Add(_autoStartMenuItem);
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _trayMenu.Items.Add("خروج کامل از برنامه", null, (_, _) =>
            Dispatcher.BeginInvoke(new Action(ExitApplication)));

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _trayBrandIcon ?? System.Drawing.SystemIcons.Application,
            Visible = true,
            Text = "نُوا | مدیریت تردد",
            ContextMenuStrip = _trayMenu
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
    }

    private void ShowFromTray()
    {
        var home = System.Windows.Application.Current.Windows.OfType<HomeWindow>().FirstOrDefault();
        if (home is not null)
        {
            home.ShowPublicScreen();
            return;
        }
        ShowAdminPanel();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_exitRequested) return;
        e.Cancel = true;
        Hide();
        ShowInTaskbar = false;
        System.Windows.Application.Current.Windows.OfType<HomeWindow>().FirstOrDefault()?.ShowPublicScreen();
        if (!_closeNoticeShown)
        {
            _trayIcon?.ShowBalloonTip(2200, "نُوا", "برنامه همچنان در پس‌زمینه فعال است و ثبت تردد را ادامه می‌دهد.", Forms.ToolTipIcon.Info);
            _closeNoticeShown = true;
        }
    }

    private bool IsAutoStartEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(AutoStartRegistryPath, writable: false);
        return !string.IsNullOrWhiteSpace(key?.GetValue(AutoStartValueName) as string);
    }

    private static void SetAutoStartEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(AutoStartRegistryPath, writable: true)
            ?? throw new InvalidOperationException("کلید اجرای خودکار ویندوز در دسترس نیست.");
        if (enabled)
        {
            var executable = Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(executable))
                throw new InvalidOperationException("مسیر فایل اجرایی برنامه پیدا نشد.");
            key.SetValue(AutoStartValueName, $"{(char)34}{executable}{(char)34}");
        }
        else
        {
            key.DeleteValue(AutoStartValueName, throwOnMissingValue: false);
        }
    }

    private void ExitApplication()
    {
        if (_exitRequested) return;
        _exitRequested = true;
        _monitorCancellation.Cancel();
        _device.Dispose();
        DisposeTrayIcon();
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    private void DisposeTrayIcon()
    {
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        _trayMenu?.Dispose();
        _trayMenu = null;
        _trayBrandIcon?.Dispose();
        _trayBrandIcon = null;
    }
    private void Device_StatusChanged(object? sender, string message)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            DeviceDetails.Text = message;
            AddLog(message);
            SetFooter(message);

            // A dropped transport must also release any pending device operation.
            // Otherwise a failed enrollment could leave background recovery disabled.
            if (!_device.IsConnected)
            {
                if (_deviceOperationInProgress)
                {
                    _deviceOperationInProgress = false;
                    _enrollingEmployee = null;
                    EnrollmentStatus.Text = "ارتباط هنگام عملیات قطع شد؛ عملیات متوقف شد و پس از اتصال مجدد دوباره تلاش کنید.";
                }
                SetSearchingState();
            }
        }));
    }
    private void Device_MessageReceived(object? sender, DeviceMessage message)
    {
        Dispatcher.BeginInvoke(new Action(() => HandleDeviceMessage(message)));
    }
    private void HandleDeviceMessage(DeviceMessage m)
    {
        switch (m.Event)
        {
            case "boot":
                _commandReaderAvailable = false;
                DeviceDot.Fill = System.Windows.Media.Brushes.Goldenrod;
                DeviceStatusText.Text = "دستگاه شناسایی شد";
                DeviceDetails.Text = m.Message ?? "ESP32 در حال راه‌اندازی است.";
                AddLog("راه‌اندازی دستگاه");
                break;
            case "ready":
                _deviceCapacity = m.Capacity;
                _commandReaderAvailable = m.CommandReader == true;
                DeviceDot.Fill = System.Windows.Media.Brushes.LimeGreen;
                DeviceStatusText.Text = _device.ConnectionDescription + " آماده";
                DeviceDetails.Text = $"{_device.ConnectionDescription} | ظرفیت: {m.Capacity} | قالب ذخیره‌شده: {m.TemplateCount} | Baud: {m.BaudRate} | کانال فرمان: {(m.CommandReader == true ? "فعال" : "غیرفعال")}";
                AddLog(DeviceDetails.Text); break;
            case "wifi_info":
                if (!string.IsNullOrWhiteSpace(m.Ssid) && !string.IsNullOrWhiteSpace(m.Password))
                {
                    _db.SetSetting("wifi_ssid", m.Ssid);
                    _db.SetSetting("wifi_password", m.Password);
                    _db.SetSetting("wifi_host", string.IsNullOrWhiteSpace(m.Host) ? "192.168.4.1" : m.Host);
                    _db.SetSetting("wifi_port", (m.Port ?? 8765).ToString());
                    AddLog("اطلاعات شبکه اختصاصی Wi-Fi دستگاه در این رایانه ذخیره شد: " + m.Ssid);
                    if (m.Persisted == false)
                        AddLog("هشدار: برد نتوانست رمز Wi-Fi را روی فایل‌سیستم پایدار ذخیره کند؛ پس از راه‌اندازی مجدد، برای دریافت رمز تازه USB لازم است.");
                    if (string.Equals(_db.GetSetting("connection_priority") ?? "wifi_first", "wifi_first", StringComparison.OrdinalIgnoreCase))
                        RequestDeviceScan();
                }
                break;
            case "wifi_ready":
                AddLog("نقطه‌دسترسی بی‌سیم آماده است: " + (m.Ssid ?? "NOVA"));
                break;
            case "wifi_error":
                AddLog("خطای Wi-Fi برد: " + (m.Message ?? "نامشخص"));
                break;
            case "wifi_warning":
                AddLog("هشدار Wi-Fi برد: " + (m.Message ?? "نامشخص"));
                break;
            case "sensor_error": case "sensor_warning": case "command_error":
                DeviceDot.Fill = System.Windows.Media.Brushes.Orange;
                DeviceStatusText.Text = "خطای حسگر / فرمان";
                DeviceDetails.Text = m.Message ?? m.Event;
                AddLog(DeviceDetails.Text);
                break;
            case "fingerprint":
                if (m.Id.HasValue) ProcessFingerprint(m.Id.Value, m.Confidence ?? 0);
                break;
            case "unknown_fingerprint": EnrollmentStatus.Text = "اثر انگشت ناشناس شناسایی شد؛ هیچ ترددی ثبت نشد."; AddLog("اثر انگشت ناشناس"); break;
            case "enroll_started": EnrollmentStatus.Text = $"ثبت اثر انگشت با شناسه {m.Id} آغاز شد."; AddLog(EnrollmentStatus.Text); break;
            case "enroll_progress": EnrollmentStatus.Text = m.Message ?? m.Stage ?? "در حال ثبت..."; AddLog(EnrollmentStatus.Text); break;
            case "enroll_success":
                _deviceOperationInProgress = false;
                if (_enrollingEmployee is not null && m.Id.HasValue)
                {
                    _enrollingEmployee.FingerprintId = m.Id.Value;
                    try { _db.SaveEmployee(_enrollingEmployee); RefreshEmployees(); EnrollmentStatus.Text = $"ثبت اثر انگشت برای {_enrollingEmployee.FullName} موفق بود."; }
                    catch (Exception ex) { EnrollmentStatus.Text = "اثر انگشت در حسگر ذخیره شد اما ثبت ارتباط در پایگاه داده ناموفق بود: " + ex.Message; }
                    _enrollingEmployee = null;
                }
                AddLog(m.Message ?? "ثبت اثر انگشت موفق"); break;
            case "enroll_error":
                _deviceOperationInProgress = false;
                EnrollmentStatus.Text = "ثبت ناموفق: " + m.Message;
                _enrollingEmployee = null;
                AddLog(EnrollmentStatus.Text);
                break;
            case "delete_success":
                _deviceOperationInProgress = false;
                if (m.Id.HasValue)
                {
                    var emp = _db.GetEmployees().FirstOrDefault(x => x.FingerprintId == m.Id.Value);
                    if (emp is not null) { emp.FingerprintId = null; _db.SaveEmployee(emp); RefreshEmployees(); }
                    EnrollmentStatus.Text = $"شناسه {m.Id} از حسگر حذف شد.";
                }
                AddLog(EnrollmentStatus.Text); break;
            case "delete_error":
                _deviceOperationInProgress = false;
                EnrollmentStatus.Text = "حذف ناموفق: " + m.Message;
                AddLog(EnrollmentStatus.Text);
                break;
        }
    }

    private void ProcessFingerprint(int fingerprintId, int confidence)
    {
        var now = DateTime.Now;
        if (_lastFingerprint.TryGetValue(fingerprintId, out var previous) && (now - previous).TotalSeconds < 8) return;
        _lastFingerprint[fingerprintId] = now;

        // Ensure an overdue previous-day automatic exit is applied before today's new entry.
        ProcessAutomaticCheckouts(now);

        var employee = _db.GetByFingerprint(fingerprintId);
        if (employee is null) { AddLog($"شناسه {fingerprintId} به کارمند فعال متصل نیست."); return; }
        var last = _db.LastEventType(employee.Id);
        var type = AttendanceWorkflow.NextEventType(last);
        _db.AddAttendance(employee, confidence, type);
        AddLog($"{employee.FullName} | {type} | اطمینان {confidence}");
        RefreshAttendance(); RefreshPendingEntries(); RefreshDashboard(); RefreshWorkHours();
    }

    private async void Enroll_Click(object sender, RoutedEventArgs e)
    {
        if (!_device.IsConnected) { System.Windows.MessageBox.Show("ابتدا به ESP32 متصل شوید."); return; }
        if (!_commandReaderAvailable) { System.Windows.MessageBox.Show("کانال دریافت فرمان در Firmware فعال نیست. ابتدا وضعیت ready و command_reader را بررسی کنید."); return; }
        if (EmployeesGrid.SelectedItem is not Employee employee) { System.Windows.MessageBox.Show("ابتدا کارمند را از فهرست انتخاب کنید."); return; }
        if (employee.Status != "فعال") { System.Windows.MessageBox.Show("برای کارمند غیرفعال امکان ثبت اثر انگشت وجود ندارد."); return; }
        var id = employee.FingerprintId;
        if (!id.HasValue)
        {
            var used = _db.GetEmployees().Where(x => x.FingerprintId.HasValue).Select(x => x.FingerprintId!.Value).ToHashSet();
            id = Enumerable.Range(0, _deviceCapacity ?? 300).FirstOrDefault(x => !used.Contains(x));
            if (used.Contains(id.Value)) { System.Windows.MessageBox.Show("شناسه آزاد در محدوده ظرفیت پیدا نشد."); return; }
        }
        if (System.Windows.MessageBox.Show($"اثر انگشت کارمند {employee.FullName} با شناسه {id} ثبت شود؟ اگر این شناسه در حسگر متعلق به فرد دیگری باشد، ممکن است جایگزین شود.", "تأیید ثبت اثر انگشت", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _enrollingEmployee = employee;
        _deviceOperationInProgress = true;
        try { await _device.EnrollAsync(id.Value); EnrollmentStatus.Text = "فرمان ثبت ارسال شد؛ مراحل را روی حسگر دنبال کنید."; }
        catch (Exception ex) { _deviceOperationInProgress = false; _enrollingEmployee = null; System.Windows.MessageBox.Show(ex.Message); }
    }
    private async void DeleteFingerprint_Click(object sender, RoutedEventArgs e)
    {
        if (!_device.IsConnected) { System.Windows.MessageBox.Show("ابتدا به ESP32 متصل شوید."); return; }
        if (!_commandReaderAvailable) { System.Windows.MessageBox.Show("کانال دریافت فرمان در Firmware فعال نیست."); return; }
        if (EmployeesGrid.SelectedItem is not Employee employee || !employee.FingerprintId.HasValue) { System.Windows.MessageBox.Show("کارمند انتخاب‌شده شناسه اثر انگشت ندارد."); return; }
        if (System.Windows.MessageBox.Show($"اثر انگشت {employee.FullName} با شناسه {employee.FingerprintId} از حسگر حذف شود؟", "تأیید حذف", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _deviceOperationInProgress = true;
        try { await _device.DeleteAsync(employee.FingerprintId.Value); EnrollmentStatus.Text = "فرمان حذف ارسال شد؛ منتظر تأیید حسگر..."; }
        catch (Exception ex) { _deviceOperationInProgress = false; System.Windows.MessageBox.Show(ex.Message); }
    }

    private void ManualAttendance_Click(object sender, RoutedEventArgs e)
    {
        var employees = _db.GetEmployees().Where(x => x.Status == "فعال").ToList();
        if (employees.Count == 0) { System.Windows.MessageBox.Show("ابتدا کارمند ثبت کنید."); return; }

        var dialog = new ManualAttendanceDialog(employees) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedEmployee is null || dialog.SelectedTimestamp is not DateTime timestamp)
            return;

        var emp = dialog.SelectedEmployee;
        var openEntry = _db.GetOpenAttendanceEntries()
            .FirstOrDefault(x => x.EmployeeId == emp.Id && x.Timestamp.Date == timestamp.Date);

        if (dialog.EventType == "ورود" && openEntry is not null)
        {
            System.Windows.MessageBox.Show("این کارمند در همین روز یک ورود بدون خروج دارد. ابتدا ساعت خروج آن را در بخش «ورودهای بدون خروج» مشخص کنید.");
            return;
        }

        if (dialog.EventType == "خروج" &&
            (openEntry is null || !AttendanceWorkflow.IsValidManualExit(openEntry, timestamp)))
        {
            System.Windows.MessageBox.Show("برای ثبت خروج، باید ورودِ باز همان روز وجود داشته باشد و ساعت خروج بعد از ساعت ورود باشد.");
            return;
        }

        _db.AddAttendance(emp, 0, dialog.EventType, "ثبت دستی", dialog.Note, timestamp);
        _db.Audit("attendance.manual", $"ثبت دستی {emp.EmployeeNumber}: {dialog.EventType} - {timestamp:O} - {dialog.Note}");
        RefreshAttendance(); RefreshPendingEntries(); RefreshDashboard(); RefreshWorkHours();
    }

    private void SetPendingExit_Click(object sender, RoutedEventArgs e)
    {
        if (PendingAttendanceGrid.SelectedItem is not AttendanceEvent openEntry)
        {
            System.Windows.MessageBox.Show("ابتدا یک ورود بدون خروج را انتخاب کنید.");
            return;
        }

        var employee = _db.GetEmployees().FirstOrDefault(x => x.Id == openEntry.EmployeeId);
        if (employee is null)
        {
            System.Windows.MessageBox.Show("اطلاعات کارمند این رکورد پیدا نشد.");
            return;
        }

        var employees = _db.GetEmployees();
        var dialog = new ManualAttendanceDialog(
            employees, employee, "خروج", openEntry.Timestamp.Date, requireExplicitTime: true)
        { Owner = this };

        if (dialog.ShowDialog() != true ||
            dialog.SelectedEmployee is null ||
            dialog.SelectedEmployee.Id != openEntry.EmployeeId ||
            dialog.SelectedTimestamp is not DateTime exitAt)
            return;

        // Re-read the pending list to guard against a simultaneous device event or another admin action.
        var stillOpen = _db.GetOpenAttendanceEntries()
            .FirstOrDefault(x => x.Id == openEntry.Id);
        if (stillOpen is null || !AttendanceWorkflow.IsValidManualExit(stillOpen, exitAt))
        {
            System.Windows.MessageBox.Show("این ورود دیگر باز نیست یا ساعت خروج انتخاب‌شده معتبر نیست. فهرست را بروزرسانی کنید.");
            RefreshPendingEntries();
            return;
        }

        _db.AddAttendance(employee, 0, "خروج", "ثبت دستی", dialog.Note, exitAt);
        _db.Audit("attendance.pending_exit_manual",
            $"{employee.EmployeeNumber}: خروج دستی برای ورود {openEntry.Timestamp:O} در {exitAt:O} - {dialog.Note}");
        RefreshAttendance(); RefreshPendingEntries(); RefreshDashboard(); RefreshWorkHours();
    }

    private List<WorkHoursRow> CurrentWorkHours() =>
        (WorkHoursGrid.ItemsSource as IEnumerable<WorkHoursRow>)?.ToList() ?? new List<WorkHoursRow>();

    private void ExportWorkHoursCsv_Click(object sender, RoutedEventArgs e)
    {
        var rows = CurrentWorkHours();
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "CSV UTF-8|*.csv", FileName = $"nova-work-hours-{JalaliDate.FileStamp(DateTime.Now)}.csv" };
        if (dialog.ShowDialog() != true) return;
        var sb = new StringBuilder();
        sb.AppendLine("شماره پرسنلی,نام کارمند,واحد,روزهای کاری,ساعت کارکرد,ورودهای باز,وضعیت");
        foreach (var x in rows)
            sb.AppendLine(string.Join(",", new[] { x.EmployeeNumber, x.EmployeeName, x.Department, x.WorkDays.ToString(), x.WorkHoursText, x.IncompleteEntries.ToString(), x.StatusText }.Select(Csv)));
        File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(true));
        System.Windows.MessageBox.Show($"گزارش کارکرد {rows.Count} کارمند ذخیره شد.\\n{dialog.FileName}");
    }

    private void ExportWorkHoursExcel_Click(object sender, RoutedEventArgs e)
    {
        var rows = CurrentWorkHours();
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "Excel Workbook|*.xlsx", FileName = $"nova-work-hours-{JalaliDate.FileStamp(DateTime.Now)}.xlsx" };
        if (dialog.ShowDialog() != true) return;
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("کارکرد کارکنان");
        var headers = new[] { "شماره پرسنلی", "نام کارمند", "واحد", "روزهای کاری", "ساعت کارکرد", "ورودهای باز", "وضعیت" };
        for (var i = 0; i < headers.Length; i++) sheet.Cell(1, i + 1).Value = headers[i];
        var row = 2;
        foreach (var x in rows)
        {
            sheet.Cell(row, 1).Value = x.EmployeeNumber;
            sheet.Cell(row, 2).Value = x.EmployeeName;
            sheet.Cell(row, 3).Value = x.Department;
            sheet.Cell(row, 4).Value = x.WorkDays;
            sheet.Cell(row, 5).Value = x.WorkHoursText;
            sheet.Cell(row, 6).Value = x.IncompleteEntries;
            sheet.Cell(row, 7).Value = x.StatusText;
            row++;
        }
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Row(1).Style.Fill.BackgroundColor = XLColor.LightBlue;
        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents();
        workbook.SaveAs(dialog.FileName);
        System.Windows.MessageBox.Show($"گزارش کارکرد {rows.Count} کارمند ذخیره شد.\\n{dialog.FileName}");
    }

    private List<AttendanceEvent> CurrentReport() => _db.GetAttendance(FromDate.SelectedDate, ToDate.SelectedDate, AttendanceSearchBox.Text);
    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var rows = CurrentReport(); var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "CSV UTF-8|*.csv", FileName = $"nova-{JalaliDate.FileStamp(DateTime.Now)}.csv" };
        if (dialog.ShowDialog() != true) return;
        var sb = new StringBuilder(); sb.AppendLine("تاریخ و ساعت,شماره پرسنلی,نام کارمند,نوع تردد,شناسه اثر انگشت,اطمینان,منبع,توضیحات");
        foreach (var x in rows) sb.AppendLine(string.Join(",", new[]{JalaliDate.FormatDateTime(x.Timestamp),x.EmployeeNumber,x.EmployeeName,x.EventType,x.FingerprintId.ToString(),x.Confidence.ToString(),x.Source,x.Note}.Select(Csv)));
        File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(true));
        System.Windows.MessageBox.Show($"خروجی {rows.Count} ردیف ذخیره شد.\n{dialog.FileName}");
    }
    private static string Csv(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
    private void ExportExcel_Click(object sender, RoutedEventArgs e)
    {
        var rows = CurrentReport(); var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "Excel Workbook|*.xlsx", FileName = $"nova-{JalaliDate.FileStamp(DateTime.Now)}.xlsx" };
        if (dialog.ShowDialog() != true) return;
        using var workbook = new XLWorkbook(); var sheet = workbook.Worksheets.Add("حضور و غیاب");
        var headers = new[]{"تاریخ و ساعت","شماره پرسنلی","نام کارمند","نوع تردد","شناسه اثر انگشت","اطمینان","منبع","توضیحات"};
        for(var i=0;i<headers.Length;i++) sheet.Cell(1,i+1).Value=headers[i];
        var row=2; foreach(var x in rows)
        {
            sheet.Cell(row,1).Value=JalaliDate.FormatDateTime(x.Timestamp);
            sheet.Cell(row,2).Value=x.EmployeeNumber; sheet.Cell(row,3).Value=x.EmployeeName; sheet.Cell(row,4).Value=x.EventType;
            sheet.Cell(row,5).Value=x.FingerprintId; sheet.Cell(row,6).Value=x.Confidence; sheet.Cell(row,7).Value=x.Source; sheet.Cell(row,8).Value=x.Note; row++;
        }
        var range=sheet.Range(1,1,Math.Max(1,row-1),headers.Length); range.Style.Alignment.Horizontal=XLAlignmentHorizontalValues.Right;
        sheet.Row(1).Style.Font.Bold=true; sheet.Row(1).Style.Fill.BackgroundColor=XLColor.LightBlue;
        sheet.SheetView.FreezeRows(1); sheet.Columns().AdjustToContents(); workbook.SaveAs(dialog.FileName);
        System.Windows.MessageBox.Show($"خروجی {rows.Count} ردیف ذخیره شد.\n{dialog.FileName}");
    }
    private void Backup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter="SQLite Database|*.db", FileName=$"nova-backup-{JalaliDate.FileStamp(DateTime.Now)}-{DateTime.Now:HHmm}.db" };
        if(dialog.ShowDialog()!=true) return;
        try { _db.BackupTo(dialog.FileName); System.Windows.MessageBox.Show("نسخه پشتیبان ذخیره شد:\n"+dialog.FileName); }
        catch(Exception ex) { System.Windows.MessageBox.Show("تهیه پشتیبان ناموفق بود: "+ex.Message); }
    }
}