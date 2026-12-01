using System;
using System.Globalization;
using WiwiWidget.Models;

namespace WiwiWidget.Services
{
    public static class TimestampFormatter
    {
        public static string FormatDisplay(long? unixTime, string? mode, DateTimeOffset? now = null)
        {
            if (!TryToLocalDateTimeOffset(unixTime, out DateTimeOffset sentLocal))
            {
                return string.Empty;
            }

            DateTimeOffset reference = now?.ToLocalTime() ?? DateTimeOffset.Now;
            string effectiveMode = string.Equals(mode, AppConfig.TimestampFormatAbsolute, StringComparison.OrdinalIgnoreCase)
                ? AppConfig.TimestampFormatAbsolute
                : AppConfig.TimestampFormatRelative;

            if (effectiveMode == AppConfig.TimestampFormatAbsolute)
            {
                if (sentLocal.Date == reference.Date)
                {
                    return sentLocal.ToString("HH:mm", CultureInfo.CurrentCulture);
                }

                if (sentLocal.Year == reference.Year)
                {
                    return sentLocal.ToString("MMM d, HH:mm", CultureInfo.CurrentCulture);
                }

                return sentLocal.ToString("MMM d, yyyy, HH:mm", CultureInfo.CurrentCulture);
            }

            TimeSpan elapsed = reference - sentLocal;
            if (elapsed < TimeSpan.Zero || elapsed.TotalSeconds < 60)
            {
                return "Just now";
            }

            if (elapsed.TotalMinutes < 60)
            {
                int minutes = (int)elapsed.TotalMinutes;
                return $"{minutes}m ago";
            }

            if (elapsed.TotalHours < 24)
            {
                int hours = (int)elapsed.TotalHours;
                return $"{hours}h ago";
            }

            int days = (int)elapsed.TotalDays;
            if (days == 1)
            {
                return "1 day ago";
            }

            if (days < 30)
            {
                return $"{days} days ago";
            }

            if (days < 365)
            {
                int months = Math.Clamp(days / 30, 1, 11);
                return $"{months} mo ago";
            }

            int years = Math.Max(1, days / 365);
            return $"{years}y ago";
        }

        public static string? FormatExactTooltip(long? unixTime)
        {
            if (!TryToLocalDateTimeOffset(unixTime, out DateTimeOffset sentLocal))
            {
                return null;
            }

            return sentLocal.ToString("ddd, MMM d, yyyy HH:mm:ss", CultureInfo.CurrentCulture);
        }

        private static bool TryToLocalDateTimeOffset(long? unixTime, out DateTimeOffset local)
        {
            local = default;
            if (!unixTime.HasValue || unixTime.Value <= 0)
            {
                return false;
            }

            try
            {
                local = DateTimeOffset.FromUnixTimeSeconds(unixTime.Value).ToLocalTime();
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }
    }
}
