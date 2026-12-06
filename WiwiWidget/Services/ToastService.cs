using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

namespace WiwiWidget.Services
{
    public sealed class ToastService
    {
        private const string AppUserModelId = "Wiwimessage";
        private const string LogoResourceName = "WiwiWidget.Assets.logo.png";

        private static readonly Guid IidIXmlDocumentIO = new("6cd0e74e-ee65-4489-9ebf-ca43e87ba637");
        private static readonly Guid IidIXmlDocument = new("f7f3a506-1e87-42d6-bcfb-b8c809fa5494");
        private static readonly Guid IidIToastNotificationFactory = new("04124b20-82c6-4229-b109-fd9ed4662b53");
        private static readonly Guid IidIToastNotificationManagerStatics = new("50ac103f-d235-4598-bbef-98fe4d1a3ad4");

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
                string toastXml = BuildToastXml(safeTitle, safeBody);
                if (!TryShowNativeToast(toastXml))
                {
                    fallback?.Invoke(safeTitle, safeBody);
                }
            }
            catch
            {
                fallback?.Invoke(safeTitle, safeBody);
            }
        }

        private string BuildToastXml(string title, string body)
        {
            var binding = new XElement("binding", new XAttribute("template", "ToastGeneric"));

            if (!string.IsNullOrWhiteSpace(_toastIconPath) && File.Exists(_toastIconPath))
            {
                binding.Add(new XElement(
                    "image",
                    new XAttribute("placement", "appLogoOverride"),
                    new XAttribute("src", new Uri(_toastIconPath).AbsoluteUri)));
            }

            binding.Add(new XElement("text", StripInvalidXmlChars(title)));
            binding.Add(new XElement("text", StripInvalidXmlChars(body)));

            var doc = new XDocument(new XElement("toast", new XElement("visual", binding)));
            return doc.ToString(SaveOptions.DisableFormatting);
        }

        private static string StripInvalidXmlChars(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            StringBuilder? sb = null;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool valid = c >= 0x20 || c == '\t' || c == '\r' || c == '\n';
                if (!valid)
                {
                    if (sb is null)
                    {
                        sb = new StringBuilder(value.Length);
                        if (i > 0)
                        {
                            sb.Append(value, 0, i);
                        }
                    }

                    continue;
                }

                sb?.Append(c);
            }

            return sb is null ? value : sb.ToString();
        }

        private static bool TryShowNativeToast(string toastXml)
        {
            IntPtr hXmlDocClass = IntPtr.Zero;
            IntPtr hToastXml = IntPtr.Zero;
            IntPtr hToastNotifClass = IntPtr.Zero;
            IntPtr hToastMgrClass = IntPtr.Zero;
            IntPtr hAppId = IntPtr.Zero;

            IntPtr xmlDocInspectable = IntPtr.Zero;
            IntPtr xmlDocIo = IntPtr.Zero;
            IntPtr xmlDoc = IntPtr.Zero;
            IntPtr toastNotifFactory = IntPtr.Zero;
            IntPtr toastNotification = IntPtr.Zero;
            IntPtr toastMgrStatics = IntPtr.Zero;
            IntPtr toastNotifier = IntPtr.Zero;

            try
            {
                if (!TryCreateHString("Windows.Data.Xml.Dom.XmlDocument", out hXmlDocClass))
                {
                    return false;
                }

                if (RoActivateInstance(hXmlDocClass, out xmlDocInspectable) < 0 || xmlDocInspectable == IntPtr.Zero)
                {
                    return false;
                }

                Guid iidXmlDocIo = IidIXmlDocumentIO;
                if (Marshal.QueryInterface(xmlDocInspectable, in iidXmlDocIo, out xmlDocIo) < 0 || xmlDocIo == IntPtr.Zero)
                {
                    return false;
                }

                if (!TryCreateHString(toastXml, out hToastXml))
                {
                    return false;
                }

                LoadXmlDelegate loadXml = GetVTableDelegate<LoadXmlDelegate>(xmlDocIo, 6);
                if (loadXml(xmlDocIo, hToastXml) < 0)
                {
                    return false;
                }

                Guid iidXmlDoc = IidIXmlDocument;
                if (Marshal.QueryInterface(xmlDocInspectable, in iidXmlDoc, out xmlDoc) < 0 || xmlDoc == IntPtr.Zero)
                {
                    return false;
                }

                if (!TryCreateHString("Windows.UI.Notifications.ToastNotification", out hToastNotifClass))
                {
                    return false;
                }

                Guid iidToastFactory = IidIToastNotificationFactory;
                if (RoGetActivationFactory(hToastNotifClass, ref iidToastFactory, out toastNotifFactory) < 0 || toastNotifFactory == IntPtr.Zero)
                {
                    return false;
                }

                CreateToastNotificationDelegate createToast = GetVTableDelegate<CreateToastNotificationDelegate>(toastNotifFactory, 6);
                if (createToast(toastNotifFactory, xmlDoc, out toastNotification) < 0 || toastNotification == IntPtr.Zero)
                {
                    return false;
                }

                if (!TryCreateHString("Windows.UI.Notifications.ToastNotificationManager", out hToastMgrClass))
                {
                    return false;
                }

                Guid iidToastMgrStatics = IidIToastNotificationManagerStatics;
                if (RoGetActivationFactory(hToastMgrClass, ref iidToastMgrStatics, out toastMgrStatics) < 0 || toastMgrStatics == IntPtr.Zero)
                {
                    return false;
                }

                if (!TryCreateHString(AppUserModelId, out hAppId))
                {
                    return false;
                }

                CreateToastNotifierWithIdDelegate createNotifier = GetVTableDelegate<CreateToastNotifierWithIdDelegate>(toastMgrStatics, 7);
                if (createNotifier(toastMgrStatics, hAppId, out toastNotifier) < 0 || toastNotifier == IntPtr.Zero)
                {
                    return false;
                }

                ShowToastDelegate showToast = GetVTableDelegate<ShowToastDelegate>(toastNotifier, 6);
                return showToast(toastNotifier, toastNotification) >= 0;
            }
            finally
            {
                SafeRelease(toastNotifier);
                SafeRelease(toastMgrStatics);
                SafeRelease(toastNotification);
                SafeRelease(toastNotifFactory);
                SafeRelease(xmlDoc);
                SafeRelease(xmlDocIo);
                SafeRelease(xmlDocInspectable);

                SafeDeleteHString(hAppId);
                SafeDeleteHString(hToastMgrClass);
                SafeDeleteHString(hToastNotifClass);
                SafeDeleteHString(hToastXml);
                SafeDeleteHString(hXmlDocClass);
            }
        }

        private static bool TryCreateHString(string value, out IntPtr hstring)
        {
            return WindowsCreateString(value, (uint)value.Length, out hstring) >= 0;
        }

        private static void SafeDeleteHString(IntPtr hstring)
        {
            if (hstring != IntPtr.Zero)
            {
                _ = WindowsDeleteString(hstring);
            }
        }

        private static void SafeRelease(IntPtr comObject)
        {
            if (comObject != IntPtr.Zero)
            {
                Marshal.Release(comObject);
            }
        }

        private static TDelegate GetVTableDelegate<TDelegate>(IntPtr comObject, int slotIndex)
            where TDelegate : Delegate
        {
            IntPtr vtable = Marshal.ReadIntPtr(comObject);
            IntPtr methodPtr = Marshal.ReadIntPtr(vtable, slotIndex * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<TDelegate>(methodPtr);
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

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int LoadXmlDelegate(IntPtr self, IntPtr hXml);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateToastNotificationDelegate(IntPtr self, IntPtr xmlDocument, out IntPtr toastNotification);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateToastNotifierWithIdDelegate(IntPtr self, IntPtr hAppId, out IntPtr toastNotifier);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ShowToastDelegate(IntPtr self, IntPtr toastNotification);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int WindowsCreateString(
            [MarshalAs(UnmanagedType.LPWStr)] string sourceString,
            uint length,
            out IntPtr hstring);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int RoActivateInstance(
            IntPtr activatableClassId,
            out IntPtr instance);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int RoGetActivationFactory(
            IntPtr activatableClassId,
            ref Guid iid,
            out IntPtr factory);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
    }
}
