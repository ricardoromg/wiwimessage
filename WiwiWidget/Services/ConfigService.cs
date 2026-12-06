using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WiwiWidget.Models;

namespace WiwiWidget.Services
{
    public sealed class ConfigService : IDisposable
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
        };

        private readonly string _configDir;
        private readonly string _configPath;
        private readonly SemaphoreSlim _ioLock = new(1, 1);

        public ConfigService(string? configDirOverride = null)
        {
            if (string.IsNullOrWhiteSpace(configDirOverride))
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                _configDir = Path.Combine(appData, "Wiwimessage");
                _configPath = Path.Combine(_configDir, "config.json");
                TryMigrateLegacyConfig(Path.Combine(appData, "WiwiWidget", "config.json"));
            }
            else
            {
                _configDir = configDirOverride;
                _configPath = Path.Combine(_configDir, "config.json");
            }
        }

        private void TryMigrateLegacyConfig(string legacyPath)
        {
            try
            {
                if (!File.Exists(_configPath) && File.Exists(legacyPath))
                {
                    Directory.CreateDirectory(_configDir);
                    File.Copy(legacyPath, _configPath, overwrite: false);
                }
            }
            catch
            {
                // Best-effort migration only.
            }
        }

        public string ConfigPath => _configPath;

        public AppConfig Load() => Load(out _);

        public AppConfig Load(out bool visualMigrated)
        {
            visualMigrated = false;

            _ioLock.Wait();
            try
            {
                if (!File.Exists(_configPath))
                {
                    var fresh = new AppConfig { UiVersion = AppConfig.CurrentUiVersion };
                    fresh.Normalize();
                    return fresh;
                }

                string json = File.ReadAllText(_configPath, Encoding.UTF8);
                AppConfig? config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (config is null)
                {
                    config = new AppConfig { UiVersion = AppConfig.CurrentUiVersion };
                }
                else if (config.UiVersion < AppConfig.CurrentUiVersion)
                {
                    config.ApplyGpuiVisualDefaults();
                    visualMigrated = true;
                }

                config.Normalize();
                config.AccessToken = UnprotectToken(config.EncryptedAccessToken);
                return config;
            }
            catch (JsonException)
            {
                BackupCorruptConfig();
                visualMigrated = false;
                var fallback = new AppConfig { UiVersion = AppConfig.CurrentUiVersion };
                fallback.Normalize();
                return fallback;
            }
            catch (IOException)
            {
                visualMigrated = false;
                var fallback = new AppConfig { UiVersion = AppConfig.CurrentUiVersion };
                fallback.Normalize();
                return fallback;
            }
            finally
            {
                _ioLock.Release();
            }
        }

        public async Task SaveAsync(AppConfig config)
        {
            AppConfig snapshot = config.Clone();
            snapshot.Normalize();
            snapshot.EncryptedAccessToken = ProtectToken(snapshot.AccessToken);

            await _ioLock.WaitAsync().ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(_configDir);
                string tempPath = Path.Combine(_configDir, $"config.{Guid.NewGuid():N}.tmp");
                string json = JsonSerializer.Serialize(snapshot, JsonOptions);

                await File.WriteAllTextAsync(tempPath, json, Encoding.UTF8).ConfigureAwait(false);
                File.Move(tempPath, _configPath, overwrite: true);
            }
            finally
            {
                _ioLock.Release();
            }
        }

        public void Save(AppConfig config)
        {
            SaveAsync(config).GetAwaiter().GetResult();
        }

        private void BackupCorruptConfig()
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    string backupPath = Path.Combine(_configDir, "config.json.bak");
                    File.Copy(_configPath, backupPath, overwrite: true);
                }
            }
            catch
            {
                // Best-effort backup only.
            }
        }

        private static string? ProtectToken(string? plaintext)
        {
            if (string.IsNullOrEmpty(plaintext))
            {
                return null;
            }

            byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
            byte[] protectedBytes = DpapiProtect(plainBytes);
            return Convert.ToBase64String(protectedBytes);
        }

        private static string UnprotectToken(string? base64Ciphertext)
        {
            if (string.IsNullOrWhiteSpace(base64Ciphertext))
            {
                return string.Empty;
            }

            try
            {
                byte[] cipherBytes = Convert.FromBase64String(base64Ciphertext);
                byte[] plainBytes = DpapiUnprotect(cipherBytes);
                return Encoding.UTF8.GetString(plainBytes);
            }
            catch
            {
                return string.Empty;
            }
        }

        private const int CryptProtectUiForbidden = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptProtectData(
            ref DataBlob pDataIn,
            string? szDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptUnprotectData(
            ref DataBlob pDataIn,
            IntPtr ppszDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        private static byte[] DpapiProtect(byte[] data)
        {
            DataBlob inBlob = default;
            DataBlob outBlob = default;
            try
            {
                inBlob.cbData = data.Length;
                inBlob.pbData = Marshal.AllocHGlobal(data.Length);
                Marshal.Copy(data, 0, inBlob.pbData, data.Length);

                if (!CryptProtectData(
                    ref inBlob,
                    "Wiwimessage Access Token",
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out outBlob))
                {
                    throw new InvalidOperationException($"CryptProtectData failed: {Marshal.GetLastWin32Error()}");
                }

                byte[] result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally
            {
                if (inBlob.pbData != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(inBlob.pbData);
                }

                if (outBlob.pbData != IntPtr.Zero)
                {
                    LocalFree(outBlob.pbData);
                }
            }
        }

        private static byte[] DpapiUnprotect(byte[] data)
        {
            DataBlob inBlob = default;
            DataBlob outBlob = default;
            try
            {
                inBlob.cbData = data.Length;
                inBlob.pbData = Marshal.AllocHGlobal(data.Length);
                Marshal.Copy(data, 0, inBlob.pbData, data.Length);

                if (!CryptUnprotectData(
                    ref inBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out outBlob))
                {
                    throw new InvalidOperationException($"CryptUnprotectData failed: {Marshal.GetLastWin32Error()}");
                }

                byte[] result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally
            {
                if (inBlob.pbData != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(inBlob.pbData);
                }

                if (outBlob.pbData != IntPtr.Zero)
                {
                    LocalFree(outBlob.pbData);
                }
            }
        }

        public void Dispose()
        {
            _ioLock.Dispose();
        }
    }
}
