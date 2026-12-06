using System;
using System.Globalization;
using System.Text.Json.Serialization;

namespace WiwiWidget.Models
{
    public sealed class AppConfig
    {
        public const int CurrentUiVersion = 2;
        public const string DefaultServerUrl = "https://ntfy.sh";
        public const string DefaultBackgroundHex = "#282C33";
        public const string DefaultTextHex = "#DCE0E5";
        public const string DefaultBorderHex = "#3B404A";
        public const string TimestampFormatRelative = "Relative";
        public const string TimestampFormatAbsolute = "Absolute";
        public const string DefaultTimestampFormat = TimestampFormatRelative;

        public string ServerUrl { get; set; } = DefaultServerUrl;
        public string Topic { get; set; } = string.Empty;
        public string? EncryptedAccessToken { get; set; }

        [JsonIgnore]
        public string AccessToken { get; set; } = string.Empty;

        public string WidgetTitle { get; set; } = "Wiwi";
        public string NotificationTitle { get; set; } = "Wiwi notified you!";
        public bool NotificationsEnabled { get; set; } = true;
        public bool ShowDesktopWidget { get; set; } = true;

        // Header element visibility (hide all 4 for pure message-only mode)
        public bool ShowConnectionDot { get; set; } = true;
        public bool ShowTitle { get; set; } = true;
        public bool ShowLockIndicator { get; set; } = true;
        public bool ShowTimestamp { get; set; } = true;
        public string TimestampFormat { get; set; } = DefaultTimestampFormat;

        // Theme & custom colors
        public string ThemeMode { get; set; } = "Auto"; // "Auto", "Dark", "Light"
        public bool UseCustomColors { get; set; }
        public string BackgroundColorHex { get; set; } = DefaultBackgroundHex;
        public string TextColorHex { get; set; } = DefaultTextHex;
        public string BorderColorHex { get; set; } = DefaultBorderHex;

        // UI schema version (defaults to 0 so legacy configs without UiVersion trigger migration)
        public int UiVersion { get; set; }

        // Shape, spacing & chrome
        public double CardOpacity { get; set; } = 0.94;
        public double CornerRadius { get; set; } = 6.0;
        public double CardPadding { get; set; } = 12.0;
        public bool ShowBorder { get; set; } = true;
        public bool ShowDropShadow { get; set; } = false;

        // Typography & alignment
        public string FontFamily { get; set; } = "Segoe UI Variable";
        public double FontSize { get; set; } = 14.0;
        public string FontWeight { get; set; } = "Normal"; // "Normal", "Medium", "SemiBold", "Bold"
        public bool IsItalic { get; set; }
        public string TextAlignment { get; set; } = "Left"; // "Left", "Center", "Right"

        public double? WindowLeft { get; set; }
        public double? WindowTop { get; set; }
        public double WindowWidth { get; set; } = 320.0;
        public bool IsLocked { get; set; }

        public string? LastMessageId { get; set; }
        public string? LastMessageText { get; set; }
        public string? LastMessageTitle { get; set; }
        public long? LastMessageUnixTime { get; set; }

        public void ApplyGpuiVisualDefaults()
        {
            ThemeMode = "Auto";
            UseCustomColors = false;
            BackgroundColorHex = DefaultBackgroundHex;
            TextColorHex = DefaultTextHex;
            BorderColorHex = DefaultBorderHex;
            CardOpacity = 0.94;
            CornerRadius = 6.0;
            CardPadding = 12.0;
            ShowBorder = true;
            ShowDropShadow = false;
            FontFamily = "Segoe UI Variable";
            FontSize = 14.0;
            FontWeight = "Normal";
            IsItalic = false;
            TextAlignment = "Left";
            UiVersion = CurrentUiVersion;
        }

