using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

namespace StudyDesk
{
    internal static class Program
    {
        private const int UseImmersiveDarkMode = 20;
        private const int CaptionColor = 35;
        private const int TextColor = 36;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        [STAThread]
        public static void Main()
        {
            string dataDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SundayStack");
            bool ownsMutex;
            using (var instance = new Mutex(true, @"Local\SundayStack-StudyDesk", out ownsMutex))
            {
                if (!ownsMutex)
                {
                    MessageBox.Show("Sunday Stack is already open.", "Sunday Stack");
                    return;
                }

                try
                {
                    var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    application.Resources.MergedDictionaries.Add((ResourceDictionary)LoadEmbeddedXaml("EmberTheme.xaml"));
                    var window = (Window)LoadEmbeddedXaml("MainWindow.xaml");
                    FitWorkArea(window);
                    StyleCaption(window);
                    new StudyWindow(window, new StudyEngine(dataDirectory), dataDirectory);
                    application.Run(window);
                }
                catch (Exception error)
                {
                    MessageBox.Show("Sunday Stack could not open.\n\n" + error.GetBaseException().Message,
                        "Sunday Stack", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                finally
                {
                    instance.ReleaseMutex();
                }
            }
        }

        internal static object LoadEmbeddedXaml(string file)
        {
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("StudyDesk." + file))
            {
                if (source == null)
                    throw new InvalidOperationException("The application resource " + file + " is missing.");
                return XamlReader.Load(source);
            }
        }

        internal static void FitWorkArea(Window window)
        {
            var workArea = SystemParameters.WorkArea;
            window.Width = Math.Max(window.MinWidth, Math.Min(window.Width, workArea.Width));
            window.Height = Math.Max(window.MinHeight, Math.Min(window.Height, workArea.Height));
        }

        internal static void StyleCaption(Window window)
        {
            window.SourceInitialized += delegate
            {
                if (SystemParameters.HighContrast) return;
                IntPtr handle = new WindowInteropHelper(window).Handle;
                int dark = 1;
                DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int));
                ApplyCaptionColor(window, handle, CaptionColor, "Chrome");
                ApplyCaptionColor(window, handle, TextColor, "Ink");
            };
        }

        private static void ApplyCaptionColor(Window window, IntPtr handle, int attribute, string resourceKey)
        {
            var brush = window.TryFindResource(resourceKey) as SolidColorBrush;
            if (brush == null) return;
            Color color = brush.Color;
            int colorRef = color.R | (color.G << 8) | (color.B << 16);
            DwmSetWindowAttribute(handle, attribute, ref colorRef, sizeof(int));
        }

        public static string DateKey(DateTime date)
        {
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        public static string FriendlyDate(string dateKey)
        {
            DateTime date;
            return DateTime.TryParseExact(dateKey, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date) ? date.ToString("MMM d, yyyy") : dateKey;
        }

        public static void OpenLink(string url)
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }
}
