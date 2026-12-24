using System.Diagnostics;
using Microsoft.Win32;

namespace EpicAlert.App.Services;

public static class StoreLauncher
{
    private const string LauncherProtocolKey = @"com.epicgames.launcher\shell\open\command";

    public static void OpenOffer(string launcherUrl, string webUrl, FileLogger logger)
    {
        string? reason = null;
        if (!string.IsNullOrWhiteSpace(launcherUrl) && IsEpicLauncherProtocolRegistered(out reason))
        {
            try
            {
                var process = Process.Start(new ProcessStartInfo(launcherUrl)
                {
                    UseShellExecute = true
                });

                if (process is not null)
                {
                    process.Dispose();
                    logger.Info($"Opened in Epic Games Launcher: {launcherUrl}");
                    return;
                }

                logger.Warn($"Launcher returned null process for '{launcherUrl}'; falling back to browser.");
            }
            catch (Exception ex)
            {
                logger.Warn($"Failed to launch '{launcherUrl}' ({ex.GetType().Name}: {ex.Message}); falling back to browser.");
            }
        }
        else
        {
            logger.Info($"Epic Games Launcher unavailable ({reason ?? "not registered"}); opening browser fallback: {webUrl}");
        }

        OpenBrowser(webUrl, logger);
    }

    public static void OpenBrowser(string webUrl, FileLogger logger)
    {
        if (string.IsNullOrWhiteSpace(webUrl))
        {
            return;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(webUrl)
            {
                UseShellExecute = true
            });
            logger.Info($"Opened web URL: {webUrl}");
        }
        catch (Exception ex)
        {
            logger.Error($"Failed to open web URL '{webUrl}'.", ex);
        }
    }

    public static bool IsEpicLauncherProtocolRegistered(out string? reason)
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(LauncherProtocolKey);
            var command = key?.GetValue(null) as string;

            if (string.IsNullOrWhiteSpace(command))
            {
                reason = "registry protocol missing";
                return false;
            }

            var exePath = ExtractExecutablePath(command);
            if (!string.IsNullOrWhiteSpace(exePath) && !File.Exists(exePath))
            {
                reason = $"registered executable not found: {exePath}";
                return false;
            }

            reason = null;
            return true;
        }
        catch (Exception ex)
        {
            reason = $"registry check failed: {ex.Message}";
            return false;
        }
    }

    internal static string? ExtractExecutablePath(string command)
    {
        var trimmed = command.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (trimmed.StartsWith('"'))
        {
            var endQuote = trimmed.IndexOf('"', 1);
            return endQuote > 1 ? trimmed[1..endQuote] : null;
        }

        var exeIndex = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIndex >= 0)
        {
            return trimmed[..(exeIndex + 4)].Trim();
        }

        var firstSpace = trimmed.IndexOf(' ');
        return firstSpace > 0 ? trimmed[..firstSpace] : trimmed;
    }
}
