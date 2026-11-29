using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using WiwiWidget.Models;
using WiwiWidget.Services;
using WiwiWidget.Views;

namespace WiwiWidget
{
    public partial class App : Application
    {
        private const string SingleInstanceMutexName = "Wiwimessage_SingleInstance_Mutex";

        private Mutex? _instanceMutex;
        private ConfigService? _configService;
        private StartupService? _startupService;
        private NtfyStreamService? _streamService;
        private TrayService? _trayService;
        private WidgetWindow? _widgetWindow;
        private SettingsWindow? _settingsWindow;
        private AppConfig _config = new();
        private string? _smokeTestDir;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            bool smokeTest = false;
            string? configDirOverride = null;

            for (int i = 0; i < e.Args.Length; i++)
            {
                if (string.Equals(e.Args[i], "--smoke-test", StringComparison.OrdinalIgnoreCase))
                {
                    smokeTest = true;
                }
                else if (string.Equals(e.Args[i], "--config-dir", StringComparison.OrdinalIgnoreCase)
                    && i + 1 < e.Args.Length)
                {
                    configDirOverride = e.Args[++i];
                }
            }

            if (!smokeTest)
            {
                _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
                if (!createdNew)
                {
                    _instanceMutex.Dispose();
                    _instanceMutex = null;
                    Shutdown(0);
                    return;
                }
            }
            else if (string.IsNullOrWhiteSpace(configDirOverride))
            {
                _smokeTestDir = Path.Combine(Path.GetTempPath(), $"Wiwimessage_Smoke_{Guid.NewGuid():N}");
                configDirOverride = _smokeTestDir;
            }

            SessionEnding += (_, _) => CleanupResources();

            _configService = new ConfigService(configDirOverride);
            _startupService = new StartupService();
            _streamService = new NtfyStreamService();
            _trayService = new TrayService();

            _config = _configService.Load();
            bool startWithWindows = _startupService.IsEnabled();

            _widgetWindow = new WidgetWindow(_config);
            _widgetWindow.ApplyConfig(_config, startWithWindows);
            _trayService.SyncMenuState(_config.ShowDesktopWidget, _config.IsLocked, startWithWindows);

            WireEvents();

            if (_config.ShowDesktopWidget || smokeTest)
            {
                _widgetWindow.Show();
            }

