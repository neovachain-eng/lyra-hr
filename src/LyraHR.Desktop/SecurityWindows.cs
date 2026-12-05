using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LyraHR;

public sealed class AdminSetupWindow : Window
{
    private readonly Database _database;
    private readonly PasswordBox _password = new() { MinHeight = 42, FontSize = 16, Padding = new Thickness(10) };
    private readonly PasswordBox _confirm = new() { MinHeight = 42, FontSize = 16, Padding = new Thickness(10) };
    private readonly TextBlock _feedback = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Firebrick, Margin = new Thickness(4, 8, 4, 0) };

    public AdminSetupWindow(Database database)
    {
        _database = database;
        Title = "راه‌اندازی نُوا";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = System.Windows.FlowDirection.RightToLeft;
        Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(246, 248, 252));
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");

        var root = new StackPanel { Margin = new Thickness(34) };
        root.Children.Add(Heading("راه‌اندازی اولیه نُوا"));
        root.Children.Add(Paragraph("برای محافظت از پنل مدیریت، در اولین اجرای برنامه یک رمز عبور مدیریتی تعیین کنید."));
        root.Children.Add(Field("رمز عبور مدیریت (حداقل ۸ کاراکتر)", _password));
        root.Children.Add(Field("تکرار رمز عبور", _confirm));
        root.Children.Add(_feedback);
        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
        var save = PrimaryButton("ثبت رمز مدیریت");
        save.Click += Save_Click;
        actions.Children.Add(save);
        root.Children.Add(actions);
        root.Children.Add(Footer());
        Content = root;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_password.Password.Length < 8)
        {
            _feedback.Text = "رمز عبور باید حداقل ۸ کاراکتر باشد.";
            return;
        }
        if (_password.Password != _confirm.Password)
        {
            _feedback.Text = "رمزهای واردشده یکسان نیستند.";
            return;
        }

        _database.SetAdminPassword(_password.Password);
        System.Windows.MessageBox.Show("رمز مدیریت با موفقیت تنظیم شد.", "نُوا", MessageBoxButton.OK, MessageBoxImage.Information);
        DialogResult = true;
    }

    internal static TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 25, FontWeight = FontWeights.Bold,
        Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(20, 36, 66)),
        Margin = new Thickness(4, 0, 4, 8)
    };

    internal static TextBlock Paragraph(string text) => new()
    {
        Text = text, FontSize = 13, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139)),
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 4, 16)
    };

    internal static StackPanel Field(string label, System.Windows.Controls.Control control)
    {
        var panel = new StackPanel { Margin = new Thickness(4, 7, 4, 7) };
        panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5) });
        panel.Children.Add(control);
        return panel;
    }

    internal static System.Windows.Controls.Button PrimaryButton(string label) => new()
    {
        Content = label, MinWidth = 150, MinHeight = 42, Padding = new Thickness(18, 8, 18, 8),
        Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)), Foreground = System.Windows.Media.Brushes.White,
        BorderThickness = new Thickness(0), FontWeight = FontWeights.SemiBold, Cursor = System.Windows.Input.Cursors.Hand
    };

    internal static TextBlock Footer() => new()
    {
        Text = "Lyra  •  lyradev.ir  •  طراحی و توسعه نرم‌افزار: لایرا",
        Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139)),
        FontSize = 11, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new Thickness(4, 24, 4, 0)
    };
}

