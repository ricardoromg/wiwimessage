using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace WiwiWidget.Services
{
    public sealed class TrayService : IDisposable
    {
        private const string LogoResourceName = "WiwiWidget.Assets.logo.png";

        private readonly Forms.NotifyIcon _notifyIcon;
        private readonly Forms.ContextMenuStrip _menu;
        private readonly Forms.ToolStripMenuItem _showWidgetItem;
        private readonly Forms.ToolStripMenuItem _lockItem;
        private readonly Forms.ToolStripMenuItem _startupItem;
        private readonly Drawing.Bitmap? _baseLogo;
        private Drawing.Icon? _currentIcon;
        private bool _disposed;

        public event Action? TrayLeftClicked;
        public event Action? OpenSettingsRequested;
        public event Action? RefreshRequested;
        public event Action? CopyMessageRequested;
        public event Action<bool>? ShowWidgetToggled;
        public event Action<bool>? LockToggled;
        public event Action<bool>? StartupToggled;
        public event Action? ResetPositionRequested;
        public event Action? QuitRequested;

        public TrayService()
        {
            _baseLogo = LoadEmbeddedLogo();
            _menu = new Forms.ContextMenuStrip();

            var settingsItem = new Forms.ToolStripMenuItem("Settings...");
            settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();

            var refreshItem = new Forms.ToolStripMenuItem("Refresh Now");
            refreshItem.Click += (_, _) => RefreshRequested?.Invoke();

            var copyItem = new Forms.ToolStripMenuItem("Copy Last Message");
            copyItem.Click += (_, _) => CopyMessageRequested?.Invoke();

            _showWidgetItem = new Forms.ToolStripMenuItem("Show Desktop Widget") { CheckOnClick = true, Checked = true };
            _showWidgetItem.Click += (_, _) => ShowWidgetToggled?.Invoke(_showWidgetItem.Checked);

            _lockItem = new Forms.ToolStripMenuItem("Lock Position") { CheckOnClick = true };
            _lockItem.Click += (_, _) => LockToggled?.Invoke(_lockItem.Checked);

            _startupItem = new Forms.ToolStripMenuItem("Start with Windows") { CheckOnClick = true };
            _startupItem.Click += (_, _) => StartupToggled?.Invoke(_startupItem.Checked);

            var resetPosItem = new Forms.ToolStripMenuItem("Reset Position");
            resetPosItem.Click += (_, _) => ResetPositionRequested?.Invoke();

            var quitItem = new Forms.ToolStripMenuItem("Quit");
            quitItem.Click += (_, _) => QuitRequested?.Invoke();

            _menu.Items.Add(settingsItem);
            _menu.Items.Add(refreshItem);
            _menu.Items.Add(copyItem);
            _menu.Items.Add(new Forms.ToolStripSeparator());
            _menu.Items.Add(_showWidgetItem);
            _menu.Items.Add(_lockItem);
            _menu.Items.Add(_startupItem);
            _menu.Items.Add(resetPosItem);
            _menu.Items.Add(new Forms.ToolStripSeparator());
            _menu.Items.Add(quitItem);

            _currentIcon = CreateStatusIcon(ConnectionState.Unconfigured);

            _notifyIcon = new Forms.NotifyIcon
            {
                Icon = _currentIcon,
                Text = "Wiwimessage",
                ContextMenuStrip = _menu,
                Visible = true,
            };

            _notifyIcon.MouseClick += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left)
                {
                    TrayLeftClicked?.Invoke();
                }
            };
        }

        public void UpdateStatus(ConnectionState state, string detail)
        {
            if (_disposed)
            {
                return;
            }

            Drawing.Icon newIcon = CreateStatusIcon(state);
            Drawing.Icon? oldIcon = _currentIcon;
            _currentIcon = newIcon;
            _notifyIcon.Icon = newIcon;
            oldIcon?.Dispose();

            string tooltip = $"Wiwimessage — {detail}";
            // WinForms NotifyIcon.Text throws ArgumentOutOfRangeException if > 63 chars.
            _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..62] + "…" : tooltip;
        }

        public void SyncMenuState(bool showDesktopWidget, bool isLocked, bool startWithWindows)
        {
            if (_disposed)
            {
                return;
            }

            _showWidgetItem.Checked = showDesktopWidget;
            _lockItem.Checked = isLocked;
            _startupItem.Checked = startWithWindows;
        }

        public void ShowNotification(string title, string message)
        {
            if (_disposed)
            {
                return;
            }

            string safeTitle = string.IsNullOrWhiteSpace(title) ? "Wiwimessage" : title.Trim();
            if (safeTitle.Length > 60)
            {
                safeTitle = safeTitle[..59] + "…";
            }

            string safeBody = string.IsNullOrWhiteSpace(message) ? "(empty message)" : message.Trim();
            if (safeBody.Length > 250)
            {
                safeBody = safeBody[..250] + "…";
            }

            _notifyIcon.ShowBalloonTip(5000, safeTitle, safeBody, Forms.ToolTipIcon.None);
        }

        private static Drawing.Bitmap? LoadEmbeddedLogo()
        {
            try
            {
                using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(LogoResourceName);
                if (stream is null)
                {
                    return null;
                }

                using var img = Drawing.Image.FromStream(stream);
                return new Drawing.Bitmap(img);
            }
            catch
            {
                return null;
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private Drawing.Icon CreateStatusIcon(ConnectionState state)
        {
            using var bitmap = new Drawing.Bitmap(32, 32);
            using (Drawing.Graphics g = Drawing.Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = Drawing2D.SmoothingMode.HighQuality;
                g.InterpolationMode = Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = Drawing2D.PixelOffsetMode.HighQuality;
                g.Clear(Drawing.Color.Transparent);

                if (_baseLogo is not null)
                {
                    g.DrawImage(_baseLogo, 0, 0, 32, 32);
                }
                else
                {
                    using var bgBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(245, 32, 36, 46));
                    using var borderPen = new Drawing.Pen(Drawing.Color.FromArgb(180, 255, 255, 255), 1.5f);
                    using Drawing2D.GraphicsPath path = CreateRoundedRect(new Drawing.RectangleF(2, 2, 27, 27), 7);
                    g.FillPath(bgBrush, path);
                    g.DrawPath(borderPen, path);

                    using var font = new Drawing.Font("Segoe UI", 13f, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
                    using var textBrush = new Drawing.SolidBrush(Drawing.Color.White);
                    using var sf = new Drawing.StringFormat
                    {
                        Alignment = Drawing.StringAlignment.Center,
                        LineAlignment = Drawing.StringAlignment.Center,
                    };
                    g.DrawString("W", font, textBrush, new Drawing.RectangleF(2, 3, 27, 26), sf);
                }

                // Live status dot in bottom-right corner
                Drawing.Color dotColor = state switch
                {
                    ConnectionState.Connected => Drawing.Color.FromArgb(52, 211, 153),
                    ConnectionState.Connecting or ConnectionState.Reconnecting => Drawing.Color.FromArgb(251, 191, 36),
                    ConnectionState.AuthError => Drawing.Color.FromArgb(248, 113, 113),
                    _ => Drawing.Color.FromArgb(156, 163, 175),
                };

                using var dotRing = new Drawing.SolidBrush(Drawing.Color.FromArgb(230, 24, 28, 36));
                using var dotBrush = new Drawing.SolidBrush(dotColor);
                g.FillEllipse(dotRing, 19, 19, 12, 12);
                g.FillEllipse(dotBrush, 21, 21, 8, 8);
            }

            IntPtr hIcon = bitmap.GetHicon();
            try
            {
                using Drawing.Icon temp = Drawing.Icon.FromHandle(hIcon);
                return (Drawing.Icon)temp.Clone();
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }

        private static Drawing2D.GraphicsPath CreateRoundedRect(Drawing.RectangleF bounds, float radius)
        {
            float d = radius * 2f;
            var path = new Drawing2D.GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            _currentIcon?.Dispose();
            _currentIcon = null;
            _baseLogo?.Dispose();
        }
    }
}
