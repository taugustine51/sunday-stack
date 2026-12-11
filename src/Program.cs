using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Markup;

namespace StudyDesk
{
    internal static class Program
    {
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
                    Window window;
                    using (var layout = Assembly.GetExecutingAssembly().GetManifestResourceStream("StudyDesk.MainWindow.xaml"))
                    {
                        if (layout == null)
                            throw new InvalidOperationException("The application layout is missing.");
                        window = (Window)XamlReader.Load(layout);
                    }
                    var workArea = SystemParameters.WorkArea;
                    window.Width = Math.Max(window.MinWidth, Math.Min(window.Width, workArea.Width));
                    window.Height = Math.Max(window.MinHeight, Math.Min(window.Height, workArea.Height));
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
