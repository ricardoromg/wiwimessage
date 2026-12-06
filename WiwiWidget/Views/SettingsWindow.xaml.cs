using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;
using WiwiWidget.Interop;
using WiwiWidget.Models;
using WiwiWidget.Services;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace WiwiWidget.Views
{
    public partial class SettingsWindow : Window
    {
        private enum NavPage
        {
            Connection,
            Appearance,
            Behavior,
            History,
        }

        private readonly NtfyStreamService _streamService;
        private readonly StartupService _startupService;
        private readonly HistoryService _historyService;
        private readonly Action<string, string>? _sendTestNotification;
        private readonly AppConfig _originalConfig;
        private readonly DropShadowEffect _previewCardShadow;
        private readonly long _previewFallbackUnixTime;
        private readonly DispatcherTimer _searchDebounceTimer;
        private readonly DispatcherTimer _historyTimeTimer;

        private CancellationTokenSource? _testCts;
        private CancellationTokenSource? _historyRefreshCts;
        private bool _syncingToken;
        private bool _updatingUi = true;
        private string? _lastThemeKey;
        private NavPage _activeNavPage = NavPage.Connection;
        private List<HistoryEntry> _displayedHistoryEntries = new();

        private string _lastValidBgHex = AppConfig.DefaultBackgroundHex;
        private string _lastValidTextHex = AppConfig.DefaultTextHex;
        private string _lastValidBorderHex = AppConfig.DefaultBorderHex;

        public AppConfig? UpdatedConfig { get; private set; }
        public bool DesiredStartWithWindows { get; private set; }
        public bool KeepHistoryOnConnectionChange { get; private set; }

        public SettingsWindow(
            AppConfig currentConfig,
            NtfyStreamService streamService,
            StartupService startupService,
            HistoryService historyService,
            Action<string, string>? sendTestNotification = null,
            bool openHistoryTab = false)
        {
            InitializeComponent();

            _streamService = streamService;
            _startupService = startupService;
            _historyService = historyService;
            _sendTestNotification = sendTestNotification;
            _originalConfig = currentConfig.Clone();
            _previewCardShadow = PreviewCardShadow;
            _previewFallbackUnixTime = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds();

            _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _searchDebounceTimer.Tick += OnSearchDebounceTick;

            _historyTimeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _historyTimeTimer.Tick += OnHistoryTimeTimerTick;

            PopulateFonts(currentConfig.FontFamily);
            LoadValues(currentConfig);
            TryLoadWallpaperBackdrop();

            _updatingUi = false;
            UpdateHttpWarning();
            UpdateColorSwatches();
            UpdatePreview();

            _historyService.HistoryChanged += OnHistoryServiceChanged;
            RefreshHistoryList();

            SelectNavPage(openHistoryTab ? NavPage.History : NavPage.Connection);

            SourceInitialized += (_, _) => ApplySettingsTheme(force: true);
            Closed += OnWindowClosed;
        }

        public void SelectHistoryTab()
        {
            SelectNavPage(NavPage.History);
        }

        private void OnNavChecked(object sender, RoutedEventArgs e)
        {
            if (_updatingUi || PageConnection is null)
            {
                return;
            }

            if (ReferenceEquals(sender, NavConnection))
            {
                SelectNavPage(NavPage.Connection);
            }
            else if (ReferenceEquals(sender, NavAppearance))
            {
                SelectNavPage(NavPage.Appearance);
            }
            else if (ReferenceEquals(sender, NavBehavior))
            {
                SelectNavPage(NavPage.Behavior);
            }
            else if (ReferenceEquals(sender, NavHistory))
            {
                SelectNavPage(NavPage.History);
            }
        }

        private void SelectNavPage(NavPage page)
        {
            _activeNavPage = page;

            bool prevUpdating = _updatingUi;
            _updatingUi = true;
            NavConnection.IsChecked = page == NavPage.Connection;
            NavAppearance.IsChecked = page == NavPage.Appearance;
            NavBehavior.IsChecked = page == NavPage.Behavior;
            NavHistory.IsChecked = page == NavPage.History;
            _updatingUi = prevUpdating;

            PageConnection.Visibility = page == NavPage.Connection ? Visibility.Visible : Visibility.Collapsed;
            PageAppearance.Visibility = page == NavPage.Appearance ? Visibility.Visible : Visibility.Collapsed;
            PageBehavior.Visibility = page == NavPage.Behavior ? Visibility.Visible : Visibility.Collapsed;
            PageHistory.Visibility = page == NavPage.History ? Visibility.Visible : Visibility.Collapsed;

            PreviewBackdrop.Visibility = page == NavPage.Appearance ? Visibility.Visible : Visibility.Collapsed;

            if (page == NavPage.History)
            {
                RefreshHistoryList();
                _historyTimeTimer.Start();
            }
            else
            {
                _historyTimeTimer.Stop();
            }
        }

        private void TryLoadWallpaperBackdrop()
        {
            try
            {
                string? wallpaperPath = DesktopPinning.GetDesktopWallpaperPath();
                if (string.IsNullOrWhiteSpace(wallpaperPath))
                {
                    return;
                }

                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 600;
                bitmap.UriSource = new Uri(wallpaperPath, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();

                PreviewBackdrop.Background = new ImageBrush(bitmap)
                {
                    Stretch = Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center,
                    AlignmentY = AlignmentY.Center,
                };
            }
            catch
            {
                // Keep default gradient backdrop if wallpaper cannot be decoded.
            }
        }

        private void PopulateFonts(string selectedFont)
        {
            List<string> fontNames = Fonts.SystemFontFamilies
                .Select(f => f.Source)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (!string.IsNullOrWhiteSpace(selectedFont)
                && !fontNames.Contains(selectedFont, StringComparer.OrdinalIgnoreCase))
            {
                fontNames.Insert(0, selectedFont);
            }

            FontFamilyCombo.ItemsSource = fontNames;

            string? match = fontNames.FirstOrDefault(
                n => string.Equals(n, selectedFont, StringComparison.OrdinalIgnoreCase));
            FontFamilyCombo.SelectedItem = match ?? fontNames.FirstOrDefault();
        }

        private void LoadValues(AppConfig config)
        {
            ServerUrlBox.Text = config.ServerUrl;
            TopicBox.Text = config.Topic;

            _syncingToken = true;
            TokenPasswordBox.Password = config.AccessToken;
            TokenTextBox.Text = config.AccessToken;
            _syncingToken = false;

            NotificationsEnabledCheck.IsChecked = config.NotificationsEnabled;
            NotificationTitleBox.Text = config.NotificationTitle;
            WidgetTitleBox.Text = config.WidgetTitle;

            SelectComboByTag(ThemeCombo, config.ThemeMode);
            UseCustomColorsCheck.IsChecked = config.UseCustomColors;

            _lastValidBgHex = AppConfig.NormalizeHexColor(config.BackgroundColorHex, AppConfig.DefaultBackgroundHex);
            _lastValidTextHex = AppConfig.NormalizeHexColor(config.TextColorHex, AppConfig.DefaultTextHex);
            _lastValidBorderHex = AppConfig.NormalizeHexColor(config.BorderColorHex, AppConfig.DefaultBorderHex);

            BgColorHexBox.Text = _lastValidBgHex;
            TextColorHexBox.Text = _lastValidTextHex;
            BorderColorHexBox.Text = _lastValidBorderHex;

            OpacitySlider.Value = config.CardOpacity;
            CornerRadiusSlider.Value = config.CornerRadius;
            ShowBorderCheck.IsChecked = config.ShowBorder;
            ShowDropShadowCheck.IsChecked = config.ShowDropShadow;

            FontSizeSlider.Value = config.FontSize;
            SelectComboByTag(FontWeightCombo, config.FontWeight);
            SelectComboByTag(TextAlignmentCombo, config.TextAlignment);
            ItalicCheck.IsChecked = config.IsItalic;

            WidthSlider.Value = config.WindowWidth;
            PaddingSlider.Value = config.CardPadding;

            ShowConnectionDotCheck.IsChecked = config.ShowConnectionDot;
            ShowTitleCheck.IsChecked = config.ShowTitle;
            ShowLockIndicatorCheck.IsChecked = config.ShowLockIndicator;
            ShowTimestampCheck.IsChecked = config.ShowTimestamp;
            SelectComboByTag(TimestampFormatCombo, config.TimestampFormat);

            ShowDesktopWidgetCheck.IsChecked = config.ShowDesktopWidget;
            LockPositionCheck.IsChecked = config.IsLocked;

            bool isDotnetHost = _startupService.IsRunningUnderDotnetHost();
            StartWithWindowsCheck.IsChecked = _startupService.IsEnabled();
            if (isDotnetHost)
            {
                StartupNoteText.Visibility = Visibility.Visible;
            }
        }

        private static void SelectComboByTag(ComboBox combo, string value)
        {
            foreach (object item in combo.Items)
            {
                if (item is ComboBoxItem cbi && string.Equals(cbi.Tag?.ToString(), value, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = cbi;
                    return;
                }
            }

            combo.SelectedIndex = 0;
        }

        private static string GetSelectedTag(ComboBox combo, string fallback)
        {
            return (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;
        }

        private string GetCurrentToken()
        {
            return ShowTokenCheck.IsChecked == true ? TokenTextBox.Text : TokenPasswordBox.Password;
        }

        private void OnShowTokenChanged(object sender, RoutedEventArgs e)
        {
            bool show = ShowTokenCheck.IsChecked == true;
            _syncingToken = true;
            if (show)
            {
                TokenTextBox.Text = TokenPasswordBox.Password;
                TokenPasswordBox.Visibility = Visibility.Collapsed;
                TokenTextBox.Visibility = Visibility.Visible;
            }
            else
            {
                TokenPasswordBox.Password = TokenTextBox.Text;
                TokenTextBox.Visibility = Visibility.Collapsed;
                TokenPasswordBox.Visibility = Visibility.Visible;
            }

            _syncingToken = false;
        }

        private void OnTokenPasswordChanged(object sender, RoutedEventArgs e)
        {
            if (_syncingToken)
            {
                return;
            }

            _syncingToken = true;
            TokenTextBox.Text = TokenPasswordBox.Password;
            _syncingToken = false;
            UpdateHttpWarning();
        }

        private void OnTokenTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_syncingToken)
            {
                return;
            }

            _syncingToken = true;
            TokenPasswordBox.Password = TokenTextBox.Text;
            _syncingToken = false;
            UpdateHttpWarning();
        }

        private void OnConnectionFieldChanged(object sender, TextChangedEventArgs e)
        {
            if (!_updatingUi)
            {
                UpdateHttpWarning();
            }
        }

        private void UpdateHttpWarning()
        {
            string url = ServerUrlBox.Text.Trim();
            string token = GetCurrentToken().Trim();

            bool showWarning = !string.IsNullOrEmpty(token)
                && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                && uri.Scheme == Uri.UriSchemeHttp
                && !uri.IsLoopback;

            HttpWarningText.Visibility = showWarning ? Visibility.Visible : Visibility.Collapsed;
        }

        // GPUI theme presets
        private void OnPresetOneDarkClick(object sender, RoutedEventArgs e) =>
            ApplyPreset("Dark", useCustom: false, "#282C33", "#DCE0E5", "#3B404A", 0.94);

        private void OnPresetOneLightClick(object sender, RoutedEventArgs e) =>
            ApplyPreset("Light", useCustom: false, "#FAFAFA", "#24292F", "#DCDFE4", 0.94);

        private void OnPresetGruvboxDarkClick(object sender, RoutedEventArgs e) =>
            ApplyPreset("Dark", useCustom: true, "#282828", "#EBDBB2", "#504945", 0.94);

        private void OnPresetRosePineClick(object sender, RoutedEventArgs e) =>
            ApplyPreset("Dark", useCustom: true, "#191724", "#E0DEF4", "#403D52", 0.94);

        private void OnPresetTokyoNightClick(object sender, RoutedEventArgs e) =>
            ApplyPreset("Dark", useCustom: true, "#1A1B26", "#C0CAF5", "#3B4261", 0.94);

        private void OnPresetCatppuccinMochaClick(object sender, RoutedEventArgs e) =>
            ApplyPreset("Dark", useCustom: true, "#1E1E2E", "#CDD6F4", "#45475A", 0.94);

        private void OnPresetResetAutoClick(object sender, RoutedEventArgs e) =>
            ApplyPreset("Auto", useCustom: false, "#282C33", "#DCE0E5", "#3B404A", 0.94);

        private void ApplyPreset(string themeMode, bool useCustom, string bgHex, string textHex, string borderHex, double opacity)
        {
            _updatingUi = true;
            SelectComboByTag(ThemeCombo, themeMode);
            UseCustomColorsCheck.IsChecked = useCustom;
            _lastValidBgHex = bgHex;
            _lastValidTextHex = textHex;
            _lastValidBorderHex = borderHex;
            BgColorHexBox.Text = bgHex;
            TextColorHexBox.Text = textHex;
            BorderColorHexBox.Text = borderHex;
            OpacitySlider.Value = opacity;
            _updatingUi = false;

            UpdateColorSwatches();
            UpdatePreview();
        }

        private void OnThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingUi)
            {
                return;
            }

            _updatingUi = true;
            UseCustomColorsCheck.IsChecked = false;
            _updatingUi = false;
            UpdatePreview();
        }

        private void OnCustomColorsToggleChanged(object sender, RoutedEventArgs e)
        {
            if (!_updatingUi)
            {
                UpdatePreview();
            }
        }

        private void OnPickBgColorClick(object sender, RoutedEventArgs e) =>
            PickColorIntoBox(BgColorHexBox, ref _lastValidBgHex);

        private void OnPickTextColorClick(object sender, RoutedEventArgs e) =>
            PickColorIntoBox(TextColorHexBox, ref _lastValidTextHex);

        private void OnPickBorderColorClick(object sender, RoutedEventArgs e) =>
            PickColorIntoBox(BorderColorHexBox, ref _lastValidBorderHex);

        private void PickColorIntoBox(TextBox targetBox, ref string lastValidHex)
        {
            if (!AppConfig.TryParseHexColor(lastValidHex, out byte r, out byte g, out byte b))
            {
                (r, g, b) = (40, 44, 51);
            }

            using var dlg = new Forms.ColorDialog
            {
                FullOpen = true,
                Color = Drawing.Color.FromArgb(r, g, b),
            };

            var owner = new Win32WindowOwner(new WindowInteropHelper(this).Handle);
            if (dlg.ShowDialog(owner) == Forms.DialogResult.OK)
            {
                string hex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                lastValidHex = hex;

                _updatingUi = true;
                targetBox.Text = hex;
                UseCustomColorsCheck.IsChecked = true;
                _updatingUi = false;

                UpdateColorSwatches();
                UpdatePreview();
            }
        }

        private void OnColorHexTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_updatingUi)
            {
                return;
            }

            _updatingUi = true;
            UseCustomColorsCheck.IsChecked = true;
            _updatingUi = false;

            UpdateColorSwatches();
            UpdatePreview();
        }

        private void UpdateColorSwatches()
        {
            UpdateSingleSwatch(BgColorHexBox, BgColorSwatch, ref _lastValidBgHex);
            UpdateSingleSwatch(TextColorHexBox, TextColorSwatch, ref _lastValidTextHex);
            UpdateSingleSwatch(BorderColorHexBox, BorderColorSwatch, ref _lastValidBorderHex);
        }

        private void UpdateSingleSwatch(TextBox box, Button swatch, ref string lastValidHex)
        {
            if (AppConfig.TryParseHexColor(box.Text, out byte r, out byte g, out byte b))
            {
                lastValidHex = $"#{r:X2}{g:X2}{b:X2}";
                box.ClearValue(BorderBrushProperty);
                swatch.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
            }
            else
            {
                box.BorderBrush = (Brush)FindResource("StatusErrorBrush");
                if (AppConfig.TryParseHexColor(lastValidHex, out byte fr, out byte fg, out byte fb))
                {
                    swatch.Background = new SolidColorBrush(Color.FromRgb(fr, fg, fb));
                }
            }
        }

        private void OnMessageOnlyClick(object sender, RoutedEventArgs e)
        {
            _updatingUi = true;
            ShowConnectionDotCheck.IsChecked = false;
            ShowTitleCheck.IsChecked = false;
            ShowLockIndicatorCheck.IsChecked = false;
            ShowTimestampCheck.IsChecked = false;
            _updatingUi = false;
            UpdatePreview();
        }

        private void OnShowAllHeaderClick(object sender, RoutedEventArgs e)
        {
            _updatingUi = true;
            ShowConnectionDotCheck.IsChecked = true;
            ShowTitleCheck.IsChecked = true;
            ShowLockIndicatorCheck.IsChecked = true;
            ShowTimestampCheck.IsChecked = true;
            _updatingUi = false;
            UpdatePreview();
        }

        private void OnPreviewSettingChanged(object sender, TextChangedEventArgs e)
        {
            if (!_updatingUi)
            {
                UpdatePreview();
            }
        }

        private void OnPreviewSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_updatingUi)
            {
                UpdatePreview();
            }
        }

        private void OnPreviewSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_updatingUi)
            {
                UpdatePreview();
            }
        }

        private void OnPreviewCheckChanged(object sender, RoutedEventArgs e)
        {
            if (!_updatingUi)
            {
                UpdatePreview();
            }
        }

        private void UpdatePreview()
        {
            double fontSize = Math.Round(FontSizeSlider.Value);
            double opacity = Math.Clamp(OpacitySlider.Value, 0.30, 1.00);
            double cornerRadius = Math.Round(CornerRadiusSlider.Value);
            double width = Math.Round(WidthSlider.Value);
            double padding = Math.Round(PaddingSlider.Value);

            FontSizeValueText.Text = $"{fontSize:0} pt";
            OpacityValueText.Text = $"{Math.Round(opacity * 100):0}%";
            CornerRadiusValueText.Text = $"{cornerRadius:0} px";
            WidthValueText.Text = $"{width:0} px";
            PaddingValueText.Text = $"{padding:0} px";

            // Constrain preview width inside container while reflecting narrower settings.
            PreviewCard.Width = Math.Min(width, 440);
            PreviewCard.CornerRadius = new CornerRadius(cornerRadius);
            PreviewCard.BorderThickness = new Thickness(ShowBorderCheck.IsChecked == true ? 1 : 0);
            PreviewCard.Effect = ShowDropShadowCheck.IsChecked == true ? _previewCardShadow : null;

            bool showDot = ShowConnectionDotCheck.IsChecked == true;
            bool showTitle = ShowTitleCheck.IsChecked == true;
            bool showLock = ShowLockIndicatorCheck.IsChecked == true;
            bool showTime = ShowTimestampCheck.IsChecked == true;

            PreviewStatusDot.Visibility = showDot ? Visibility.Visible : Visibility.Collapsed;
            PreviewTitleText.Visibility = showTitle ? Visibility.Visible : Visibility.Collapsed;
            PreviewLockBadge.Visibility = showLock ? Visibility.Visible : Visibility.Collapsed;
            PreviewTimeText.Visibility = showTime ? Visibility.Visible : Visibility.Collapsed;

            bool headerVisible = showDot || showTitle || showLock || showTime;
            PreviewHeaderGrid.Visibility = headerVisible ? Visibility.Visible : Visibility.Collapsed;
            PreviewHeaderDivider.Visibility = headerVisible ? Visibility.Visible : Visibility.Collapsed;
            PreviewCard.Padding = headerVisible
                ? new Thickness(padding, Math.Round(padding * 0.85), padding, padding)
                : new Thickness(padding);

            PreviewTitleText.Text = string.IsNullOrWhiteSpace(WidgetTitleBox.Text) ? "Wiwi" : WidgetTitleBox.Text.Trim();

            long previewUnixTime = _originalConfig.LastMessageUnixTime.HasValue && _originalConfig.LastMessageUnixTime.Value > 0
                ? _originalConfig.LastMessageUnixTime.Value
                : _previewFallbackUnixTime;
            string timestampMode = GetSelectedTag(TimestampFormatCombo, AppConfig.DefaultTimestampFormat);
            PreviewTimeText.Text = TimestampFormatter.FormatDisplay(previewUnixTime, timestampMode);
            PreviewTimeText.ToolTip = TimestampFormatter.FormatExactTooltip(previewUnixTime);

            string fontName = FontFamilyCombo.SelectedItem as string ?? "Segoe UI Variable";
            try
            {
                PreviewMessageText.FontFamily = new FontFamily(fontName);
            }
            catch
            {
                PreviewMessageText.FontFamily = new FontFamily("Segoe UI");
            }

            PreviewMessageText.FontSize = fontSize;
            PreviewMessageText.FontWeight = GetSelectedTag(FontWeightCombo, "Normal") switch
            {
                "Medium" => FontWeights.Medium,
                "SemiBold" => FontWeights.SemiBold,
                "Bold" => FontWeights.Bold,
                _ => FontWeights.Normal,
            };
            PreviewMessageText.FontStyle = ItalicCheck.IsChecked == true ? FontStyles.Italic : FontStyles.Normal;
            PreviewMessageText.TextAlignment = GetSelectedTag(TextAlignmentCombo, "Left") switch
            {
                "Center" => TextAlignment.Center,
                "Right" => TextAlignment.Right,
                _ => TextAlignment.Left,
            };

            byte alpha = (byte)Math.Round(opacity * 255);
            ApplySettingsTheme(force: false);

            if (UseCustomColorsCheck.IsChecked == true)
            {
                AppConfig.TryParseHexColor(_lastValidBgHex, out byte bgR, out byte bgG, out byte bgB);
                AppConfig.TryParseHexColor(_lastValidTextHex, out byte txtR, out byte txtG, out byte txtB);
                AppConfig.TryParseHexColor(_lastValidBorderHex, out byte bdrR, out byte bdrG, out byte bdrB);

                PreviewCard.Background = new SolidColorBrush(Color.FromArgb(alpha, bgR, bgG, bgB));
                PreviewCard.BorderBrush = new SolidColorBrush(Color.FromArgb(140, bdrR, bdrG, bdrB));
                PreviewHeaderDivider.Background = new SolidColorBrush(Color.FromArgb(110, bdrR, bdrG, bdrB));
                PreviewTitleText.Foreground = new SolidColorBrush(Color.FromArgb(200, txtR, txtG, txtB));
                PreviewLockBadge.Foreground = new SolidColorBrush(Color.FromArgb(180, txtR, txtG, txtB));
                PreviewTimeText.Foreground = new SolidColorBrush(Color.FromArgb(165, txtR, txtG, txtB));
                PreviewMessageText.Foreground = new SolidColorBrush(Color.FromRgb(txtR, txtG, txtB));
                return;
            }

            string theme = GetSelectedTag(ThemeCombo, "Auto");
            bool useLight = theme switch
            {
                "Light" => true,
                "Dark" => false,
                _ => DesktopPinning.IsSystemLightTheme(),
            };

            if (useLight)
            {
                PreviewCard.Background = new SolidColorBrush(Color.FromArgb(alpha, 250, 250, 250));
                PreviewCard.BorderBrush = new SolidColorBrush(Color.FromRgb(220, 223, 228));
                PreviewHeaderDivider.Background = new SolidColorBrush(Color.FromRgb(229, 231, 235));
                PreviewTitleText.Foreground = new SolidColorBrush(Color.FromRgb(87, 96, 106));
                PreviewLockBadge.Foreground = new SolidColorBrush(Color.FromRgb(110, 119, 129));
                PreviewTimeText.Foreground = new SolidColorBrush(Color.FromRgb(110, 119, 129));
                PreviewMessageText.Foreground = new SolidColorBrush(Color.FromRgb(36, 41, 47));
            }
            else
            {
                PreviewCard.Background = new SolidColorBrush(Color.FromArgb(alpha, 40, 44, 51));
                PreviewCard.BorderBrush = new SolidColorBrush(Color.FromRgb(59, 64, 74));
                PreviewHeaderDivider.Background = new SolidColorBrush(Color.FromRgb(50, 55, 65));
                PreviewTitleText.Foreground = new SolidColorBrush(Color.FromRgb(169, 177, 188));
                PreviewLockBadge.Foreground = new SolidColorBrush(Color.FromRgb(110, 118, 129));
                PreviewTimeText.Foreground = new SolidColorBrush(Color.FromRgb(110, 118, 129));
                PreviewMessageText.Foreground = new SolidColorBrush(Color.FromRgb(220, 224, 229));
            }
        }

        private static double GetLuminance(Color c) => (0.299 * c.R) + (0.587 * c.G) + (0.114 * c.B);

        private static Color Blend(Color a, Color b, double t)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            byte r = (byte)Math.Round(a.R + ((b.R - a.R) * t));
            byte g = (byte)Math.Round(a.G + ((b.G - a.G) * t));
            byte bl = (byte)Math.Round(a.B + ((b.B - a.B) * t));
            return Color.FromRgb(r, g, bl);
        }

        private void ApplySettingsTheme(bool force)
        {
            bool useCustom = UseCustomColorsCheck.IsChecked == true;
            string theme = GetSelectedTag(ThemeCombo, "Auto");
            string themeKey = useCustom
                ? $"custom:{_lastValidBgHex}:{_lastValidTextHex}:{_lastValidBorderHex}"
                : $"preset:{theme}:{DesktopPinning.IsSystemLightTheme()}";

            if (!force && string.Equals(_lastThemeKey, themeKey, StringComparison.Ordinal))
            {
                return;
            }

            _lastThemeKey = themeKey;

            if (useCustom)
            {
                AppConfig.TryParseHexColor(_lastValidBgHex, out byte bgR, out byte bgG, out byte bgB);
                AppConfig.TryParseHexColor(_lastValidTextHex, out byte txtR, out byte txtG, out byte txtB);
                AppConfig.TryParseHexColor(_lastValidBorderHex, out byte bdrR, out byte bdrG, out byte bdrB);

                Color bg = Color.FromRgb(bgR, bgG, bgB);
                Color txt = Color.FromRgb(txtR, txtG, txtB);
                Color accent = Color.FromRgb(bdrR, bdrG, bdrB);
                bool dark = GetLuminance(bg) < 140.0;

                Color winBg = bg;
                Color surfaceBg = dark ? Blend(bg, Colors.White, 0.04) : Blend(bg, Colors.White, 0.55);
                Color elevatedBg = dark ? Blend(bg, Colors.White, 0.09) : Blend(bg, Colors.White, 0.85);
                Color hoverBg = dark ? Blend(bg, Colors.White, 0.14) : Blend(bg, Colors.Black, 0.06);
                Color activeNavBg = dark ? Blend(bg, Colors.White, 0.11) : Blend(bg, Colors.Black, 0.09);
                Color borderStroke = Blend(bg, accent, 0.45);
                Color divider = Blend(bg, accent, 0.25);
                Color secondaryTxt = Blend(txt, bg, 0.20);
                Color mutedTxt = Blend(txt, bg, 0.42);

                Color accentBg = Blend(accent, bg, dark ? 0.15 : 0.08);
                Color accentTxt = GetLuminance(accentBg) >= 145.0
                    ? Color.FromRgb(27, 30, 36)
                    : Color.FromRgb(255, 255, 255);

                Color statusSuccess = dark ? Color.FromRgb(115, 201, 145) : Color.FromRgb(26, 127, 55);
                Color statusWarn = dark ? Color.FromRgb(229, 192, 123) : Color.FromRgb(154, 103, 0);
                Color statusError = dark ? Color.FromRgb(224, 108, 117) : Color.FromRgb(207, 34, 46);

                DesktopPinning.SetTitleBarTheme(this, dark, winBg, txt);
                SetPaletteBrushes(
                    winBg, surfaceBg, elevatedBg, hoverBg, activeNavBg,
                    borderStroke, divider, txt, secondaryTxt, mutedTxt,
                    accentBg, accentTxt, statusSuccess, statusWarn, statusError);
                return;
            }

            bool useDark = theme switch
            {
                "Dark" => true,
                "Light" => false,
                _ => !DesktopPinning.IsSystemLightTheme(),
            };

            if (useDark)
            {
                DesktopPinning.SetTitleBarTheme(this, true, Color.FromRgb(34, 37, 43), Color.FromRgb(220, 224, 229));
                SetPaletteBrushes(
                    winBg: Color.FromRgb(34, 37, 43),
                    surfaceBg: Color.FromRgb(40, 44, 51),
                    elevatedBg: Color.FromRgb(46, 51, 60),
                    hoverBg: Color.FromRgb(53, 59, 69),
                    activeNavBg: Color.FromRgb(49, 55, 66),
                    borderStroke: Color.FromRgb(59, 64, 74),
                    divider: Color.FromRgb(50, 55, 65),
                    primaryTxt: Color.FromRgb(220, 224, 229),
                    secondaryTxt: Color.FromRgb(169, 177, 188),
                    mutedTxt: Color.FromRgb(110, 118, 129),
                    accentBg: Color.FromRgb(116, 173, 232),
                    accentTxt: Color.FromRgb(27, 30, 36),
                    statusSuccess: Color.FromRgb(115, 201, 145),
                    statusWarn: Color.FromRgb(229, 192, 123),
                    statusError: Color.FromRgb(224, 108, 117));
            }
            else
            {
                DesktopPinning.SetTitleBarTheme(this, false, Color.FromRgb(239, 239, 241), Color.FromRgb(36, 41, 47));
                SetPaletteBrushes(
                    winBg: Color.FromRgb(239, 239, 241),
                    surfaceBg: Color.FromRgb(250, 250, 250),
                    elevatedBg: Color.FromRgb(255, 255, 255),
                    hoverBg: Color.FromRgb(230, 231, 235),
                    activeNavBg: Color.FromRgb(226, 229, 236),
                    borderStroke: Color.FromRgb(220, 223, 228),
                    divider: Color.FromRgb(229, 231, 235),
                    primaryTxt: Color.FromRgb(36, 41, 47),
                    secondaryTxt: Color.FromRgb(87, 96, 106),
                    mutedTxt: Color.FromRgb(110, 119, 129),
                    accentBg: Color.FromRgb(56, 117, 215),
                    accentTxt: Color.FromRgb(255, 255, 255),
                    statusSuccess: Color.FromRgb(26, 127, 55),
                    statusWarn: Color.FromRgb(154, 103, 0),
                    statusError: Color.FromRgb(207, 34, 46));
            }
        }

        private void SetPaletteBrushes(
            Color winBg,
            Color surfaceBg,
            Color elevatedBg,
            Color hoverBg,
            Color activeNavBg,
            Color borderStroke,
            Color divider,
            Color primaryTxt,
            Color secondaryTxt,
            Color mutedTxt,
            Color accentBg,
            Color accentTxt,
            Color statusSuccess,
            Color statusWarn,
            Color statusError)
        {
            Resources["WinBgBrush"] = new SolidColorBrush(winBg);
            Resources["SurfaceBgBrush"] = new SolidColorBrush(surfaceBg);
            Resources["ElevatedBgBrush"] = new SolidColorBrush(elevatedBg);
            Resources["HoverBgBrush"] = new SolidColorBrush(hoverBg);
            Resources["ActiveNavBgBrush"] = new SolidColorBrush(activeNavBg);
            Resources["BorderStrokeBrush"] = new SolidColorBrush(borderStroke);
            Resources["DividerBrush"] = new SolidColorBrush(divider);
            Resources["PrimaryTextBrush"] = new SolidColorBrush(primaryTxt);
            Resources["SecondaryTextBrush"] = new SolidColorBrush(secondaryTxt);
            Resources["MutedTextBrush"] = new SolidColorBrush(mutedTxt);
            Resources["AccentBgBrush"] = new SolidColorBrush(accentBg);
            Resources["AccentTextBrush"] = new SolidColorBrush(accentTxt);
            Resources["StatusSuccessBrush"] = new SolidColorBrush(statusSuccess);
            Resources["StatusWarnBrush"] = new SolidColorBrush(statusWarn);
            Resources["StatusErrorBrush"] = new SolidColorBrush(statusError);

            Resources[SystemColors.WindowBrushKey] = new SolidColorBrush(elevatedBg);
            Resources[SystemColors.WindowTextBrushKey] = new SolidColorBrush(primaryTxt);
            Resources[SystemColors.ControlBrushKey] = new SolidColorBrush(elevatedBg);
            Resources[SystemColors.ControlTextBrushKey] = new SolidColorBrush(primaryTxt);
        }

        private async void OnTestConnectionClick(object sender, RoutedEventArgs e)
        {
            _testCts?.Cancel();
            _testCts?.Dispose();
            _testCts = new CancellationTokenSource();

            TestConnectionButton.IsEnabled = false;
            TestStatusText.Foreground = (Brush)FindResource("MutedTextBrush");
            TestStatusText.Text = "Testing connection...";

            try
            {
                ConnectionTestResult result = await _streamService.TestConnectionAsync(
                    ServerUrlBox.Text,
                    TopicBox.Text,
                    GetCurrentToken(),
                    _testCts.Token);

                TestStatusText.Foreground = (Brush)FindResource(
                    result.Success ? "StatusSuccessBrush" : "StatusErrorBrush");
                TestStatusText.Text = result.Summary;
            }
            catch (OperationCanceledException)
            {
                // Window closed or superseded.
            }
            finally
            {
                TestConnectionButton.IsEnabled = true;
            }
        }

        private void OnSendTestNotificationClick(object sender, RoutedEventArgs e)
        {
            string title = string.IsNullOrWhiteSpace(NotificationTitleBox.Text)
                ? "Wiwi notified you!"
                : NotificationTitleBox.Text.Trim();

            _sendTestNotification?.Invoke(title, "Notifications are working!");
            TestNotificationStatusText.Text = "Test notification sent!";
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            string serverUrl = ServerUrlBox.Text.Trim().TrimEnd('/');
            if (!string.IsNullOrWhiteSpace(serverUrl)
                && (!Uri.TryCreate(serverUrl, UriKind.Absolute, out Uri? uri)
                    || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)))
            {
                MessageBox.Show(
                    this,
                    "Server URL must start with https:// or http://.",
                    "Invalid Server URL",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (UseCustomColorsCheck.IsChecked == true)
            {
                if (!AppConfig.TryParseHexColor(BgColorHexBox.Text, out _, out _, out _)
                    || !AppConfig.TryParseHexColor(TextColorHexBox.Text, out _, out _, out _)
                    || !AppConfig.TryParseHexColor(BorderColorHexBox.Text, out _, out _, out _))
                {
                    MessageBox.Show(
                        this,
                        "Please enter valid 6-digit hex colors (e.g. #282C33) for Background, Text, and Border colors.",
                        "Invalid Hex Color",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }
            }

            AppConfig updated = _originalConfig.Clone();
            updated.ServerUrl = string.IsNullOrWhiteSpace(serverUrl) ? AppConfig.DefaultServerUrl : serverUrl;
            updated.Topic = TopicBox.Text.Trim();
            updated.AccessToken = GetCurrentToken().Trim();
            updated.NotificationsEnabled = NotificationsEnabledCheck.IsChecked == true;
            updated.NotificationTitle = NotificationTitleBox.Text.Trim();
            updated.WidgetTitle = WidgetTitleBox.Text.Trim();

            updated.ShowConnectionDot = ShowConnectionDotCheck.IsChecked == true;
            updated.ShowTitle = ShowTitleCheck.IsChecked == true;
            updated.ShowLockIndicator = ShowLockIndicatorCheck.IsChecked == true;
            updated.ShowTimestamp = ShowTimestampCheck.IsChecked == true;
            updated.TimestampFormat = GetSelectedTag(TimestampFormatCombo, AppConfig.DefaultTimestampFormat);

            updated.ThemeMode = GetSelectedTag(ThemeCombo, "Auto");
            updated.UseCustomColors = UseCustomColorsCheck.IsChecked == true;
            updated.BackgroundColorHex = _lastValidBgHex;
            updated.TextColorHex = _lastValidTextHex;
            updated.BorderColorHex = _lastValidBorderHex;

            updated.CardOpacity = Math.Round(OpacitySlider.Value, 2);
            updated.CornerRadius = Math.Round(CornerRadiusSlider.Value);
            updated.CardPadding = Math.Round(PaddingSlider.Value);
            updated.ShowBorder = ShowBorderCheck.IsChecked == true;
            updated.ShowDropShadow = ShowDropShadowCheck.IsChecked == true;

            updated.FontFamily = FontFamilyCombo.SelectedItem as string ?? "Segoe UI Variable";
            updated.FontSize = Math.Round(FontSizeSlider.Value);
            updated.FontWeight = GetSelectedTag(FontWeightCombo, "Normal");
            updated.IsItalic = ItalicCheck.IsChecked == true;
            updated.TextAlignment = GetSelectedTag(TextAlignmentCombo, "Left");

            updated.WindowWidth = Math.Round(WidthSlider.Value);
            updated.ShowDesktopWidget = ShowDesktopWidgetCheck.IsChecked == true;
            updated.IsLocked = LockPositionCheck.IsChecked == true;
            updated.Normalize();

            bool connectionChanged =
                !string.Equals(_originalConfig.ServerUrl, updated.ServerUrl, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(_originalConfig.Topic, updated.Topic, StringComparison.Ordinal);

            KeepHistoryOnConnectionChange = false;
            if (connectionChanged && _historyService.GetSnapshot().Count > 0)
            {
                MessageBoxResult choice = MessageBox.Show(
                    this,
                    "You changed the ntfy Server URL or Topic.\n\nKeep your existing local message history?\n\n• Yes — Keep existing history and merge new messages\n• No — Clear local history for the new topic\n• Cancel — Go back without saving",
                    "Keep Message History?",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Warning);

                if (choice == MessageBoxResult.Cancel)
                {
                    return;
                }

                KeepHistoryOnConnectionChange = choice == MessageBoxResult.Yes;
            }

            UpdatedConfig = updated;
            DesiredStartWithWindows = StartWithWindowsCheck.IsChecked == true;
            DialogResult = true;
            Close();
        }

        private void OnTimestampFormatSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingUi)
            {
                return;
            }

            UpdatePreview();
            RefreshHistoryList();
        }

        private void OnHistoryServiceChanged()
        {
            Dispatcher.InvokeAsync(() => RefreshHistoryList());
        }

        private void OnHistoryTimeTimerTick(object? sender, EventArgs e)
        {
            if (_activeNavPage == NavPage.History)
            {
                RefreshHistoryList();
            }
        }

        private void OnHistorySearchTextChanged(object sender, TextChangedEventArgs e)
        {
            HistorySearchPlaceholder.Visibility = string.IsNullOrEmpty(HistorySearchBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;

            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Start();
        }

        private void OnSearchDebounceTick(object? sender, EventArgs e)
        {
            _searchDebounceTimer.Stop();
            RefreshHistoryList();
        }

        private void OnHistorySearchPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _searchDebounceTimer.Stop();
                RefreshHistoryList();
            }
            else if (e.Key == Key.Escape && !string.IsNullOrEmpty(HistorySearchBox.Text))
            {
                e.Handled = true;
                HistorySearchBox.Clear();
            }
        }

        private void RefreshHistoryList(string? statusOverride = null)
        {
            IReadOnlyList<HistoryEntry> all = _historyService.GetSnapshot();
            string query = HistorySearchBox.Text.Trim();
            string timestampMode = GetSelectedTag(TimestampFormatCombo, AppConfig.DefaultTimestampFormat);

            List<HistoryEntry> filtered = string.IsNullOrEmpty(query)
                ? all.ToList()
                : all.Where(entry =>
                    entry.Message.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(entry.Title) && entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase)))
                  .ToList();

            _displayedHistoryEntries = filtered;

            DateTimeOffset now = DateTimeOffset.Now;
            var viewItems = filtered.Select(entry => new HistoryItemViewModel(
                entry,
                TimestampFormatter.FormatDisplay(entry.SentUnixTime, timestampMode, now),
                TimestampFormatter.FormatExactTooltip(entry.SentUnixTime))).ToList();

            HistoryListBox.ItemsSource = viewItems;

            bool hasTopic = !string.IsNullOrWhiteSpace(_originalConfig.Topic);
            RefreshHistoryButton.IsEnabled = hasTopic && _historyRefreshCts is null;
            ExportHistoryButton.IsEnabled = filtered.Count > 0;
            ClearHistoryButton.IsEnabled = all.Count > 0;

            if (filtered.Count == 0)
            {
                HistoryEmptyText.Text = !hasTopic
                    ? "No ntfy topic configured yet. Set up your topic in the Connection tab first."
                    : !string.IsNullOrEmpty(query)
                        ? $"No messages match \"{query}\"."
                        : "No messages in local history yet.";
                HistoryEmptyText.Visibility = Visibility.Visible;
            }
            else
            {
                HistoryEmptyText.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrEmpty(statusOverride))
            {
                HistoryStatusText.Text = statusOverride;
            }
            else if (!string.IsNullOrEmpty(query))
            {
                HistoryStatusText.Text = $"Showing {filtered.Count} of {all.Count} message(s)";
            }
            else
            {
                HistoryStatusText.Text = $"{all.Count} saved message(s)";
            }
        }

        private async void OnCopyHistoryItemClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.DataContext is not HistoryItemViewModel item)
            {
                return;
            }

            try
            {
                Clipboard.SetText(item.Message);
            }
            catch
            {
                return;
            }

            string copiedId = item.Entry.Id;
            btn.Content = "\uE73E"; // Checkmark glyph
            btn.ToolTip = "Copied!";
            await Task.Delay(1200);

            if (btn.DataContext is HistoryItemViewModel current && string.Equals(current.Entry.Id, copiedId, StringComparison.Ordinal))
            {
                btn.Content = "\uE8C8"; // Copy papers glyph
                btn.ToolTip = "Copy message";
            }
        }

        private async void OnDeleteHistoryItemClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.DataContext is not HistoryItemViewModel item)
            {
                return;
            }

            await _historyService.DeleteEntryAsync(item.Entry.Id);
        }

        private async void OnRefreshHistoryClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_originalConfig.Topic))
            {
                HistoryStatusText.Text = "Configure and save an ntfy topic first.";
                return;
            }

            _historyRefreshCts?.Cancel();
            _historyRefreshCts?.Dispose();
            var cts = new CancellationTokenSource();
            _historyRefreshCts = cts;

            RefreshHistoryButton.IsEnabled = false;
            HistoryStatusText.Text = "Syncing history from ntfy...";

            try
            {
                HistoryFetchResult result = await _streamService.FetchHistoryAsync(
                    _originalConfig.ServerUrl,
                    _originalConfig.Topic,
                    _originalConfig.AccessToken,
                    cts.Token);

                if (cts.IsCancellationRequested)
                {
                    return;
                }

                if (result.Success)
                {
                    int added = _historyService.MergeBatch(_originalConfig.ServerUrl, _originalConfig.Topic, result.Messages);
                    string summary = added > 0
                        ? $"Synced {added} new message(s) from server."
                        : "Up to date with server.";
                    RefreshHistoryList(summary);
                }
                else
                {
                    HistoryStatusText.Text = result.Summary;
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                if (ReferenceEquals(_historyRefreshCts, cts))
                {
                    _historyRefreshCts = null;
                }

                cts.Dispose();
                RefreshHistoryButton.IsEnabled = !string.IsNullOrWhiteSpace(_originalConfig.Topic);
            }
        }

        private async void OnExportHistoryClick(object sender, RoutedEventArgs e)
        {
            if (_displayedHistoryEntries.Count == 0)
            {
                return;
            }

            var dialog = new SaveFileDialog
            {
                Title = "Export Message History",
                FileName = "wiwimessage-history",
                DefaultExt = ".json",
                Filter = "JSON file (*.json)|*.json|CSV spreadsheet (*.csv)|*.csv|Plain text (*.txt)|*.txt",
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            try
            {
                IReadOnlyList<HistoryEntry> toExport = _displayedHistoryEntries.ToArray();
                await HistoryService.ExportAsync(dialog.FileName, toExport);
                HistoryStatusText.Text = $"Exported {toExport.Count} message(s) to {System.IO.Path.GetFileName(dialog.FileName)}.";
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    $"Could not export history: {ex.Message}",
                    "Export Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async void OnClearHistoryClick(object sender, RoutedEventArgs e)
        {
            MessageBoxResult confirm = MessageBox.Show(
                this,
                "Clear all saved local message history for this topic?\n\nThis takes effect immediately (even if you click Cancel) and prevents previously cleared messages from reappearing on refresh.",
                "Clear Local History",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            await _historyService.ClearAsync(_originalConfig.ServerUrl, _originalConfig.Topic);
            RefreshHistoryList("Local history cleared.");
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _historyService.HistoryChanged -= OnHistoryServiceChanged;
            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Tick -= OnSearchDebounceTick;
            _historyTimeTimer.Stop();
            _historyTimeTimer.Tick -= OnHistoryTimeTimerTick;

            _testCts?.Cancel();
            _testCts?.Dispose();
            _testCts = null;

            _historyRefreshCts?.Cancel();
            _historyRefreshCts?.Dispose();
            _historyRefreshCts = null;
        }

        private sealed class HistoryItemViewModel(HistoryEntry entry, string formattedTime, string? exactTooltip)
        {
            public HistoryEntry Entry { get; } = entry;
            public string? Title => Entry.Title;
            public Visibility TitleVisibility => string.IsNullOrWhiteSpace(Entry.Title) ? Visibility.Collapsed : Visibility.Visible;
            public string Message => Entry.Message;
            public string FormattedTime { get; } = formattedTime;
            public string? ExactTooltip { get; } = exactTooltip;
        }

        private sealed class Win32WindowOwner(IntPtr handle) : Forms.IWin32Window
        {
            public IntPtr Handle { get; } = handle;
        }
    }
}
