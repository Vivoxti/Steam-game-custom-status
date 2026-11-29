using System.IO;
using Microsoft.Win32;

namespace SteamGameCustomStatus.Infrastructure;

/// <summary>
/// Per-user "start with Windows" entry in HKCU\...\Run. Starts the executable directly into the tray, not through Steam.
/// </summary>
internal static class WindowsAutostart
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SteamGameCustomStatus";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(ValueName) is string command && !string.IsNullOrWhiteSpace(command);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (enabled)
            {
                var command = BuildCommand();
                if (command is null)
                {
                    return false;
                }

                key.SetValue(ValueName, command, RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Points an existing entry at the current executable when the registered one no longer exists (the exe was moved).
    /// An entry pointing at another existing copy is left alone.
    /// </summary>
    public static void RepairPathIfMoved()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key?.GetValue(ValueName) is not string command || string.IsNullOrWhiteSpace(command))
            {
                return;
            }

            var registeredPath = command.Trim().Trim('"');
            var currentCommand = BuildCommand();
            if (currentCommand is null || File.Exists(registeredPath))
            {
                return;
            }

            key.SetValue(ValueName, currentCommand, RegistryValueKind.String);
        }
        catch
        {
            // Best effort; the user can toggle the option again.
        }
    }

    private static string? BuildCommand()
    {
        var processPath = Environment.ProcessPath;
        return string.IsNullOrWhiteSpace(processPath) ? null : $"\"{processPath}\"";
    }
}
