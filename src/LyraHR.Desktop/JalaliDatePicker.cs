using System.Globalization;
using Wpf = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;

namespace LyraHR;

public sealed class JalaliDatePicker : C.UserControl
{
    private readonly C.TextBox _display;
    private DateTime? _selectedDate;

    public event EventHandler? SelectedDateChanged;

    public DateTime? SelectedDate
    {
        get => _selectedDate;
        set
        {
            var normalized = value?.Date;
            if (_selectedDate == normalized) return;
            _selectedDate = normalized;
            _display.Text = normalized.HasValue ? JalaliDate.FormatDate(normalized.Value) : "";
            SelectedDateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public JalaliDatePicker()
    {
        FlowDirection = Wpf.FlowDirection.RightToLeft;
        MinWidth = 160;

        var grid = new C.Grid();
        grid.ColumnDefinitions.Add(new C.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new C.ColumnDefinition { Width = Wpf.GridLength.Auto });

        _display = new C.TextBox
        {
            IsReadOnly = true,
            Focusable = false,
            MinHeight = 37,
            Margin = new Wpf.Thickness(0, 0, 3, 0),
            VerticalContentAlignment = Wpf.VerticalAlignment.Center,
            HorizontalContentAlignment = Wpf.HorizontalAlignment.Center,
            FontSize = 14,
            Background = M.Brushes.White,
            BorderBrush = new M.SolidColorBrush(M.Color.FromRgb(220, 227, 240))
        };
        C.Grid.SetColumn(_display, 0);
        grid.Children.Add(_display);

        var button = new C.Button
        {
            Content = "▦",
            ToolTip = "انتخاب تاریخ شمسی",
            MinWidth = 42,
            MinHeight = 37,
            Padding = new Wpf.Thickness(8, 3, 8, 3),
            Margin = new Wpf.Thickness(3, 0, 0, 0),
            Background = new M.SolidColorBrush(M.Color.FromRgb(238, 242, 255)),
            Foreground = new M.SolidColorBrush(M.Color.FromRgb(55, 48, 163))
        };
        button.Click += OpenCalendar_Click;
        C.Grid.SetColumn(button, 1);
        grid.Children.Add(button);

        Content = grid;
    }

    private void OpenCalendar_Click(object sender, Wpf.RoutedEventArgs e)
    {
        var dialog = new JalaliDateSelectionWindow(SelectedDate);
        var owner = Wpf.Window.GetWindow(this);
        if (owner is not null) dialog.Owner = owner;
        if (dialog.ShowDialog() == true && dialog.Result.HasValue)
            SelectedDate = dialog.Result.Value;
    }
}

internal sealed class JalaliDateSelectionWindow : Wpf.Window
{
    private sealed record DateOption(int Value, string Label);

    private static readonly string[] MonthNames =
    {
        "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور",
        "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"
    };

    private readonly C.ComboBox _yearBox = new() { MinWidth = 112, MinHeight = 40, FontSize = 15, Margin = new Wpf.Thickness(5) };
    private readonly C.ComboBox _monthBox = new() { MinWidth = 145, MinHeight = 40, FontSize = 15, Margin = new Wpf.Thickness(5) };
    private readonly C.ComboBox _dayBox = new() { MinWidth = 82, MinHeight = 40, FontSize = 15, Margin = new Wpf.Thickness(5) };
    private bool _refreshingDays;

    public DateTime? Result { get; private set; }

    public JalaliDateSelectionWindow(DateTime? selectedDate)
    {
        Title = "انتخاب تاریخ شمسی";
        Width = 480;
        SizeToContent = Wpf.SizeToContent.Height;
        ResizeMode = Wpf.ResizeMode.NoResize;
        WindowStartupLocation = Wpf.WindowStartupLocation.CenterOwner;
        FlowDirection = Wpf.FlowDirection.RightToLeft;
        Background = new M.SolidColorBrush(M.Color.FromRgb(246, 248, 252));
        FontFamily = new M.FontFamily("Segoe UI");

        var initial = selectedDate ?? DateTime.Today;
        var selectedYear = JalaliDate.CurrentYear(initial);
        var selectedMonth = JalaliDate.CurrentMonth(initial);
        var selectedDay = new PersianCalendar().GetDayOfMonth(initial);

        _yearBox.ItemsSource = Enumerable.Range(1300, 201)
            .Select(y => new DateOption(y, JalaliDate.ToPersianDigits(y.ToString(CultureInfo.InvariantCulture))))
            .ToList();
        _yearBox.DisplayMemberPath = nameof(DateOption.Label);
        _yearBox.SelectedValuePath = nameof(DateOption.Value);
        _yearBox.SelectedValue = selectedYear;

        _monthBox.ItemsSource = MonthNames.Select((name, index) => new DateOption(index + 1, name)).ToList();
        _monthBox.DisplayMemberPath = nameof(DateOption.Label);
        _monthBox.SelectedValuePath = nameof(DateOption.Value);
        _monthBox.SelectedValue = selectedMonth;

        _yearBox.SelectionChanged += (_, _) => RefreshDays();
        _monthBox.SelectionChanged += (_, _) => RefreshDays();

        var root = new C.StackPanel { Margin = new Wpf.Thickness(25) };
        root.Children.Add(new C.TextBlock
        {
            Text = "تاریخ موردنظر را انتخاب کنید",
            FontSize = 21,
            FontWeight = Wpf.FontWeights.Bold,
            Foreground = new M.SolidColorBrush(M.Color.FromRgb(30, 41, 59)),
            Margin = new Wpf.Thickness(4, 0, 4, 12)
        });
        root.Children.Add(new C.TextBlock
        {
            Text = "روز، ماه و سال بر اساس تقویم هجری شمسی",
            FontSize = 12,
            Foreground = new M.SolidColorBrush(M.Color.FromRgb(100, 116, 139)),
            Margin = new Wpf.Thickness(4, 0, 4, 12)
        });

        var fields = new C.Grid();
        fields.ColumnDefinitions.Add(new C.ColumnDefinition());
        fields.ColumnDefinitions.Add(new C.ColumnDefinition());
        fields.ColumnDefinitions.Add(new C.ColumnDefinition());
        AddDateField(fields, 0, "روز", _dayBox);
        AddDateField(fields, 1, "ماه", _monthBox);
        AddDateField(fields, 2, "سال", _yearBox);
        root.Children.Add(fields);

        var actions = new C.StackPanel
        {
            Orientation = C.Orientation.Horizontal,
            HorizontalAlignment = Wpf.HorizontalAlignment.Left,
            Margin = new Wpf.Thickness(0, 20, 0, 0)
        };

        var todayButton = new C.Button
        {
            Content = "امروز",
            MinHeight = 40,
            MinWidth = 85,
            Margin = new Wpf.Thickness(4),
            Background = new M.SolidColorBrush(M.Color.FromRgb(226, 232, 240))
        };
        todayButton.Click += (_, _) =>
        {
            var today = DateTime.Today;
            _yearBox.SelectedValue = JalaliDate.CurrentYear(today);
            _monthBox.SelectedValue = JalaliDate.CurrentMonth(today);
            RefreshDays(new PersianCalendar().GetDayOfMonth(today));
        };

        var confirmButton = new C.Button
        {
            Content = "تأیید تاریخ",
            MinHeight = 40,
            MinWidth = 125,
            Margin = new Wpf.Thickness(4),
            Background = new M.SolidColorBrush(M.Color.FromRgb(37, 99, 235)),
            Foreground = M.Brushes.White,
            FontWeight = Wpf.FontWeights.SemiBold,
            IsDefault = true
        };
        confirmButton.Click += Confirm_Click;

        var cancelButton = new C.Button
        {
            Content = "انصراف",
            MinHeight = 40,
            MinWidth = 85,
            Margin = new Wpf.Thickness(4),
            IsCancel = true
        };

        actions.Children.Add(todayButton);
        actions.Children.Add(confirmButton);
        actions.Children.Add(cancelButton);
        root.Children.Add(actions);
        Content = root;

        RefreshDays(selectedDay);
    }

    private static void AddDateField(C.Grid grid, int column, string label, C.ComboBox combo)
    {
        var panel = new C.StackPanel { Margin = new Wpf.Thickness(3) };
        panel.Children.Add(new C.TextBlock
        {
            Text = label,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = new M.SolidColorBrush(M.Color.FromRgb(71, 85, 105)),
            Margin = new Wpf.Thickness(6, 0, 6, 3)
        });
        panel.Children.Add(combo);
        C.Grid.SetColumn(panel, column);
        grid.Children.Add(panel);
    }

    private void RefreshDays(int? preferredDay = null)
    {
        if (_refreshingDays || _yearBox.SelectedValue is not int year || _monthBox.SelectedValue is not int month)
            return;

        _refreshingDays = true;
        try
        {
            var previousDay = preferredDay ?? (_dayBox.SelectedValue is int currentDay ? currentDay : 1);
            var maximum = JalaliDate.DaysInMonth(year, month);
            _dayBox.ItemsSource = Enumerable.Range(1, maximum)
                .Select(day => new DateOption(day, JalaliDate.ToPersianDigits(day.ToString("00", CultureInfo.InvariantCulture))))
                .ToList();
            _dayBox.DisplayMemberPath = nameof(DateOption.Label);
            _dayBox.SelectedValuePath = nameof(DateOption.Value);
            _dayBox.SelectedValue = Math.Min(previousDay, maximum);
        }
        finally
        {
            _refreshingDays = false;
        }
    }

    private void Confirm_Click(object sender, Wpf.RoutedEventArgs e)
    {
        if (_yearBox.SelectedValue is not int year ||
            _monthBox.SelectedValue is not int month ||
            _dayBox.SelectedValue is not int day)
        {
            Wpf.MessageBox.Show("روز، ماه و سال را انتخاب کنید.", "انتخاب تاریخ", Wpf.MessageBoxButton.OK, Wpf.MessageBoxImage.Warning);
            return;
        }

        try
        {
            Result = JalaliDate.CreateDate(year, month, day);
            DialogResult = true;
        }
        catch (ArgumentOutOfRangeException)
        {
            Wpf.MessageBox.Show("تاریخ انتخاب‌شده معتبر نیست.", "انتخاب تاریخ", Wpf.MessageBoxButton.OK, Wpf.MessageBoxImage.Warning);
        }
    }
}
