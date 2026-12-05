using System.Windows;

namespace LyraHR;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var database = new Database();
            if (!database.HasAdminPassword)
            {
                var setup = new AdminSetupWindow(database);
                if (setup.ShowDialog() != true)
                {
                    Shutdown();
                    return;
                }
            }

            var adminWindow = new MainWindow(database);
            adminWindow.Show();
            adminWindow.StartBackgroundServices();
            adminWindow.Hide();

            var homeWindow = new HomeWindow(database, adminWindow, adminWindow.Device);
            MainWindow = homeWindow;
            homeWindow.Show();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show("اجرای نُوا با خطا روبه‌رو شد:\n" + ex.Message, "نُوا", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }
}
