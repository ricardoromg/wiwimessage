using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;
using WiwiWidget.Interop;
using WiwiWidget.Models;
using WiwiWidget.Services;

namespace WiwiWidget.Views
{
    public partial class WidgetWindow : Window
    {
        private const double ShadowPadding = 16.0;

        private readonly DropShadowEffect _cardShadow;
        private readonly DispatcherTimer _timestampTimer;
        private HwndSourceHook? _desktopHook;
        private AppConfig _config;
        private bool _isLocked;
        private long? _currentMessageUnixTime;
        private string? _lastTimestampTooltip;

        public event Action<double, double>? PositionChanged;
        public event Action? CopyMessageRequested;
        public event Action? RefreshRequested;
        public event Action<bool>? LockToggled;
        public event Action<bool>? StartupToggled;
        public event Action? ResetPositionRequested;
        public event Action? OpenHistoryRequested;
        public event Action? OpenSettingsRequested;
        public event Action? QuitRequested;

        public WidgetWindow(AppConfig config)
        {
            InitializeComponent();
            _cardShadow = CardShadow;
            _config = config.Clone();

            _timestampTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(30),
            };
            _timestampTimer.Tick += OnTimestampTimerTick;
            _timestampTimer.Start();

            SourceInitialized += OnSourceInitialized;
            Closed += OnWindowClosed;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

            ApplyConfig(config, startWithWindows: false);
            RestoreCachedMessage(config);
            ApplyInitialPosition(config);
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            _desktopHook = DesktopPinning.AttachDesktopPinning(this);
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _timestampTimer.Stop();
            _timestampTimer.Tick -= OnTimestampTimerTick;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            DesktopPinning.DetachDesktopPinning(this, _desktopHook);
            _desktopHook = null;
        }

        private void OnTimestampTimerTick(object? sender, EventArgs e)
        {
            RefreshTimestamp();
        }

        public void ApplyConfig(AppConfig config, bool startWithWindows)
        {
            _config = config.Clone();
            _isLocked = config.IsLocked;

            Width = config.WindowWidth + (ShadowPadding * 2);
            TitleText.Text = config.WidgetTitle;
            CardBorder.Cursor = _isLocked ? Cursors.Arrow : Cursors.SizeAll;
            CardBorder.CornerRadius = new CornerRadius(config.CornerRadius);
            CardBorder.BorderThickness = new Thickness(config.ShowBorder ? 1 : 0);
            CardBorder.Effect = config.ShowDropShadow ? _cardShadow : null;

            LockMenuItem.IsChecked = _isLocked;
            StartupMenuItem.IsChecked = startWithWindows;

            try
            {
                var fontFamily = new FontFamily(config.FontFamily);
                MessageText.FontFamily = fontFamily;
                MessageTitleText.FontFamily = fontFamily;
            }
            catch
            {
                var fallback = new FontFamily("Segoe UI");
                MessageText.FontFamily = fallback;
                MessageTitleText.FontFamily = fallback;
            }

            MessageText.FontSize = config.FontSize;
            MessageText.LineHeight = Math.Round(config.FontSize * 1.38);
            MessageText.FontWeight = ParseFontWeight(config.FontWeight);
            MessageText.FontStyle = config.IsItalic ? FontStyles.Italic : FontStyles.Normal;
            MessageText.TextAlignment = ParseTextAlignment(config.TextAlignment);

            MessageTitleText.FontSize = Math.Max(12, config.FontSize * 0.85);
            MessageTitleText.FontWeight = config.FontWeight is "SemiBold" or "Bold"
                ? FontWeights.Bold
                : FontWeights.SemiBold;
            MessageTitleText.FontStyle = config.IsItalic ? FontStyles.Italic : FontStyles.Normal;
            MessageTitleText.TextAlignment = ParseTextAlignment(config.TextAlignment);

            RefreshTimestamp();
            ApplyTheme();
        }

        public void SyncMenuState(bool isLocked, bool startWithWindows)
        {
            _isLocked = isLocked;
            _config.IsLocked = isLocked;
            CardBorder.Cursor = isLocked ? Cursors.Arrow : Cursors.SizeAll;
            LockMenuItem.IsChecked = isLocked;
            StartupMenuItem.IsChecked = startWithWindows;

            UpdateHeaderVisibilityAndPadding();
        }

        public void RestoreCachedMessage(AppConfig config)
        {
            if (string.IsNullOrWhiteSpace(config.Topic))
            {
                ShowPlaceholder("Right-click or open Settings from the tray to connect your ntfy topic.");
                return;
            }

            if (!string.IsNullOrEmpty(config.LastMessageText))
            {
                DisplayMessage(config.LastMessageText, config.LastMessageTitle, config.LastMessageUnixTime, animate: false);
            }
            else
            {
                ShowPlaceholder("Waiting for messages...");
            }
        }

