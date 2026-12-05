using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace LyraHR;

public partial class HomeWindow : Window
{
    private readonly Database _database;
    private readonly MainWindow _adminWindow;
    private readonly DeviceService _device;
    private readonly DispatcherTimer _clockTimer;
    private DateTime _lastRegistrationUtc = DateTime.MinValue;

    public HomeWindow(Database database, MainWindow adminWindow, DeviceService device)
    {
        _database = database;
        _adminWindow = adminWindow;
        _device = device;
        InitializeComponent();

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();

        RefreshSettings();
        UpdateClock();
        Closing += HomeWindow_Closing;
    }

    public void RefreshSettings()
    {
        PublicAttendancePanel.Visibility =
            string.Equals(_database.GetSetting("public_attendance_enabled"), "true", StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;

        var logo = BrandingAssets.LoadLogoImage();
        BrandLogoImage.Source = logo;
        BrandLogoImage.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
        BrandPlaceholder.Visibility = logo is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        ClockText.Text = JalaliDate.ToPersianDigits(now.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
        DateText.Text = JalaliDate.FormatDate(now);
        UpdateDeviceStatus();
    }

    private void UpdateDeviceStatus()
    {
        if (_device.IsConnected && _device.IsReady)
        {
            SetDeviceStatus(
                "دستگاه متصل و آماده است — " + _device.ConnectionDescription,
                System.Windows.Media.Color.FromRgb(34, 197, 94));
        }
        else if (_device.IsConnected)
        {
            SetDeviceStatus("دستگاه وصل است (" + _device.ConnectionDescription + ")؛ در حال راه‌اندازی", System.Windows.Media.Color.FromRgb(245, 158, 11));
        }
        else
        {
            SetDeviceStatus("دستگاه متصل نیست | جست‌وجوی خودکار فعال است", System.Windows.Media.Color.FromRgb(239, 68, 68));
        }
    }

    private void SetDeviceStatus(string message, System.Windows.Media.Color color)
    {
        HomeDeviceStatusText.Text = message;
        HomeDeviceStatusDot.Fill = new SolidColorBrush(color);
        DeviceStatusBadge.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(42, color.R, color.G, color.B));
    }

    private void OpenAdmin_Click(object sender, RoutedEventArgs e)
    {
        var login = new AdminLoginWindow(_database) { Owner = this };
        if (login.ShowDialog() != true) return;
        Hide();
        _adminWindow.ShowAdminPanel();
    }

    private void RegisterByNumber_Click(object sender, RoutedEventArgs e)
    {
        if (!string.Equals(_database.GetSetting("public_attendance_enabled"), "true", StringComparison.OrdinalIgnoreCase))
        {
            PublicAttendancePanel.Visibility = Visibility.Collapsed;
            return;
        }

        var nowUtc = DateTime.UtcNow;
        if (nowUtc - _lastRegistrationUtc < TimeSpan.FromSeconds(3)) return;

        var employeeNumber = EmployeeNumberBox.Text.Trim();
        if (employeeNumber.Length == 0)
        {
            ShowAttendanceFeedback("شماره پرسنلی را وارد کنید.", false);
            EmployeeNumberBox.Focus();
            return;
        }

        var employee = _database.GetByEmployeeNumber(employeeNumber);
        if (employee is null)
        {
            ShowAttendanceFeedback("شماره پرسنلی پیدا نشد یا کارمند فعال نیست.", false);
            EmployeeNumberBox.SelectAll();
            EmployeeNumberBox.Focus();
            return;
        }

        var lastEvent = _database.LastEventType(employee.Id);
        var eventType = lastEvent == "ورود" ? "خروج" : "ورود";
        try
        {
            _database.AddAttendance(employee, 0, eventType, "شماره پرسنلی", "ثبت از صفحه عمومی نُوا");
            _lastRegistrationUtc = nowUtc;
            ShowAttendanceFeedback(employee.FullName + " — " + eventType + " با موفقیت ثبت شد | " + DateTime.Now.ToString("HH:mm:ss"), true);
            EmployeeNumberBox.Clear();
            EmployeeNumberBox.Focus();
        }
        catch (Exception ex)
        {
            ShowAttendanceFeedback("ثبت تردد انجام نشد: " + ex.Message, false);
        }
    }

    private void ShowAttendanceFeedback(string message, bool success)
    {
        AttendanceFeedbackText.Text = message;
        AttendanceFeedbackText.Foreground = success
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(5, 150, 105))
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(185, 28, 28));
    }

    public void ShowPublicScreen()
    {
        RefreshSettings();
        if (!IsVisible) Show();
        WindowState = WindowState.Normal;
        ShowInTaskbar = true;
        Activate();
    }

    private void HomeWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
        ShowInTaskbar = false;
    }
}