public sealed class AdminLoginWindow : Window
{
    private readonly Database _database;
    private readonly PasswordBox _password = new() { MinHeight = 42, FontSize = 16, Padding = new Thickness(10) };
    private readonly TextBlock _feedback = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Firebrick, Margin = new Thickness(4, 8, 4, 0) };

    public AdminLoginWindow(Database database)
    {
        _database = database;
        Title = "ورود به پنل مدیریت نُوا";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = System.Windows.FlowDirection.RightToLeft;
        Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(246, 248, 252));
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");

        var root = new StackPanel { Margin = new Thickness(34) };
        root.Children.Add(AdminSetupWindow.Heading("ورود به پنل مدیریت"));
        root.Children.Add(AdminSetupWindow.Paragraph("برای ورود به تنظیمات و اطلاعات مدیریتی نُوا، رمز عبور را وارد کنید."));
        root.Children.Add(AdminSetupWindow.Field("رمز عبور مدیریت", _password));
        root.Children.Add(_feedback);

        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) };
        var login = AdminSetupWindow.PrimaryButton("ورود");
        login.Click += Login_Click;
        actions.Children.Add(login);
        var recovery = new System.Windows.Controls.Button
        {
            Content = "بازیابی رمز توسط لایرا", MinHeight = 42, Margin = new Thickness(10, 0, 0, 0),
            Padding = new Thickness(14, 8, 14, 8), Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(0), Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59))
        };
        recovery.Click += Recovery_Click;
        actions.Children.Add(recovery);
        root.Children.Add(actions);
        root.Children.Add(AdminSetupWindow.Footer());
        Content = root;
    }

    private void Login_Click(object sender, RoutedEventArgs e)
    {
        if (_database.VerifyAdminPassword(_password.Password))
        {
            DialogResult = true;
            return;
        }
        _feedback.Text = "رمز عبور صحیح نیست.";
        _password.Clear();
        _password.Focus();
    }

    private void Recovery_Click(object sender, RoutedEventArgs e)
    {
        var recovery = new AdminRecoveryWindow(_database) { Owner = this };
        if (recovery.ShowDialog() == true) DialogResult = true;
    }
}

internal sealed class AdminRecoveryWindow : Window
{
    private readonly Database _database;
    private readonly PasswordBox _developerPassword = new() { MinHeight = 40, Padding = new Thickness(9) };
    private readonly PasswordBox _newPassword = new() { MinHeight = 40, Padding = new Thickness(9) };
    private readonly PasswordBox _confirmPassword = new() { MinHeight = 40, Padding = new Thickness(9) };
    private readonly TextBlock _feedback = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Firebrick, Margin = new Thickness(4, 8, 4, 0) };

    public AdminRecoveryWindow(Database database)
    {
        _database = database;
        Title = "بازیابی رمز مدیریت";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = System.Windows.FlowDirection.RightToLeft;
        Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(246, 248, 252));
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");

        var root = new StackPanel { Margin = new Thickness(30) };
        root.Children.Add(AdminSetupWindow.Heading("بازیابی رمز مدیریت"));
        root.Children.Add(AdminSetupWindow.Paragraph("این بخش مخصوص پشتیبانی توسعه‌دهنده است. پس از تأیید مجوز، رمز جدید مدیریت ثبت می‌شود."));
        root.Children.Add(AdminSetupWindow.Field("رمز بازیابی توسعه‌دهنده", _developerPassword));
        root.Children.Add(AdminSetupWindow.Field("رمز عبور جدید مدیریت", _newPassword));
        root.Children.Add(AdminSetupWindow.Field("تکرار رمز جدید", _confirmPassword));
        root.Children.Add(_feedback);
        var save = AdminSetupWindow.PrimaryButton("تغییر رمز مدیریت");
        save.Margin = new Thickness(4, 14, 4, 0);
        save.Click += Reset_Click;
        root.Children.Add(save);
        root.Children.Add(AdminSetupWindow.Footer());
        Content = root;
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (!AdminSecurity.IsDeveloperPassword(_developerPassword.Password))
        {
            _feedback.Text = "مجوز توسعه‌دهنده معتبر نیست.";
            _developerPassword.Clear();
            _developerPassword.Focus();
            return;
        }
        if (_newPassword.Password.Length < 8)
        {
            _feedback.Text = "رمز جدید باید حداقل ۸ کاراکتر باشد.";
            return;
        }
        if (_newPassword.Password != _confirmPassword.Password)
        {
            _feedback.Text = "رمزهای جدید یکسان نیستند.";
            return;
        }

        _database.SetAdminPassword(_newPassword.Password);
        _database.Audit("security.admin_password_reset", "رمز مدیریت با مجوز بازیابی توسعه‌دهنده تغییر کرد.");
        System.Windows.MessageBox.Show("رمز مدیریت با موفقیت تغییر کرد.", "نُوا", MessageBoxButton.OK, MessageBoxImage.Information);
        DialogResult = true;
    }
}