        public void Normalize()
        {
            ServerUrl = string.IsNullOrWhiteSpace(ServerUrl)
                ? DefaultServerUrl
                : ServerUrl.Trim().TrimEnd('/');

            Topic = Topic?.Trim() ?? string.Empty;
            WidgetTitle = string.IsNullOrWhiteSpace(WidgetTitle) ? "Wiwi" : WidgetTitle.Trim();
            NotificationTitle = string.IsNullOrWhiteSpace(NotificationTitle)
                ? "Wiwi notified you!"
                : NotificationTitle.Trim();

            if (ThemeMode is not ("Auto" or "Dark" or "Light"))
            {
                ThemeMode = "Auto";
            }

            if (TimestampFormat is not (TimestampFormatRelative or TimestampFormatAbsolute))
            {
                TimestampFormat = DefaultTimestampFormat;
            }

            BackgroundColorHex = NormalizeHexColor(BackgroundColorHex, DefaultBackgroundHex);
            TextColorHex = NormalizeHexColor(TextColorHex, DefaultTextHex);
            BorderColorHex = NormalizeHexColor(BorderColorHex, DefaultBorderHex);

            CardOpacity = Math.Clamp(double.IsFinite(CardOpacity) ? CardOpacity : 0.94, 0.30, 1.00);
            CornerRadius = Math.Clamp(double.IsFinite(CornerRadius) ? CornerRadius : 6.0, 0.0, 32.0);
            CardPadding = Math.Clamp(double.IsFinite(CardPadding) ? CardPadding : 12.0, 6.0, 32.0);
            FontSize = Math.Clamp(double.IsFinite(FontSize) ? FontSize : 14.0, 10.0, 36.0);
            WindowWidth = Math.Clamp(double.IsFinite(WindowWidth) ? WindowWidth : 320.0, 220.0, 600.0);

            if (string.IsNullOrWhiteSpace(FontFamily))
            {
                FontFamily = "Segoe UI Variable";
            }

            if (FontWeight is not ("Normal" or "Medium" or "SemiBold" or "Bold"))
            {
                FontWeight = "Normal";
            }

            if (TextAlignment is not ("Left" or "Center" or "Right"))
            {
                TextAlignment = "Left";
            }

            if (WindowLeft.HasValue && !double.IsFinite(WindowLeft.Value))
            {
                WindowLeft = null;
            }

            if (WindowTop.HasValue && !double.IsFinite(WindowTop.Value))
            {
                WindowTop = null;
            }
        }

        public static bool TryParseHexColor(string? hex, out byte r, out byte g, out byte b)
        {
            r = 0;
            g = 0;
            b = 0;

            if (string.IsNullOrWhiteSpace(hex))
            {
                return false;
            }

            ReadOnlySpan<char> span = hex.AsSpan().Trim();
            if (span.Length > 0 && span[0] == '#')
            {
                span = span[1..];
            }

            if (span.Length != 6)
            {
                return false;
            }

            return byte.TryParse(span[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
                && byte.TryParse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
                && byte.TryParse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
        }

        public static string NormalizeHexColor(string? hex, string fallback)
        {
            return TryParseHexColor(hex, out byte r, out byte g, out byte b)
                ? $"#{r:X2}{g:X2}{b:X2}"
                : fallback;
        }

        public AppConfig Clone()
        {
            return new AppConfig
            {
                ServerUrl = ServerUrl,
                Topic = Topic,
                EncryptedAccessToken = EncryptedAccessToken,
                AccessToken = AccessToken,
                WidgetTitle = WidgetTitle,
                NotificationTitle = NotificationTitle,
                NotificationsEnabled = NotificationsEnabled,
                ShowDesktopWidget = ShowDesktopWidget,
                ShowConnectionDot = ShowConnectionDot,
                ShowTitle = ShowTitle,
                ShowLockIndicator = ShowLockIndicator,
                ShowTimestamp = ShowTimestamp,
                TimestampFormat = TimestampFormat,
                UiVersion = UiVersion,
                ThemeMode = ThemeMode,
                UseCustomColors = UseCustomColors,
                BackgroundColorHex = BackgroundColorHex,
                TextColorHex = TextColorHex,
                BorderColorHex = BorderColorHex,
                CardOpacity = CardOpacity,
                CornerRadius = CornerRadius,
                CardPadding = CardPadding,
                ShowBorder = ShowBorder,
                ShowDropShadow = ShowDropShadow,
                FontFamily = FontFamily,
                FontSize = FontSize,
                FontWeight = FontWeight,
                IsItalic = IsItalic,
                TextAlignment = TextAlignment,
                WindowLeft = WindowLeft,
                WindowTop = WindowTop,
                WindowWidth = WindowWidth,
                IsLocked = IsLocked,
                LastMessageId = LastMessageId,
                LastMessageText = LastMessageText,
                LastMessageTitle = LastMessageTitle,
                LastMessageUnixTime = LastMessageUnixTime,
            };
        }
    }
}
