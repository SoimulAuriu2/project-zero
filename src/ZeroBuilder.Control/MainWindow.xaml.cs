using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ZeroBuilder.Control
{
    public partial class MainWindow : Window
    {
        private ReleaseCheckResult? _latestRelease;
        private List<TweakItem> _tweaks = new List<TweakItem>();
        private List<StarterAppChoice> _apps = new List<StarterAppChoice>();

        public MainWindow()
        {
            InitializeComponent();
            RefreshInstalledState();
            _tweaks = ControlEngine.LoadLiveTweaks();
            ListTweaks.ItemsSource = _tweaks;
            _apps = ControlEngine.GetStarterApps();
            ListStarterApps.ItemsSource = _apps;
            ChkIconSyncTask.IsChecked = ControlEngine.IsIconSyncTaskInstalled();
        }

        private void RefreshInstalledState()
        {
            var st = ControlEngine.DetectInstalledState();
            TxtSidebarVersion.Text = st.Version == "Not installed" ? "Not detected" : "v" + st.Version;
            TxtCurrentVersionHeading.Text = st.IsLegacyDetected
                ? $"Installed: v{st.Version} (legacy build — ready for in-place upgrade)"
                : $"Installed: {TxtSidebarVersion.Text}";
            TxtCurrentVersionDetail.Text =
                $"Icon pack: {st.IconPack} ({st.IconFileCount} .ico files) · Finish: {st.IconTintHex}";
        }

        private void Nav_Changed(object sender, RoutedEventArgs e)
        {
            if (PanelUpdates == null) return;
            PanelUpdates.Visibility = NavUpdates.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PanelIcons.Visibility = NavIcons.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PanelTweaks.Visibility = NavTweaks.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PanelRecovery.Visibility = NavRecovery.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            BtnCheckUpdates.IsEnabled = false;
            TxtStatus.Text = "Checking GitHub releases...";
            var res = await ControlEngine.CheckLatestReleaseAsync();
            BtnCheckUpdates.IsEnabled = true;

            if (!res.Succeeded)
            {
                TxtUpdateTitle.Text = "Could not check for updates.";
                TxtUpdateNotes.Text = res.ErrorMessage;
                TxtStatus.Text = "Update check failed.";
                return;
            }

            _latestRelease = res;
            TxtUpdateTitle.Text = res.IsUpdateAvailable
                ? $"Update available: v{res.LatestVersion}"
                : $"You are up to date (v{res.LatestVersion})";
            TxtUpdateNotes.Text = string.IsNullOrWhiteSpace(res.ReleaseNotes)
                ? "Verified via SHA256SUMS.txt. Personal files and installed apps stay untouched."
                : res.ReleaseNotes;
            BtnApplyUpdate.IsEnabled = !string.IsNullOrWhiteSpace(res.UpdatePackUrl);
            TxtStatus.Text = res.IsUpdateAvailable ? $"v{res.LatestVersion} ready to install." : "Already on latest release.";
        }

        private async void BtnApplyUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_latestRelease == null) return;
            BtnApplyUpdate.IsEnabled = false;
            UpdateProgress.Visibility = Visibility.Visible;
            UpdateProgress.Value = 5;

            var (ok, msg) = await ControlEngine.ApplyGitHubUpdateAsync(_latestRelease, (pct, status) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    UpdateProgress.Value = pct;
                    TxtStatus.Text = status;
                }));
            });

            TxtStatus.Text = msg;
            RefreshInstalledState();
            ChkIconSyncTask.IsChecked = ControlEngine.IsIconSyncTaskInstalled();
            MessageBox.Show(msg, "Project Zero Control", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            BtnApplyUpdate.IsEnabled = !ok;
        }

        private void BtnOpenRelease_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string url = !string.IsNullOrWhiteSpace(_latestRelease?.ReleaseUrl)
                    ? _latestRelease!.ReleaseUrl
                    : "https://github.com/SoimulAuriu2/project-zero/releases";
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        private void ChkIconSyncTask_Click(object sender, RoutedEventArgs e)
        {
            bool enable = ChkIconSyncTask.IsChecked == true;
            ControlEngine.InstallIconSyncTask(enable);
            TxtStatus.Text = enable
                ? "Update-resilient icon sync task enabled."
                : "Update-resilient icon sync task removed.";
        }

        private void BtnSyncIcons_Click(object sender, RoutedEventArgs e)
        {
            TxtStatus.Text = "Syncing icons and rebuilding cache...";
            ControlEngine.SyncIcons(rebuildCache: true, restartExplorer: true);
            TxtStatus.Text = "All 46 Project Zero icons synced and icon cache rebuilt.";
        }

        private void BtnRestoreIcons_Click(object sender, RoutedEventArgs e)
        {
            ControlEngine.RestoreStockIcons();
            ChkIconSyncTask.IsChecked = false;
            RefreshInstalledState();
            TxtStatus.Text = "Restored stock Windows 11 icons.";
        }

        private void BtnTintPreset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string hex)
            {
                TxtStatus.Text = $"Applying icon finish {hex}...";
                ControlEngine.ApplyIconTintAndSync(hex);
                RefreshInstalledState();
                TxtStatus.Text = $"Applied icon finish {hex} across system icons.";
            }
        }

        private void TweakToggle_Click(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox cb && cb.Tag is string id)
            {
                bool enable = cb.IsChecked == true;
                ControlEngine.ApplyTweak(id, enable);
                TxtStatus.Text = $"{id} set to {(enable ? "ON" : "OFF")}.";
            }
        }

        private async void BtnInstallApps_Click(object sender, RoutedEventArgs e)
        {
            var selected = _apps.Where(a => a.IsSelected).Select(a => a.Id).ToList();
            if (selected.Count == 0)
            {
                TxtStatus.Text = "Select at least one app first.";
                return;
            }
            string res = await ControlEngine.InstallWingetAppsAsync(selected, m => Dispatcher.BeginInvoke(new Action(() => TxtStatus.Text = m)));
            TxtStatus.Text = res;
            MessageBox.Show(res, "Project Zero Control", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private async void BtnRepairSettings_Click(object sender, RoutedEventArgs e)
        {
            TxtStatus.Text = "Repairing Settings app...";
            string msg = await ControlEngine.RepairSettingsAppAsync();
            TxtStatus.Text = msg;
            MessageBox.Show(msg, "Project Zero Control", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnRestoreAll_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Restore all Project Zero icons and optional policies back to stock Windows defaults?", "Confirm Restore", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            ControlEngine.RestoreAllDefaults();
            _tweaks = ControlEngine.LoadLiveTweaks();
            ListTweaks.ItemsSource = _tweaks;
            ChkIconSyncTask.IsChecked = false;
            RefreshInstalledState();
            TxtStatus.Text = "Restored stock Windows 11 icons and policies.";
        }

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(ControlEngine.InstallDir);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ControlEngine.InstallDir}\"") { UseShellExecute = true });
            }
            catch { }
        }

        private void BtnOpenLogs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string logDir = @"C:\Windows\Setup\Scripts";
                Directory.CreateDirectory(logDir);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{logDir}\"") { UseShellExecute = true });
            }
            catch { }
        }
    }
}
