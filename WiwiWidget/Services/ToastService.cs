using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace WiwiWidget.Services
{
    public sealed class ToastService
    {
        private const string AppUserModelId = "Wiwimessage";
        private const string LogoResourceName = "WiwiWidget.Assets.logo.png";

        private readonly string? _toastIconPath;
        private readonly bool _registered;

        public ToastService(bool skipRegistration = false)
        {
            if (skipRegistration)
            {
                return;
            }

            try
            {
                _toastIconPath = EnsureToastIconFile();
                RegisterAppUserModelId(_toastIconPath);
                _ = SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
                _registered = true;
            }
            catch
            {
                _registered = false;
            }
        }

        public void ShowNotification(string title, string message, Action<string, string>? fallback = null)
        {
            string safeTitle = string.IsNullOrWhiteSpace(title) ? "Wiwimessage" : title.Trim();
            string safeBody = string.IsNullOrWhiteSpace(message) ? "(empty message)" : message.Trim();

            if (!_registered)
            {
                fallback?.Invoke(safeTitle, safeBody);
                return;
            }

            try
            {
                var doc = new XmlDocument();
                XmlElement toastEl = doc.CreateElement("toast");
                doc.AppendChild(toastEl);

                XmlElement visualEl = doc.CreateElement("visual");
                toastEl.AppendChild(visualEl);

                XmlElement bindingEl = doc.CreateElement("binding");
                bindingEl.SetAttribute("template", "ToastGeneric");
                visualEl.AppendChild(bindingEl);

                if (!string.IsNullOrWhiteSpace(_toastIconPath) && File.Exists(_toastIconPath))
                {
                    XmlElement imageEl = doc.CreateElement("image");
                    imageEl.SetAttribute("placement", "appLogoOverride");
                    imageEl.SetAttribute("src", new Uri(_toastIconPath).AbsoluteUri);
                    bindingEl.AppendChild(imageEl);
                }

                XmlElement titleEl = doc.CreateElement("text");
                titleEl.AppendChild(doc.CreateTextNode(safeTitle));
                bindingEl.AppendChild(titleEl);

                XmlElement bodyEl = doc.CreateElement("text");
                bodyEl.AppendChild(doc.CreateTextNode(safeBody));
                bindingEl.AppendChild(bodyEl);

                var toast = new ToastNotification(doc);
                ToastNotificationManager.CreateToastNotifier(AppUserModelId).Show(toast);
            }
            catch
            {
                fallback?.Invoke(safeTitle, safeBody);
            }
        }

        private static string? EnsureToastIconFile()
        {
            using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(LogoResourceName);
            if (stream is null)
            {
                return null;
            }

            string appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Wiwimessage");
            Directory.CreateDirectory(appDataDir);

            string iconPath = Path.Combine(appDataDir, "toast-icon.png");
            if (!File.Exists(iconPath) || new FileInfo(iconPath).Length != stream.Length)
            {
                using FileStream fs = File.Create(iconPath);
                stream.CopyTo(fs);
            }

            return iconPath;
        }

        private static void RegisterAppUserModelId(string? iconPath)
        {
            string keyPath = $@"Software\Classes\AppUserModelId\{AppUserModelId}";
            using RegistryKey? key = Registry.CurrentUser.CreateSubKey(keyPath);
            if (key is null)
            {
                return;
            }

            key.SetValue("DisplayName", "Wiwimessage", RegistryValueKind.String);
            key.SetValue("IconBackgroundColor", "0", RegistryValueKind.String);
            if (!string.IsNullOrWhiteSpace(iconPath))
            {
                key.SetValue("IconUri", iconPath, RegistryValueKind.String);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
    }
}
