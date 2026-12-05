using System.IO;
using System.Diagnostics;
using System.Text;

namespace LyraHR;

/// <summary>
/// Connects Windows to the device's WPA2 access point without requiring
/// manual network selection. The generated WLAN profile is scoped to the
/// current Windows user and the temporary XML file is deleted afterwards.
/// </summary>
public static class WifiNetworkService
{
    public static async Task ConnectToDeviceAccessPointAsync(
        string ssid,
        string password,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ssid))
            throw new ArgumentException("نام شبکه Wi-Fi دستگاه مشخص نشده است.", nameof(ssid));
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
            throw new ArgumentException("رمز شبکه Wi-Fi معتبر نیست.", nameof(password));

        var profilePath = Path.Combine(Path.GetTempPath(), $"nova-wifi-{Guid.NewGuid():N}.xml");
        try
        {
            var profile = BuildProfile(ssid, password);
            await File.WriteAllTextAsync(profilePath, profile, new UTF8Encoding(false), cancellationToken);

            // Replace an older profile too: the ESP32 may have regenerated
            // its per-device password after its filesystem was reset.
            try
            {
                await RunNetshAsync(
                    new[] { "wlan", "delete", "profile", $"name={ssid}" },
                    cancellationToken);
            }
            catch
            {
                // Missing profile is expected on the first setup.
            }

            await RunNetshAsync(
                new[] { "wlan", "add", "profile", $"filename={profilePath}", "user=current" },
                cancellationToken);

            // Trigger a fresh scan and wait briefly for the board's AP to
            // appear. This is more reliable after an ESP32 reboot than issuing
            // a connect request against a stale Windows WLAN scan cache.
            var scanDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(8);
            var networkVisible = false;
            while (DateTime.UtcNow < scanDeadline)
            {
                var scanOutput = await RunNetshAsync(
                    new[] { "wlan", "show", "networks", "mode=bssid" },
                    cancellationToken);
                if (scanOutput.Contains(ssid, StringComparison.OrdinalIgnoreCase))
                {
                    networkVisible = true;
                    break;
                }
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }

            if (!networkVisible)
                throw new TimeoutException("شبکه اختصاصی دستگاه در جست‌وجوی Wi-Fi ویندوز دیده نشد: " + ssid);

            await RunNetshAsync(
                new[] { "wlan", "connect", $"name={ssid}", $"ssid={ssid}" },
                cancellationToken);

            // Windows reports that the request was submitted before the WLAN
            // association and DHCP negotiation are necessarily complete.
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
        finally
        {
            try { File.Delete(profilePath); } catch { }
        }
    }

    private static string BuildProfile(string ssid, string password)
    {
        static string Xml(string value) => System.Security.SecurityElement.Escape(value) ?? string.Empty;
        var safeSsid = Xml(ssid);
        var safePassword = Xml(password);

        return $"""
            <?xml version="1.0"?>
            <WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1">
              <name>{safeSsid}</name>
              <SSIDConfig>
                <SSID>
                  <name>{safeSsid}</name>
                </SSID>
              </SSIDConfig>
              <connectionType>ESS</connectionType>
              <connectionMode>manual</connectionMode>
              <autoSwitch>false</autoSwitch>
              <MSM>
                <security>
                  <authEncryption>
                    <authentication>WPA2PSK</authentication>
                    <encryption>AES</encryption>
                    <useOneX>false</useOneX>
                  </authEncryption>
                  <sharedKey>
                    <keyType>passPhrase</keyType>
                    <protected>false</protected>
                    <keyMaterial>{safePassword}</keyMaterial>
                  </sharedKey>
                </security>
              </MSM>
            </WLANProfile>
            """;
    }

    private static async Task<string> RunNetshAsync(
        IEnumerable<string> arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "netsh.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException("اجرای ابزار مدیریت Wi-Fi ویندوز ممکن نشد.");

        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        var output = await outputTask;
        var error = await errorTask;
        if (process.ExitCode != 0)
        {
            var details = string.IsNullOrWhiteSpace(error) ? output : error;
            throw new InvalidOperationException(
                "اتصال خودکار به شبکه Wi-Fi دستگاه انجام نشد. " + details.Trim());
        }

        return output;
    }
}
