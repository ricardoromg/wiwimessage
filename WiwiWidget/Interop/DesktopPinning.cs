using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace WiwiWidget.Interop
{
    public static class DesktopPinning
    {
        private const int GwlExStyle = -20;
        private const long WsExToolWindow = 0x00000080L;

        private const int WmWindowPosChanging = 0x0046;
        private const int WmMouseActivate = 0x0021;
        private static readonly IntPtr MaNoActivate = new(3);

        private static readonly IntPtr HwndBottom = new(1);
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;

        private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaWindowCornerPreference = 33;
        private const int DwmwaCaptionColor = 35;
        private const int DwmwaTextColor = 36;
        private const uint DwmwaColorDefault = 0xFFFFFFFF;
        private const uint DwmwcpRound = 2;
        private const uint SpiGetDeskWallpaper = 0x0073;

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, System.Text.StringBuilder pvParam, uint fWinIni);

        public static string? GetDesktopWallpaperPath()
        {
            try
            {
                var buffer = new System.Text.StringBuilder(512);
                if (SystemParametersInfo(SpiGetDeskWallpaper, (uint)buffer.Capacity, buffer, 0))
                {
                    string path = buffer.ToString().TrimEnd('\0').Trim();
                    if (!string.IsNullOrWhiteSpace(path) && System.IO.File.Exists(path))
                    {
                        return path;
                    }
                }
            }
            catch
            {
                // Fall back to gradient backdrop.
            }

            return null;
        }

        public static void SetRoundedPopupCorners(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            uint preference = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(uint));
        }

        public static void SetTitleBarTheme(Window window, bool useDarkMode, System.Windows.Media.Color? captionColor = null, System.Windows.Media.Color? textColor = null)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            uint dark = useDarkMode ? 1u : 0u;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(uint));

            uint captionRef = captionColor.HasValue
                ? (uint)(captionColor.Value.R | (captionColor.Value.G << 8) | (captionColor.Value.B << 16))
                : DwmwaColorDefault;
            _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionRef, sizeof(uint));

            uint textRef = textColor.HasValue
                ? (uint)(textColor.Value.R | (textColor.Value.G << 8) | (textColor.Value.B << 16))
                : DwmwaColorDefault;
            _ = DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref textRef, sizeof(uint));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPos
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x;
            public int y;
            public int cx;
            public int cy;
            public uint flags;
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int x,
            int y,
            int cx,
            int cy,
            uint uFlags);

        private static long GetWindowExStyle(IntPtr hwnd)
        {
            return IntPtr.Size == 8
                ? GetWindowLongPtr64(hwnd, GwlExStyle).ToInt64()
                : GetWindowLong32(hwnd, GwlExStyle);
        }

        private static void SetWindowExStyle(IntPtr hwnd, long value)
        {
            if (IntPtr.Size == 8)
            {
                SetWindowLongPtr64(hwnd, GwlExStyle, new IntPtr(value));
            }
            else
            {
                SetWindowLong32(hwnd, GwlExStyle, unchecked((int)value));
            }
        }

        public static HwndSourceHook? AttachDesktopPinning(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return null;
            }

            long exStyle = GetWindowExStyle(hwnd);
            SetWindowExStyle(hwnd, exStyle | WsExToolWindow);

            SendToBottom(hwnd);

            HwndSource? source = HwndSource.FromHwnd(hwnd);
            if (source is null)
            {
                return null;
            }

            HwndSourceHook hook = WndProc;
            source.AddHook(hook);
            return hook;
        }

        public static void DetachDesktopPinning(Window window, HwndSourceHook? hook)
        {
            if (hook is null)
            {
                return;
            }

            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            HwndSource.FromHwnd(hwnd)?.RemoveHook(hook);
        }

        public static void SendToBottom(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                SendToBottom(hwnd);
            }
        }

        private static void SendToBottom(IntPtr hwnd)
        {
            SetWindowPos(
                hwnd,
                HwndBottom,
                0,
                0,
                0,
                0,
                SwpNoMove | SwpNoSize | SwpNoActivate);
        }

        private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmWindowPosChanging && lParam != IntPtr.Zero)
            {
                WindowPos pos = Marshal.PtrToStructure<WindowPos>(lParam);
                pos.hwndInsertAfter = HwndBottom;
                pos.flags &= ~SwpNoZOrder;
                Marshal.StructureToPtr(pos, lParam, fDeleteOld: false);
            }
            else if (msg == WmMouseActivate)
            {
                handled = true;
                return MaNoActivate;
            }

            return IntPtr.Zero;
        }

        public static bool IsSystemLightTheme()
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
                object? val = key?.GetValue("AppsUseLightTheme");
                if (val is int i)
                {
                    return i != 0;
                }
            }
            catch
            {
                // Fall back to dark theme on read failure.
            }

            return false;
        }

        public static (double Left, double Top) GetDefaultPosition(double windowWidth)
        {
            Rect workArea = SystemParameters.WorkArea;
            double left = Math.Max(workArea.Left + 24, workArea.Right - windowWidth - 24);
            double top = workArea.Top + 24;
            return (left, top);
        }

        public static (double Left, double Top) ClampToVirtualScreen(
            double left,
            double top,
            double width,
            double height)
        {
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vRight = vLeft + SystemParameters.VirtualScreenWidth;
            double vBottom = vTop + SystemParameters.VirtualScreenHeight;

            double safeWidth = Math.Max(width, 100);
            double safeHeight = Math.Max(height, 60);

            double maxLeft = Math.Max(vLeft, vRight - safeWidth);
            double maxTop = Math.Max(vTop, vBottom - safeHeight);

            double clampedLeft = Math.Clamp(left, vLeft, maxLeft);
            double clampedTop = Math.Clamp(top, vTop, maxTop);
            return (clampedLeft, clampedTop);
        }
    }
}
