using System;
using System.IO;
using Microsoft.Win32;

namespace WiwiWidget.Services
{
    public sealed class StartupService
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "WiwiWidget";

        public bool IsRunningUnderDotnetHost()
        {
            string? processPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(processPath))
            {
                return true;
            }

            string exeName = Path.GetFileNameWithoutExtension(processPath);
            return string.Equals(exeName, "dotnet", StringComparison.OrdinalIgnoreCase);
        }

        public bool IsEnabled()
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
                object? value = key?.GetValue(ValueName);
                return value is string s && !string.IsNullOrWhiteSpace(s);
            }
            catch
            {
                return false;
            }
        }

        public (bool Success, string? ErrorMessage) SetEnabled(bool enabled)
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                    ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);

                if (key is null)
                {
                    return (false, "Could not open Windows startup registry key.");
                }

                if (!enabled)
                {
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
                    return (true, null);
                }

                if (IsRunningUnderDotnetHost())
                {
                    return (false, "Start with Windows can only be enabled when running the compiled WiwiWidget.exe directly (not via 'dotnet run').");
                }

                string? processPath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(processPath))
                {
                    return (false, "Unable to determine executable path.");
                }

                key.SetValue(ValueName, $"\"{processPath}\"", RegistryValueKind.String);
                return (true, null);
            }
            catch (Exception ex)
            {
                return (false, $"Failed to update startup setting: {ex.Message}");
            }
        }
    }
}
