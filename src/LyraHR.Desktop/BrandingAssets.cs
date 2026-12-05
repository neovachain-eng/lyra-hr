using System.IO;
using System.Drawing;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LyraHR;

public static class BrandingAssets
{
    private static Stream? OpenResource(string resourcePath)
    {
        try
        {
            var uri = new Uri("/" + resourcePath, UriKind.Relative);
            return System.Windows.Application.GetResourceStream(uri)?.Stream;
        }
        catch
        {
            return null;
        }
    }

    public static BitmapImage? LoadLogoImage()
    {
        using var stream = OpenResource("assets/branding/nova-logo.png");
        if (stream is null) return null;

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    public static ImageSource? LoadWindowIcon()
    {
        using var stream = OpenResource("assets/branding/nova-logo.ico");
        if (stream is null) return null;

        try
        {
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch
        {
            return null;
        }
    }

    public static Icon? LoadTrayIcon()
    {
        using var stream = OpenResource("assets/branding/nova-logo.ico");
        if (stream is null) return null;

        try
        {
            using var icon = new Icon(stream);
            return (Icon)icon.Clone();
        }
        catch
        {
            return null;
        }
    }
}
