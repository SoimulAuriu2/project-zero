using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ZeroBuilder.Setup
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // Force software WPF compositing so ProjectZeroSetup never stalls or renders
            // black on basic virtual display adapters before GPU drivers are installed.
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            base.OnStartup(e);

            bool preview = false;
            int initialStep = 0;
            string? capturePath = null;

            foreach (var raw in e.Args)
            {
                if (raw.Equals("--preview", StringComparison.OrdinalIgnoreCase) ||
                    raw.Equals("-preview", StringComparison.OrdinalIgnoreCase))
                {
                    preview = true;
                }
                else if (raw.StartsWith("--step=", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(raw.Substring(7), out initialStep);
                }
                else if (raw.StartsWith("--capture=", StringComparison.OrdinalIgnoreCase))
                {
                    capturePath = raw.Substring(10).Trim('"');
                }
            }

            var win = new MainWindow(preview, initialStep, capturePath);
            MainWindow = win;
            win.Show();
        }
    }
}
