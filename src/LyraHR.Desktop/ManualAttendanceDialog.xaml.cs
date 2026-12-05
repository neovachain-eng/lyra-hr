using System.Windows;
using System.Windows.Controls;

namespace LyraHR;

public partial class ManualAttendanceDialog : Window
{
    public Employee? SelectedEmployee => EmployeeBox.SelectedItem as Employee;
    public string EventType => (TypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "ورود";
    public string Note => NoteBox.Text.Trim();

    public DateTime? SelectedTimestamp
    {
        get
        {
            if (AttendanceDatePicker.SelectedDate is not DateTime date ||
                !AttendanceWorkflow.TryParseClockTime(TimeBox.Text, out var time))
                return null;

            return DateTime.SpecifyKind(date.Date.Add(time), DateTimeKind.Local);
        }
    }

    public ManualAttendanceDialog(
        List<Employee> employees,
        Employee? initialEmployee = null,
        string initialEventType = "ورود",
        DateTime? initialDate = null,
        bool requireExplicitTime = false)
    {
        InitializeComponent();
        EmployeeBox.ItemsSource = employees;

        if (initialEmployee is not null)
        {
            EmployeeBox.SelectedItem = employees.FirstOrDefault(x => x.Id == initialEmployee.Id);
            EmployeeBox.IsEnabled = false;
        }
        if (EmployeeBox.SelectedIndex < 0 && employees.Count > 0)
            EmployeeBox.SelectedIndex = 0;

        TypeBox.SelectedIndex = initialEventType == "خروج" ? 1 : 0;
        AttendanceDatePicker.SelectedDate = (initialDate ?? DateTime.Today).Date;
        TimeBox.Text = requireExplicitTime ? "" : DateTime.Now.ToString("HH:mm");
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedEmployee is null)
        {
            System.Windows.MessageBox.Show("کارمند را انتخاب کنید.");
            return;
        }

        if (AttendanceDatePicker.SelectedDate is null)
        {
            System.Windows.MessageBox.Show("تاریخ تردد را انتخاب کنید.");
            return;
        }

        if (!AttendanceWorkflow.TryParseClockTime(TimeBox.Text, out _))
        {
            System.Windows.MessageBox.Show("ساعت را با قالب ۲۴ ساعته HH:mm وارد کنید؛ مثلاً 17:30.");
            TimeBox.Focus();
            return;
        }

        if (SelectedTimestamp is not DateTime timestamp || timestamp > DateTime.Now)
        {
            System.Windows.MessageBox.Show("زمان ثبت تردد نمی‌تواند در آینده باشد.");
            return;
        }

        if (string.IsNullOrWhiteSpace(Note))
        {
            System.Windows.MessageBox.Show("ثبت دستی باید دلیل داشته باشد.");
            NoteBox.Focus();
            return;
        }

        DialogResult = true;
    }
}
