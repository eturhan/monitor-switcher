using System.IO;
using System.Security;
using Microsoft.Win32;

namespace MonitorSwitcher;

internal static class StartupRegistration
{
    internal const string LaunchArgument = "--startup";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string EntryName = "Monitor Switcher";

    internal static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(EntryName) is string;
    }

    internal static void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            using var existingKey = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            existingKey?.DeleteValue(EntryName, throwOnMissingValue: false);
            return;
        }

        string? executable = Environment.ProcessPath;
        if (executable is null || string.Equals(Path.GetFileName(executable), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Open MonitorSwitcher.exe to enable startup.");

        string command = $"\"{executable}\" {LaunchArgument}";
        if (command.Length > 260)
            throw new InvalidOperationException("Move Monitor Switcher to a shorter folder path to enable startup.");

        using var key = Registry.CurrentUser.CreateSubKey(RunKey)
            ?? throw new InvalidOperationException("Could not open the Windows startup settings.");
        key.SetValue(EntryName, command, RegistryValueKind.String);
    }

    internal static bool IsRegistryError(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException;
}