            if (smokeTest)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(800).ConfigureAwait(false);
                    await Dispatcher.InvokeAsync(() => Shutdown(0));
                });
                return;
            }

            _streamService.StartOrRestart(_config);

            if (string.IsNullOrWhiteSpace(_config.Topic))
            {
                Dispatcher.InvokeAsync(OpenSettings);
            }
        }

        private void WireEvents()
        {
            if (_widgetWindow is null || _trayService is null || _streamService is null)
            {
                return;
            }

            _widgetWindow.PositionChanged += OnWidgetPositionChanged;
            _widgetWindow.CopyMessageRequested += CopyLastMessage;
            _widgetWindow.RefreshRequested += RefreshNow;
            _widgetWindow.LockToggled += ToggleLock;
            _widgetWindow.StartupToggled += ToggleStartup;
            _widgetWindow.ResetPositionRequested += ResetPosition;
            _widgetWindow.OpenSettingsRequested += OpenSettings;
            _widgetWindow.QuitRequested += QuitApp;

            _trayService.TrayLeftClicked += () => Dispatcher.InvokeAsync(() =>
            {
                if (_config.ShowDesktopWidget)
                {
                    _widgetWindow?.RestoreVisible();
                }
                else
                {
                    OpenSettings();
                }
            });
            _trayService.OpenSettingsRequested += () => Dispatcher.InvokeAsync(OpenSettings);
            _trayService.RefreshRequested += () => Dispatcher.InvokeAsync(RefreshNow);
            _trayService.CopyMessageRequested += () => Dispatcher.InvokeAsync(CopyLastMessage);
            _trayService.ShowWidgetToggled += show => Dispatcher.InvokeAsync(() => ToggleShowWidget(show));
            _trayService.LockToggled += locked => Dispatcher.InvokeAsync(() => ToggleLock(locked));
            _trayService.StartupToggled += enabled => Dispatcher.InvokeAsync(() => ToggleStartup(enabled));
            _trayService.ResetPositionRequested += () => Dispatcher.InvokeAsync(ResetPosition);
            _trayService.QuitRequested += () => Dispatcher.InvokeAsync(QuitApp);

            _streamService.StatusChanged += args =>
            {
                Dispatcher.InvokeAsync(() =>
                {
                    _widgetWindow?.UpdateStatus(args.State, args.Detail);
                    _trayService?.UpdateStatus(args.State, args.Detail);
                });
            };

            _streamService.MessageReceived += args =>
            {
                Dispatcher.InvokeAsync(() => HandleIncomingMessage(args));
            };
        }

        private void HandleIncomingMessage(NtfyMessageReceivedEventArgs args)
        {
            NtfyMessage msg = args.Message;
            string text = msg.Message ?? string.Empty;
            string messageId = !string.IsNullOrEmpty(msg.Id) ? msg.Id : $"{msg.Time}:{text}";

            _config.LastMessageId = messageId;
            _config.LastMessageText = text;
            _config.LastMessageTitle = msg.Title;
            _config.LastMessageUnixTime = msg.Time > 0 ? msg.Time : DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            _widgetWindow?.DisplayMessage(text, msg.Title, _config.LastMessageUnixTime, animate: args.ShouldNotify);

            if (args.ShouldNotify && _config.NotificationsEnabled)
            {
                string notifTitle = !string.IsNullOrWhiteSpace(msg.Title)
                    ? $"{_config.NotificationTitle} — {msg.Title}"
                    : _config.NotificationTitle;
                _trayService?.ShowNotification(notifTitle, text);
            }

            SaveConfigInBackground();
        }

        private void OnWidgetPositionChanged(double left, double top)
        {
            _config.WindowLeft = Math.Round(left);
            _config.WindowTop = Math.Round(top);
            SaveConfigInBackground();
        }

        private void CopyLastMessage()
        {
            if (string.IsNullOrEmpty(_config.LastMessageText))
            {
                return;
            }

            try
            {
                Clipboard.SetText(_config.LastMessageText);
            }
            catch
            {
                // Ignore transient clipboard lock errors.
            }
        }

        private void RefreshNow()
        {
            _streamService?.ForceRefresh();
        }

        private void ToggleShowWidget(bool showDesktopWidget)
        {
            _config.ShowDesktopWidget = showDesktopWidget;
            if (showDesktopWidget)
            {
                _widgetWindow?.RestoreVisible();
            }
            else
            {
                _widgetWindow?.Hide();
            }

            bool startup = _startupService?.IsEnabled() ?? false;
            _trayService?.SyncMenuState(showDesktopWidget, _config.IsLocked, startup);
            SaveConfigInBackground();
        }

        private void ToggleLock(bool isLocked)
        {
            _config.IsLocked = isLocked;
            bool startup = _startupService?.IsEnabled() ?? false;
            _widgetWindow?.SyncMenuState(isLocked, startup);
            _trayService?.SyncMenuState(_config.ShowDesktopWidget, isLocked, startup);
            SaveConfigInBackground();
        }

        private void ToggleStartup(bool enabled)
        {
            if (_startupService is null)
            {
                return;
            }

            (bool success, string? error) = _startupService.SetEnabled(enabled);
            bool actualState = _startupService.IsEnabled();
            _widgetWindow?.SyncMenuState(_config.IsLocked, actualState);
            _trayService?.SyncMenuState(_config.ShowDesktopWidget, _config.IsLocked, actualState);

            if (!success && !string.IsNullOrWhiteSpace(error))
            {
                MessageBox.Show(error, "Wiwimessage Startup", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void ResetPosition()
        {
            _widgetWindow?.ResetToDefaultPosition();
        }

        private void OpenSettings()
        {
            if (_streamService is null || _startupService is null)
            {
                return;
            }

            if (_settingsWindow is not null)
            {
                _settingsWindow.Activate();
                return;
            }

            var dialog = new SettingsWindow(
                _config,
                _streamService,
                _startupService,
                (title, body) => _trayService?.ShowNotification(title, body));
            _settingsWindow = dialog;
            dialog.Closed += (_, _) => _settingsWindow = null;

            bool? saved = dialog.ShowDialog();
            if (saved == true && dialog.UpdatedConfig is not null)
            {
                AppConfig next = dialog.UpdatedConfig;
                bool connectionChanged =
                    !string.Equals(_config.ServerUrl, next.ServerUrl, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(_config.Topic, next.Topic, StringComparison.Ordinal);

                if (connectionChanged)
                {
                    next.LastMessageId = null;
                    next.LastMessageText = null;
                    next.LastMessageTitle = null;
                    next.LastMessageUnixTime = null;
                }

                _config = next;

                // Apply startup change if toggled.
                bool currentStartup = _startupService.IsEnabled();
                if (dialog.DesiredStartWithWindows != currentStartup)
                {
                    (bool ok, string? err) = _startupService.SetEnabled(dialog.DesiredStartWithWindows);
                    if (!ok && !string.IsNullOrWhiteSpace(err))
                    {
                        MessageBox.Show(err, "Wiwimessage Startup", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                }

                bool actualStartup = _startupService.IsEnabled();
                _widgetWindow?.ApplyConfig(_config, actualStartup);
                _trayService?.SyncMenuState(_config.ShowDesktopWidget, _config.IsLocked, actualStartup);

                if (_config.ShowDesktopWidget)
                {
                    _widgetWindow?.RestoreVisible();
                }
                else
                {
                    _widgetWindow?.Hide();
                }

                if (connectionChanged)
                {
                    _widgetWindow?.RestoreCachedMessage(_config);
                }

                SaveConfigInBackground();
                _streamService.StartOrRestart(_config);
            }
        }

        private void SaveConfigInBackground()
        {
            if (_configService is null)
            {
                return;
            }

            AppConfig snapshot = _config.Clone();
            _ = Task.Run(async () =>
            {
                try
                {
                    await _configService.SaveAsync(snapshot).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort persistence.
                }
            });
        }

        private void QuitApp()
        {
            CleanupResources();
            Shutdown(0);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            CleanupResources();
            base.OnExit(e);
        }

        private void CleanupResources()
        {
            _streamService?.Dispose();
            _streamService = null;

            _trayService?.Dispose();
            _trayService = null;

            _configService?.Dispose();
            _configService = null;

            if (_instanceMutex is not null)
            {
                try
                {
                    _instanceMutex.ReleaseMutex();
                }
                catch
                {
                }

                _instanceMutex.Dispose();
                _instanceMutex = null;
            }

            if (!string.IsNullOrWhiteSpace(_smokeTestDir) && Directory.Exists(_smokeTestDir))
            {
                try
                {
                    Directory.Delete(_smokeTestDir, recursive: true);
                }
                catch
                {
                }
            }
        }
    }
}