        public void DisplayMessage(string text, string? title, long? unixTime, bool animate)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                MessageTitleText.Visibility = Visibility.Collapsed;
                MessageTitleText.Text = string.Empty;
            }
            else
            {
                MessageTitleText.Text = title.Trim();
                MessageTitleText.Visibility = Visibility.Visible;
            }

            MessageText.Text = string.IsNullOrEmpty(text) ? "(empty message)" : text;
            MessageText.Opacity = 1.0;

            _currentMessageUnixTime = unixTime;
            RefreshTimestamp();

            if (animate)
            {
                var fade = new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                MessageText.BeginAnimation(OpacityProperty, fade);
            }
        }

        public void ShowPlaceholder(string text)
        {
            MessageTitleText.Visibility = Visibility.Collapsed;
            MessageTitleText.Text = string.Empty;
            MessageText.Text = text;
            MessageText.Opacity = 0.68;
            _currentMessageUnixTime = null;
            RefreshTimestamp();
        }

        public void RefreshTimestamp()
        {
            TimestampText.Text = TimestampFormatter.FormatDisplay(_currentMessageUnixTime, _config.TimestampFormat);

            string? tooltip = TimestampFormatter.FormatExactTooltip(_currentMessageUnixTime);
            if (!string.Equals(_lastTimestampTooltip, tooltip, StringComparison.Ordinal))
            {
                _lastTimestampTooltip = tooltip;
                TimestampText.ToolTip = tooltip;
            }

            UpdateHeaderVisibilityAndPadding();
        }

        public void UpdateStatus(ConnectionState state, string detail)
        {
            StatusDot.Fill = state switch
            {
                ConnectionState.Connected => new SolidColorBrush(Color.FromRgb(52, 211, 153)),
                ConnectionState.Connecting or ConnectionState.Reconnecting => new SolidColorBrush(Color.FromRgb(251, 191, 36)),
                ConnectionState.AuthError => new SolidColorBrush(Color.FromRgb(248, 113, 113)),
                _ => new SolidColorBrush(Color.FromRgb(156, 163, 175)),
            };
            StatusDot.ToolTip = detail;
        }

        public void ApplyInitialPosition(AppConfig config)
        {
            double targetLeft;
            double targetTop;

            if (config.WindowLeft.HasValue && config.WindowTop.HasValue)
            {
                targetLeft = config.WindowLeft.Value;
                targetTop = config.WindowTop.Value;
            }
            else
            {
                (targetLeft, targetTop) = DesktopPinning.GetDefaultPosition(Width);
            }

            ClampAndMove(targetLeft, targetTop);
        }

        public void ResetToDefaultPosition()
        {
            (double left, double top) = DesktopPinning.GetDefaultPosition(Width);
            ClampAndMove(left, top);
            PositionChanged?.Invoke(Left, Top);
        }

        public void RestoreVisible()
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            Show();
            DesktopPinning.SendToBottom(this);
        }

        private void UpdateHeaderVisibilityAndPadding()
        {
            bool showDot = _config.ShowConnectionDot;
            bool showTitle = _config.ShowTitle;
            bool showLock = _isLocked && _config.ShowLockIndicator;
            bool showTimestamp = _config.ShowTimestamp && !string.IsNullOrEmpty(TimestampText.Text);

            StatusDot.Visibility = showDot ? Visibility.Visible : Visibility.Collapsed;
            TitleText.Visibility = showTitle ? Visibility.Visible : Visibility.Collapsed;
            LockBadge.Visibility = showLock ? Visibility.Visible : Visibility.Collapsed;
            TimestampText.Visibility = showTimestamp ? Visibility.Visible : Visibility.Collapsed;

            bool headerVisible = showDot || showTitle || showLock || showTimestamp;
            HeaderGrid.Visibility = headerVisible ? Visibility.Visible : Visibility.Collapsed;

            double p = _config.CardPadding;
            CardBorder.Padding = headerVisible
                ? new Thickness(p, Math.Round(p * 0.85), p, p)
                : new Thickness(p);
        }

        private void ClampAndMove(double left, double top)
        {
            double height = ActualHeight > 0 ? ActualHeight : 140;
            (double clampedLeft, double clampedTop) = DesktopPinning.ClampToVirtualScreen(left, top, Width, height);
            Left = clampedLeft;
            Top = clampedTop;
        }

        private void ApplyTheme()
        {
            byte alpha = (byte)Math.Round(Math.Clamp(_config.CardOpacity, 0.30, 1.00) * 255);

            if (_config.UseCustomColors)
            {
                if (!AppConfig.TryParseHexColor(_config.BackgroundColorHex, out byte bgR, out byte bgG, out byte bgB))
                {
                    (bgR, bgG, bgB) = (24, 26, 32);
                }

                if (!AppConfig.TryParseHexColor(_config.TextColorHex, out byte txtR, out byte txtG, out byte txtB))
                {
                    (txtR, txtG, txtB) = (248, 250, 252);
                }

                if (!AppConfig.TryParseHexColor(_config.BorderColorHex, out byte bdrR, out byte bdrG, out byte bdrB))
                {
                    (bdrR, bdrG, bdrB) = (255, 255, 255);
                }

                CardBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, bgR, bgG, bgB));
                CardBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(128, bdrR, bdrG, bdrB));
                TitleText.Foreground = new SolidColorBrush(Color.FromArgb(200, txtR, txtG, txtB));
                LockBadge.Foreground = new SolidColorBrush(Color.FromArgb(200, txtR, txtG, txtB));
                // TimestampText already has Opacity="0.72" in XAML; use full alpha to prevent double-muting.
                TimestampText.Foreground = new SolidColorBrush(Color.FromRgb(txtR, txtG, txtB));
                MessageTitleText.Foreground = new SolidColorBrush(Color.FromRgb(txtR, txtG, txtB));
                MessageText.Foreground = new SolidColorBrush(Color.FromRgb(txtR, txtG, txtB));
                return;
            }

            bool useLight = _config.ThemeMode switch
            {
                "Light" => true,
                "Dark" => false,
                _ => DesktopPinning.IsSystemLightTheme(),
            };

            if (useLight)
            {
                CardBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, 248, 250, 252));
                CardBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255));
                TitleText.Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105));
                LockBadge.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                TimestampText.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                MessageTitleText.Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42));
                MessageText.Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42));
            }
            else
            {
                CardBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, 24, 26, 32));
                CardBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255));
                TitleText.Foreground = new SolidColorBrush(Color.FromRgb(186, 194, 210));
                LockBadge.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
                TimestampText.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
                MessageTitleText.Foreground = new SolidColorBrush(Color.FromRgb(241, 245, 249));
                MessageText.Foreground = new SolidColorBrush(Color.FromRgb(248, 250, 252));
            }
        }

        private static FontWeight ParseFontWeight(string? weight)
        {
            return weight switch
            {
                "Medium" => FontWeights.Medium,
                "SemiBold" => FontWeights.SemiBold,
                "Bold" => FontWeights.Bold,
                _ => FontWeights.Normal,
            };
        }

        private static TextAlignment ParseTextAlignment(string? alignment)
        {
            return alignment switch
            {
                "Center" => TextAlignment.Center,
                "Right" => TextAlignment.Right,
                _ => TextAlignment.Left,
            };
        }

        private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_isLocked || e.ButtonState != MouseButtonState.Pressed)
            {
                return;
            }

            try
            {
                DragMove();
                ClampAndMove(Left, Top);
                DesktopPinning.SendToBottom(this);
                PositionChanged?.Invoke(Left, Top);
            }
            catch (InvalidOperationException)
            {
                // Ignore if mouse button released before DragMove started.
            }
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            Dispatcher.InvokeAsync(() =>
            {
                ClampAndMove(Left, Top);
                PositionChanged?.Invoke(Left, Top);
            });
        }

        private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.General
                && _config.ThemeMode == "Auto"
                && !_config.UseCustomColors)
            {
                Dispatcher.InvokeAsync(ApplyTheme);
            }
        }

        private void OnCopyMessageClick(object sender, RoutedEventArgs e) => CopyMessageRequested?.Invoke();
        private void OnRefreshClick(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();
        private void OnLockMenuClick(object sender, RoutedEventArgs e) => LockToggled?.Invoke(LockMenuItem.IsChecked);
        private void OnStartupMenuClick(object sender, RoutedEventArgs e) => StartupToggled?.Invoke(StartupMenuItem.IsChecked);
        private void OnResetPositionClick(object sender, RoutedEventArgs e) => ResetPositionRequested?.Invoke();
        private void OnHistoryClick(object sender, RoutedEventArgs e) => OpenHistoryRequested?.Invoke();
        private void OnSettingsClick(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();
        private void OnQuitClick(object sender, RoutedEventArgs e) => QuitRequested?.Invoke();
    }
}
