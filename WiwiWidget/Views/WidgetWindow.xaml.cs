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
        private const double ShadowPadding = 8.0;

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
                ConnectionState.Connected => new SolidColorBrush(Color.FromRgb(0x73, 0xC9, 0x91)),
                ConnectionState.Connecting or ConnectionState.Reconnecting => new SolidColorBrush(Color.FromRgb(0xE5, 0xC0, 0x7B)),
                ConnectionState.AuthError => new SolidColorBrush(Color.FromRgb(0xE0, 0x6C, 0x75)),
                _ => new SolidColorBrush(Color.FromRgb(0x6E, 0x76, 0x81)),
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
            HeaderDivider.Visibility = headerVisible ? Visibility.Visible : Visibility.Collapsed;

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
                    (bgR, bgG, bgB) = (40, 44, 51);
                }

                if (!AppConfig.TryParseHexColor(_config.TextColorHex, out byte txtR, out byte txtG, out byte txtB))
                {
                    (txtR, txtG, txtB) = (220, 224, 229);
                }

                if (!AppConfig.TryParseHexColor(_config.BorderColorHex, out byte bdrR, out byte bdrG, out byte bdrB))
                {
                    (bdrR, bdrG, bdrB) = (59, 64, 74);
                }

                Color bg = Color.FromRgb(bgR, bgG, bgB);
                Color txt = Color.FromRgb(txtR, txtG, txtB);
                Color bdr = Color.FromRgb(bdrR, bdrG, bdrB);

                CardBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, bg.R, bg.G, bg.B));
                CardBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(128, bdr.R, bdr.G, bdr.B));
                HeaderDivider.Background = new SolidColorBrush(Color.FromArgb(90, bdr.R, bdr.G, bdr.B));
                TitleText.Foreground = new SolidColorBrush(Color.FromArgb(200, txt.R, txt.G, txt.B));
                LockBadge.Foreground = new SolidColorBrush(Color.FromArgb(200, txt.R, txt.G, txt.B));
                // TimestampText already has Opacity="0.65" in XAML; use full alpha to prevent double-muting.
                TimestampText.Foreground = new SolidColorBrush(txt);
                MessageTitleText.Foreground = new SolidColorBrush(txt);
                MessageText.Foreground = new SolidColorBrush(txt);

                double luminance = (0.299 * bg.R) + (0.587 * bg.G) + (0.114 * bg.B);
                bool dark = luminance < 140.0;
                Color surface = dark ? Blend(bg, Colors.White, 0.05) : Blend(bg, Colors.White, 0.50);
                Color hover = dark ? Blend(bg, Colors.White, 0.14) : Blend(bg, Colors.Black, 0.08);
                Color border = Blend(bg, bdr, 0.45);
                Color divider = Blend(bg, bdr, 0.25);

                ApplyContextMenuPalette(surface, hover, border, divider, txt, bdr);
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
                CardBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, 250, 250, 250));
                CardBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(220, 223, 228));
                HeaderDivider.Background = new SolidColorBrush(Color.FromRgb(228, 230, 235));
                TitleText.Foreground = new SolidColorBrush(Color.FromRgb(75, 85, 99));
                LockBadge.Foreground = new SolidColorBrush(Color.FromRgb(110, 119, 129));
                TimestampText.Foreground = new SolidColorBrush(Color.FromRgb(110, 119, 129));
                MessageTitleText.Foreground = new SolidColorBrush(Color.FromRgb(36, 41, 47));
                MessageText.Foreground = new SolidColorBrush(Color.FromRgb(36, 41, 47));

                ApplyContextMenuPalette(
                    surface: Color.FromRgb(0xFA, 0xFA, 0xFA),
                    hover: Color.FromRgb(0xE5, 0xE7, 0xEB),
                    border: Color.FromRgb(0xDC, 0xDF, 0xE4),
                    divider: Color.FromRgb(0xE4, 0xE6, 0xEB),
                    primaryText: Color.FromRgb(0x24, 0x29, 0x2F),
                    accent: Color.FromRgb(0x5C, 0x78, 0xE2));
            }
            else
            {
                CardBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, 40, 44, 51));
                CardBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(59, 64, 74));
                HeaderDivider.Background = new SolidColorBrush(Color.FromRgb(50, 55, 65));
                TitleText.Foreground = new SolidColorBrush(Color.FromRgb(169, 177, 188));
                LockBadge.Foreground = new SolidColorBrush(Color.FromRgb(110, 118, 129));
                TimestampText.Foreground = new SolidColorBrush(Color.FromRgb(110, 118, 129));
                MessageTitleText.Foreground = new SolidColorBrush(Color.FromRgb(220, 224, 229));
                MessageText.Foreground = new SolidColorBrush(Color.FromRgb(220, 224, 229));

                ApplyContextMenuPalette(
                    surface: Color.FromRgb(0x28, 0x2C, 0x33),
                    hover: Color.FromRgb(0x35, 0x3B, 0x45),
                    border: Color.FromRgb(0x3B, 0x40, 0x4A),
                    divider: Color.FromRgb(0x32, 0x37, 0x41),
                    primaryText: Color.FromRgb(0xDC, 0xE0, 0xE5),
                    accent: Color.FromRgb(0x74, 0xAD, 0xE8));
            }
        }

        private void ApplyContextMenuPalette(
            Color surface,
            Color hover,
            Color border,
            Color divider,
            Color primaryText,
            Color accent)
        {
            CardContextMenu.Resources["SurfaceBgBrush"] = new SolidColorBrush(surface);
            CardContextMenu.Resources["HoverBgBrush"] = new SolidColorBrush(hover);
            CardContextMenu.Resources["BorderStrokeBrush"] = new SolidColorBrush(border);
            CardContextMenu.Resources["DividerBrush"] = new SolidColorBrush(divider);
            CardContextMenu.Resources["PrimaryTextBrush"] = new SolidColorBrush(primaryText);
            CardContextMenu.Resources["AccentBgBrush"] = new SolidColorBrush(accent);
        }

        private static Color Blend(Color a, Color b, double t)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            byte r = (byte)Math.Round(a.R + ((b.R - a.R) * t));
            byte g = (byte)Math.Round(a.G + ((b.G - a.G) * t));
            byte bl = (byte)Math.Round(a.B + ((b.B - a.B) * t));
            return Color.FromRgb(r, g, bl);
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

        private void OnCardContextMenuOpened(object sender, RoutedEventArgs e)
        {
            IntPtr hwnd = (PresentationSource.FromVisual(CardContextMenu) as HwndSource)?.Handle ?? IntPtr.Zero;
            DesktopPinning.SetRoundedPopupCorners(hwnd);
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
