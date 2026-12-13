using System;
using System.Windows;

namespace ZeroBuilder.Setup
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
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
