using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using WiwiWidget.Interop;
using WiwiWidget.Models;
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
        private readonly Forms.ToolStripMenuItem _muteItem;
        private readonly Forms.ToolStripMenuItem _lockItem;
        private readonly Drawing.Bitmap? _baseLogo;
        private readonly Drawing.Font _menuFont;
        private Drawing.Icon? _currentIcon;
        private bool _disposed;

        public event Action? TrayLeftClicked;
        public event Action? OpenHistoryRequested;
        public event Action? OpenSettingsRequested;
        public event Action? RefreshRequested;
        public event Action? CopyMessageRequested;
        public event Action<bool>? ShowWidgetToggled;
        public event Action<bool>? MuteToggled;
        public event Action<bool>? LockToggled;
        public event Action? ResetPositionRequested;
        public event Action? QuitRequested;

        public TrayService()
        {
            _baseLogo = LoadEmbeddedLogo();
            _menuFont = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Point);

            _menu = new Forms.ContextMenuStrip
            {
                ShowImageMargin = true,
                ShowCheckMargin = false,
                Padding = new Forms.Padding(5, 6, 5, 6),
                Font = _menuFont,
                DropShadowEnabled = true,
            };

            _menu.Opened += (_, _) => DesktopPinning.SetRoundedPopupCorners(_menu.Handle);

            var settingsItem = CreateMenuItem("Settings...");
            settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();

            var historyItem = CreateMenuItem("Message History...");
            historyItem.Click += (_, _) => OpenHistoryRequested?.Invoke();

            var refreshItem = CreateMenuItem("Refresh Now");
            refreshItem.Click += (_, _) => RefreshRequested?.Invoke();

            var copyItem = CreateMenuItem("Copy Last Message");
            copyItem.Click += (_, _) => CopyMessageRequested?.Invoke();

            _showWidgetItem = CreateMenuItem("Show Desktop Widget", checkOnClick: true);
            _showWidgetItem.Checked = true;
            _showWidgetItem.Click += (_, _) => ShowWidgetToggled?.Invoke(_showWidgetItem.Checked);

            _muteItem = CreateMenuItem("Mute Notifications", checkOnClick: true);
            _muteItem.Click += (_, _) => MuteToggled?.Invoke(_muteItem.Checked);

            _lockItem = CreateMenuItem("Lock Position", checkOnClick: true);
            _lockItem.Click += (_, _) => LockToggled?.Invoke(_lockItem.Checked);

            var resetPosItem = CreateMenuItem("Reset Position");
            resetPosItem.Click += (_, _) => ResetPositionRequested?.Invoke();

            var quitItem = CreateMenuItem("Quit");
            quitItem.Click += (_, _) => QuitRequested?.Invoke();

            _menu.Items.Add(settingsItem);
            _menu.Items.Add(historyItem);
            _menu.Items.Add(refreshItem);
            _menu.Items.Add(copyItem);
            _menu.Items.Add(new Forms.ToolStripSeparator());
            _menu.Items.Add(_showWidgetItem);
            _menu.Items.Add(_muteItem);
            _menu.Items.Add(_lockItem);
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

        private Forms.ToolStripMenuItem CreateMenuItem(string text, bool checkOnClick = false)
        {
            return new Forms.ToolStripMenuItem(text)
            {
                CheckOnClick = checkOnClick,
                Padding = new Forms.Padding(4, 5, 12, 5),
                Font = _menuFont,
            };
        }

        public void ApplyTheme(AppConfig config)
        {
            if (_disposed)
            {
                return;
            }

            MenuPalette palette = BuildMenuPalette(config);
            _menu.BackColor = palette.Background;
            _menu.ForeColor = palette.Text;
            _menu.Renderer = new ModernMenuRenderer(palette);

            foreach (Forms.ToolStripItem item in _menu.Items)
            {
                item.ForeColor = palette.Text;
            }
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

            if (state is ConnectionState.Connected or ConnectionState.Unconfigured)
            {
                _notifyIcon.Text = "Wiwimessage";
                return;
            }

            string tooltip = $"Wiwimessage — {detail}";
            // WinForms NotifyIcon.Text throws ArgumentOutOfRangeException if > 63 chars.
            _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..62] + "…" : tooltip;
        }

        public void SyncMenuState(bool showDesktopWidget, bool isMuted, bool isLocked)
        {
            if (_disposed)
            {
                return;
            }

            _showWidgetItem.Checked = showDesktopWidget;
            _muteItem.Checked = isMuted;
            _lockItem.Checked = isLocked;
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

        private static MenuPalette BuildMenuPalette(AppConfig config)
        {
            if (config.UseCustomColors)
            {
                AppConfig.TryParseHexColor(config.BackgroundColorHex, out byte bgR, out byte bgG, out byte bgB);
                AppConfig.TryParseHexColor(config.TextColorHex, out byte txtR, out byte txtG, out byte txtB);
                AppConfig.TryParseHexColor(config.BorderColorHex, out byte bdrR, out byte bdrG, out byte bdrB);

                Drawing.Color bg = Drawing.Color.FromArgb(bgR, bgG, bgB);
                Drawing.Color txt = Drawing.Color.FromArgb(txtR, txtG, txtB);
                Drawing.Color accent = Drawing.Color.FromArgb(bdrR, bdrG, bdrB);
                bool dark = ((0.299 * bgR) + (0.587 * bgG) + (0.114 * bgB)) < 140.0;

                Drawing.Color surface = dark ? Blend(bg, Drawing.Color.White, 0.05) : Blend(bg, Drawing.Color.White, 0.50);
                Drawing.Color hover = dark ? Blend(bg, Drawing.Color.White, 0.14) : Blend(bg, Drawing.Color.Black, 0.08);
                Drawing.Color border = Blend(bg, accent, 0.45);
                Drawing.Color divider = Blend(bg, accent, 0.25);

                return new MenuPalette(surface, hover, border, divider, txt, accent);
            }

            bool useDark = config.ThemeMode switch
            {
                "Dark" => true,
                "Light" => false,
                _ => !DesktopPinning.IsSystemLightTheme(),
            };

            return useDark
                ? new MenuPalette(
                    Background: Drawing.Color.FromArgb(0x28, 0x2C, 0x33),
                    Hover: Drawing.Color.FromArgb(0x35, 0x3B, 0x45),
                    Border: Drawing.Color.FromArgb(0x3B, 0x40, 0x4A),
                    Divider: Drawing.Color.FromArgb(0x32, 0x37, 0x41),
                    Text: Drawing.Color.FromArgb(0xDC, 0xE0, 0xE5),
                    Accent: Drawing.Color.FromArgb(0x74, 0xAD, 0xE8))
                : new MenuPalette(
                    Background: Drawing.Color.FromArgb(0xFA, 0xFA, 0xFA),
                    Hover: Drawing.Color.FromArgb(0xE5, 0xE7, 0xEB),
                    Border: Drawing.Color.FromArgb(0xDC, 0xDF, 0xE4),
                    Divider: Drawing.Color.FromArgb(0xE4, 0xE6, 0xEB),
                    Text: Drawing.Color.FromArgb(0x24, 0x29, 0x2F),
                    Accent: Drawing.Color.FromArgb(0x5C, 0x78, 0xE2));
        }

        private static Drawing.Color Blend(Drawing.Color a, Drawing.Color b, double t)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            int r = (int)Math.Round(a.R + ((b.R - a.R) * t));
            int g = (int)Math.Round(a.G + ((b.G - a.G) * t));
            int bl = (int)Math.Round(a.B + ((b.B - a.B) * t));
            return Drawing.Color.FromArgb(r, g, bl);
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

                // Live status dot in bottom-left corner so it does not cover the envelope
                Drawing.Color dotColor = state switch
                {
                    ConnectionState.Connected => Drawing.Color.FromArgb(0x73, 0xC9, 0x91),
                    ConnectionState.Connecting or ConnectionState.Reconnecting => Drawing.Color.FromArgb(0xE5, 0xC0, 0x7B),
                    ConnectionState.AuthError => Drawing.Color.FromArgb(0xE0, 0x6C, 0x75),
                    _ => Drawing.Color.FromArgb(0x6E, 0x76, 0x81),
                };

                using var dotRing = new Drawing.SolidBrush(Drawing.Color.FromArgb(230, 24, 28, 36));
                using var dotBrush = new Drawing.SolidBrush(dotColor);
                g.FillEllipse(dotRing, 1, 19, 12, 12);
                g.FillEllipse(dotBrush, 3, 21, 8, 8);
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
            _menuFont.Dispose();
        }

        private sealed record MenuPalette(
            Drawing.Color Background,
            Drawing.Color Hover,
            Drawing.Color Border,
            Drawing.Color Divider,
            Drawing.Color Text,
            Drawing.Color Accent);

        private sealed class ModernMenuRenderer(MenuPalette palette) : Forms.ToolStripRenderer
        {
            protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
            {
                using var brush = new Drawing.SolidBrush(palette.Background);
                e.Graphics.FillRectangle(brush, e.AffectedBounds);
            }

            protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
            {
                using var pen = new Drawing.Pen(palette.Border, 1f);
                var rect = new Drawing.Rectangle(0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
                e.Graphics.DrawRectangle(pen, rect);
            }

            protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected)
                {
                    return;
                }

                e.Graphics.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
                var rect = new Drawing.RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2);
                using Drawing2D.GraphicsPath path = CreateRoundedRect(rect, 4f);
                using var brush = new Drawing.SolidBrush(palette.Hover);
                e.Graphics.FillPath(brush, path);
            }

            protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = palette.Text;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
            {
                e.Graphics.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
                Drawing.Rectangle r = e.ImageRectangle;
                float cx = r.Left + (r.Width / 2f);
                float cy = r.Top + (r.Height / 2f);

                using var pen = new Drawing.Pen(palette.Accent, 2f)
                {
                    StartCap = Drawing2D.LineCap.Round,
                    EndCap = Drawing2D.LineCap.Round,
                    LineJoin = Drawing2D.LineJoin.Round,
                };

                Drawing.PointF[] check =
                [
                    new Drawing.PointF(cx - 4.5f, cy + 0.5f),
                    new Drawing.PointF(cx - 1.2f, cy + 3.8f),
                    new Drawing.PointF(cx + 5.0f, cy - 3.5f),
                ];
                e.Graphics.DrawLines(pen, check);
            }

            protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
            {
                int y = e.Item.Height / 2;
                using var pen = new Drawing.Pen(palette.Divider, 1f);
                e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
            }
        }
    }
}
