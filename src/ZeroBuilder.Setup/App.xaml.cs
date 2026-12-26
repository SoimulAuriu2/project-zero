using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ZeroBuilder.Setup
{
    public partial class App : Application
    {
        private bool _previewMode;
        private Mutex? _wingetInstanceMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            // Force software WPF compositing so ProjectZeroSetup never stalls or renders
            // black on basic virtual display adapters before GPU drivers are installed.
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

            bool finishFirstLogon = false;
            bool installApps = false;
            bool probeWua = false;
            bool preview = false;
            bool walkthrough = false;
            bool forceOnlineOobe = false;
            int initialStep = -1;
            string? capturePath = null;
            int? previewWidth = null;
            int? previewHeight = null;

            foreach (var raw in e.Args)
            {
                if (raw.Equals("--finish-first-logon", StringComparison.OrdinalIgnoreCase))
                {
                    finishFirstLogon = true;
                }
                else if (raw.Equals("--install-apps", StringComparison.OrdinalIgnoreCase))
                {
                    installApps = true;
                }
                else if (raw.Equals("--probe-wua", StringComparison.OrdinalIgnoreCase))
                {
                    probeWua = true;
                }
                else if (raw.Equals("--preview", StringComparison.OrdinalIgnoreCase) ||
                    raw.Equals("-preview", StringComparison.OrdinalIgnoreCase))
                {
                    preview = true;
                }
                else if (raw.Equals("--walkthrough", StringComparison.OrdinalIgnoreCase))
                {
                    walkthrough = true;
                }
                else if (raw.Equals("--online-oobe", StringComparison.OrdinalIgnoreCase))
                {
                    forceOnlineOobe = true;
                }
                else if (raw.StartsWith("--step=", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(raw.Substring(7), out initialStep);
                }
                else if (raw.StartsWith("--capture=", StringComparison.OrdinalIgnoreCase))
                {
                    capturePath = raw.Substring(10).Trim('"');
                }
                else if (raw.StartsWith("--w=", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(raw.Substring(4), out int w) && w >= 640) previewWidth = w;
                }
                else if (raw.StartsWith("--h=", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(raw.Substring(4), out int h) && h >= 480) previewHeight = h;
                }
            }

            if (probeWua)
            {
                bool ok = SetupExecutor.ProbeWuaSearchSupport(out var err);
                Console.WriteLine(ok ? "WUA_PROBE_OK" : "WUA_PROBE_ERR=" + err);
                Shutdown(ok ? 0 : 2);
                return;
            }

            if (finishFirstLogon)
            {
                _previewMode = true;
                SetupExecutor.RunFinishFirstLogon();
                Shutdown(0);
                return;
            }

            if (installApps)
            {
                if (!preview)
                {
                    bool createdNew;
                    _wingetInstanceMutex = new Mutex(true, @"Local\ProjectZero_WingetInstall", out createdNew);
                    if (!createdNew)
                    {
                        _wingetInstanceMutex.Dispose();
                        _wingetInstanceMutex = null;
                        Shutdown(0);
                        return;
                    }
                }

                _previewMode = true;
                var appIds = preview
                    ? new System.Collections.Generic.List<string> { "Brave.Brave", "7zip.7zip" }
                    : SetupExecutor.LoadQueuedWingetApps();
                if (appIds.Count == 0)
                {
                    Shutdown(0);
                    return;
                }

                DispatcherUnhandledException += OnDispatcherUnhandledException;
                base.OnStartup(e);
                var appsWin = new WingetInstallWindow(preview, appIds);
                MainWindow = appsWin;
                appsWin.Show();
                return;
            }

            _previewMode = preview;
            if (!preview)
            {
                if (SetupExecutor.IsSetupAlreadyCompleted())
                {
                    SetupExecutor.ClearStage2ResumeGuard();
                    SetupExecutor.EnsureExplorerShellRestored();
                    SetupExecutor.RestartExplorer();
                    Shutdown(0);
                    return;
                }

                // Guard against unexpected power loss or VM shutdown mid-Stage 2 before one-shot FirstLogonCommands completes
                SetupExecutor.RegisterStage2ResumeGuard();

                // Suspend Explorer cleanly via AutoRestartShell=0 while elevated FirstLogonCommands setup runs
                SetupExecutor.SuspendExplorerForSetup();
            }

            DispatcherUnhandledException += OnDispatcherUnhandledException;

            base.OnStartup(e);

            var win = new MainWindow(preview, initialStep, capturePath, previewWidth, previewHeight, walkthrough, forceOnlineOobe);
            MainWindow = win;
            win.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _wingetInstanceMutex?.ReleaseMutex(); } catch { }
            try { _wingetInstanceMutex?.Dispose(); } catch { }
            _wingetInstanceMutex = null;
            if (!_previewMode)
            {
                SetupExecutor.EnsureExplorerShellRestored();
                var explorers = System.Diagnostics.Process.GetProcessesByName("explorer");
                int explorerCount = explorers.Length;
                foreach (var p in explorers) { try { p.Dispose(); } catch { } }
                if (explorerCount == 0)
                {
                    SetupExecutor.RestartExplorer();
                }
            }
            base.OnExit(e);
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(@"C:\Windows\Setup\Scripts");
                File.AppendAllText(
                    @"C:\Windows\Setup\Scripts\ProjectZero-Apply.log",
                    $"[{DateTime.Now:HH:mm:ss}] FATAL UI: {e.Exception}{Environment.NewLine}");
            }
            catch { }

            if (!_previewMode)
            {
                SetupExecutor.EnsureExplorerShellRestored();
                SetupExecutor.RestartExplorer();
            }

            e.Handled = true;
            try
            {
                if (!_previewMode)
                {
                    MessageBox.Show(
                        "Project Zero Setup encountered an unexpected error and started Windows Explorer.\n\n" + e.Exception.Message,
                        "Project Zero Setup",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                Shutdown(1);
            }
            catch { }
        }
    }
}
