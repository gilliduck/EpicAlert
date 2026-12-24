using Microsoft.Win32;

namespace EpicAlert.App.Services;

public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "EpicAlert";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var existing = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(existing);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enabled, FileLogger logger)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    logger.Warn("Cannot enable startup entry: Environment.ProcessPath is empty.");
                    return false;
                }

                key.SetValue(ValueName, $"\"{exePath}\"", RegistryValueKind.String);
                logger.Info($"Enabled Start with Windows: \"{exePath}\"");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                logger.Info("Disabled Start with Windows.");
            }

            return true;
        }
        catch (Exception ex)
        {
            logger.Error($"Failed to update Start with Windows setting (enabled={enabled}).", ex);
            return false;
        }
    }
}
