using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;

namespace ZeroBuilder.Control
{
    public partial class App : Application
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        protected override void OnStartup(StartupEventArgs e)
        {
            CleanupSelfUpdateOldBinary();

            foreach (var arg in e.Args)
            {
                if (arg.Equals("--version", StringComparison.OrdinalIgnoreCase))
                {
                    try { AttachConsole(-1); } catch { }
                    Console.WriteLine(ControlEngine.CurrentAppVersion);
                    Shutdown(0);
                    return;
                }

                if (arg.Equals("--sync-icons", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        ControlEngine.RunHeadlessIconSyncIfNeeded();
                    }
                    catch { }
                    Shutdown(0);
                    return;
                }
            }

            base.OnStartup(e);
            var win = new MainWindow();
            MainWindow = win;
            win.Show();
        }

        private static void CleanupSelfUpdateOldBinary()
        {
            try
            {
                string selfPath = Assembly.GetExecutingAssembly().Location;
                string oldPath = selfPath + ".old";
                if (File.Exists(oldPath)) File.Delete(oldPath);
            }
            catch { }
        }
    }
}
