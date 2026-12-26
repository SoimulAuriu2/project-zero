using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ZeroBuilder.Control
{
    public sealed class IconPreviewEntry
    {
        public IconPreviewEntry(ImageSource image, string label) { Image = image; Label = label; }
        public ImageSource Image { get; }
        public string Label { get; }
    }

    public sealed class PendingChangeItem
    {
        public PendingChangeItem(string key, string kind, string category, string title, string fromState, string toState)
        {
            Key = key;
            Kind = kind;
            Category = category;
            Title = title;
            FromState = fromState;
            ToState = toState;
        }

        public string Key { get; }
        public string Kind { get; }
        public string Category { get; }
        public string Title { get; }
        public string FromState { get; }
        public string ToState { get; }
    }

    public partial class MainWindow : Window
    {
        private static readonly HashSet<string> ShellRestartTweaks = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "file-ext", "hidden-files", "launch-this-pc", "classic-menu", "end-task", "hide-widgets", "taskbar-left", "dark-mode",
            "compact-explorer", "hide-taskbar-search", "hide-task-view", "disable-transparency"
        };

        private static readonly (string File, string Label)[] PreviewIcons =
        {
            ("this-pc.ico", "This PC"),
            ("explorer.ico", "Explorer"),
            ("folder.ico", "Folder"),
            ("drive-os.ico", "OS Drive"),
            ("drive-usb.ico", "USB"),
            ("control-panel.ico", "Control"),
            ("settings.ico", "Settings"),
            ("edge.ico", "Edge")
        };

        private static readonly Brush EmeraldBrush = FreezeBrush(0x34, 0xD3, 0x99);
        private static readonly Brush AmberBrush = FreezeBrush(0xFB, 0xBF, 0x24);
        private static readonly Brush RoseBrush = FreezeBrush(0xFB, 0x71, 0x85);
        private static readonly Brush SapphireBrush = FreezeBrush(0x3B, 0x82, 0xF6);
        private static readonly Brush MutedInkBrush = FreezeBrush(0x94, 0xA3, 0xB8);
        private static readonly Brush DefaultFinishBrush = FreezeBrush(0x5C, 0x6A, 0x8C);
        private static readonly Brush EmeraldBgBrush = FreezeBrush(0x12, 0x2B, 0x23);
        private static readonly Brush AmberBgBrush = FreezeBrush(0x2E, 0x24, 0x11);
        private static readonly Brush RoseBgBrush = FreezeBrush(0x2D, 0x17, 0x1F);
        private static readonly Brush SapphireBgBrush = FreezeBrush(0x14, 0x20, 0x36);

        private ReleaseCheckResult? _latestRelease;
        private bool _appliedLatestUpdate;
        private List<TweakItem> _allTweaks = new List<TweakItem>();
        private Dictionary<string, bool> _originalTweakStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private bool _originalIconSyncTask;
        private bool _stagedIconSyncTask;
        private string _originalIconTintHex = "Default";
        private string _stagedIconTintHex = "Default";
        private List<(string Label, byte[] Bytes)> _rawPreviewIcons = new List<(string Label, byte[] Bytes)>();
        private int _previewRenderVersion;
        private int _totalInstalledIconCount;
        private bool _isApplyingReview;
        private List<StarterAppChoice> _apps = new List<StarterAppChoice>();
        private readonly DispatcherTimer _toastTimer;
        private int _currentNavIndex;
        private bool _suppressTintEvent;
        private bool _isFullscreen;
        private WindowState _prevWindowState = WindowState.Normal;
        private Rect _prevBounds;

        public MainWindow()
        {
            InitializeComponent();
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer.Stop();
                MotionHelper.AnimateToastOut(ToastBanner, () => { });
            };

            StateChanged += (_, _) => UpdateMaximizeGlyph();

            RefreshInstalledState();
            _originalIconTintHex = NormalizeTintHex(ControlEngine.DetectInstalledState().IconTintHex);
            _stagedIconTintHex = _originalIconTintHex;

            _allTweaks = ControlEngine.LoadLiveTweaks();
            _originalTweakStates = _allTweaks.ToDictionary(t => t.Id, t => t.IsEnabled, StringComparer.OrdinalIgnoreCase);
            ApplyTweakFilter();

            _apps = ControlEngine.GetStarterApps();
            ListStarterApps.ItemsSource = _apps;
            UpdateAppsSummary();

            UpdateSyncMetric();
            RefreshPendingChanges();

            Loaded += MainWindow_Loaded;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            _ = Task.Run(() => ControlEngine.CleanupOldSelfUpdateBinary());
            await LoadIconPreviewsAsync();
            bool syncInstalled = await Task.Run(() => ControlEngine.IsIconSyncTaskInstalled());
            _originalIconSyncTask = syncInstalled;
            _stagedIconSyncTask = syncInstalled;
            ChkIconSyncTask.IsChecked = syncInstalled;
            UpdateSyncMetric();
            await RefreshInstalledAppsAsync();
            RefreshPendingChanges();
            await CheckUpdatesCoreAsync(showToast: false);
        }

        private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        // ---- Window Chrome & F11 Fullscreen ----
        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            if (_isFullscreen) ToggleFullscreen();
            else WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F11)
            {
                e.Handled = true;
                ToggleFullscreen();
            }
        }

        private void ToggleFullscreen()
        {
            if (!_isFullscreen)
            {
                _prevWindowState = WindowState;
                _prevBounds = new Rect(Left, Top, Width, Height);
                WindowState = WindowState.Maximized;
                _isFullscreen = true;
            }
            else
            {
                WindowState = WindowState.Normal;
                var area = SystemParameters.WorkArea;
                double targetW = Math.Min(_prevBounds.Width > 0 ? _prevBounds.Width : 1040, area.Width - 24);
                double targetH = Math.Min(_prevBounds.Height > 0 ? _prevBounds.Height : 680, area.Height - 24);
                Width = targetW;
                Height = targetH;
                Left = area.Left + (area.Width - targetW) / 2.0;
                Top = area.Top + (area.Height - targetH) / 2.0;
                _isFullscreen = false;
                if (_prevWindowState == WindowState.Normal) UpdateMaximizeGlyph();
            }
            UpdateMaximizeGlyph();
        }

        private void UpdateMaximizeGlyph()
        {
            if (MaxGlyph == null || RestoreGlyph == null) return;
            bool maximized = WindowState == WindowState.Maximized;
            MaxGlyph.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
            RestoreGlyph.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- Navigation with Gliding Indicator & Directional View Enter ----
        private void Nav_Changed(object sender, RoutedEventArgs e)
        {
            if (PanelUpdates == null) return;

            int nextIdx = NavUpdates.IsChecked == true ? 0
                : NavIcons.IsChecked == true ? 1
                : NavTweaks.IsChecked == true ? 2
                : NavRecovery.IsChecked == true ? 3
                : 4;

            int direction = nextIdx >= _currentNavIndex ? 1 : -1;
            _currentNavIndex = nextIdx;

            MotionHelper.AnimateIndicatorSlide(NavIndicatorTransform, nextIdx * 42.0);

            FrameworkElement target = nextIdx switch
            {
                0 => PanelUpdates,
                1 => PanelIcons,
                2 => PanelTweaks,
                3 => PanelRecovery,
                _ => PanelReview
            };

            PanelUpdates.Visibility = nextIdx == 0 ? Visibility.Visible : Visibility.Collapsed;
            PanelIcons.Visibility = nextIdx == 1 ? Visibility.Visible : Visibility.Collapsed;
            PanelTweaks.Visibility = nextIdx == 2 ? Visibility.Visible : Visibility.Collapsed;
            PanelRecovery.Visibility = nextIdx == 3 ? Visibility.Visible : Visibility.Collapsed;
            PanelReview.Visibility = nextIdx == 4 ? Visibility.Visible : Visibility.Collapsed;

            MotionHelper.AnimateViewEnter(target, direction);
        }

        private void BtnJumpToReview_Click(object sender, RoutedEventArgs e) => NavReview.IsChecked = true;

        private void SidebarBuildCard_Click(object sender, MouseButtonEventArgs e) => NavUpdates.IsChecked = true;

        private static string NormalizeTintHex(string? hex) =>
            string.IsNullOrWhiteSpace(hex) || hex!.Trim().Equals("Default", StringComparison.OrdinalIgnoreCase)
                ? "Default"
                : hex!.Trim();

        private static string FormatTintLabel(string hex)
        {
            string norm = NormalizeTintHex(hex);
            return norm.ToUpperInvariant() switch
            {
                "DEFAULT" => "Original Titanium-Slate",
                "#737373" => "Monochrome Graphite",
                "#8B5CF6" => "Anodized Violet",
                "#EF4444" => "Crimson Slate",
                "#10B981" => "Emerald",
                "#F59E0B" => "Warm Amber",
                "#EC4899" => "Rose",
                "#06B6D4" => "Glacier Cyan",
                _ => $"Finish {norm}"
            };
        }

        private static Brush ResolveFinishBrush(string hex)
        {
            string norm = NormalizeTintHex(hex);
            if (string.Equals(norm, "Default", StringComparison.OrdinalIgnoreCase))
                return DefaultFinishBrush;
            try
            {
                var col = (Color)ColorConverter.ConvertFromString(norm);
                var br = new SolidColorBrush(col);
                br.Freeze();
                return br;
            }
            catch
            {
                return DefaultFinishBrush;
            }
        }

        private void UpdateFinishBadges()
        {
            if (TxtCurrentFinish == null || TxtPreviewFinish == null) return;
            string currentLabel = FormatTintLabel(_originalIconTintHex);
            string previewLabel = FormatTintLabel(_stagedIconTintHex);
            bool tintStaged = !string.Equals(_stagedIconTintHex, _originalIconTintHex, StringComparison.OrdinalIgnoreCase);

            DotCurrentFinish.Fill = ResolveFinishBrush(_originalIconTintHex);
            TxtCurrentFinish.Text = currentLabel;

            DotPreviewFinish.Fill = ResolveFinishBrush(_stagedIconTintHex);
            TxtPreviewFinish.Text = tintStaged ? $"{previewLabel} (staged)" : previewLabel;
            TxtPreviewFinish.Foreground = tintStaged ? SapphireBrush : MutedInkBrush;

            if (tintStaged)
            {
                BadgePreviewFinish.Background = SapphireBgBrush;
                BadgePreviewFinish.BorderBrush = SapphireBrush;
            }
            else
            {
                BadgePreviewFinish.SetResourceReference(Border.BackgroundProperty, "InputBrush");
                BadgePreviewFinish.SetResourceReference(Border.BorderBrushProperty, "BorderHairlineBrush");
            }

            TxtSelectedFinish.Text = tintStaged ? $"{previewLabel} (staged)" : previewLabel;
        }

        // ---- State & Metrics ----
        private void RefreshInstalledState()
        {
            var st = ControlEngine.DetectInstalledState();
            string verText = st.Version == "Not installed" ? "Not detected" : "v" + st.Version;

            TxtTitleVersion.Text = "v" + ControlEngine.CurrentAppVersion;
            TxtSidebarVersion.Text = verText;
            TxtMetricVersion.Text = verText;
            TxtMetricMode.Text = st.IsLegacyDetected ? "Legacy build (upgrade ready)" : (st.Version == "Not installed" ? "Standalone mode" : "Current schema");
            TxtSidebarSub.Text = st.IconFileCount > 0 ? $"{st.IconFileCount} icons · {st.IconTintHex}" : "No custom icons yet";
            TxtMetricIcons.Text = $"{st.IconFileCount} icons";
            TxtMetricTint.Text = FormatTintLabel(st.IconTintHex);

            if (_latestRelease == null && !_appliedLatestUpdate)
            {
                SidebarDot.Fill = st.IsLegacyDetected ? AmberBrush : (st.Version == "Not installed" ? SapphireBrush : EmeraldBrush);
            }

            TxtCurrentVersionDetail.Text = st.IsLegacyDetected
                ? $"Detected legacy Project Zero v{st.Version}. Click Check GitHub and Update now to upgrade cleanly without losing files or apps."
                : $"Icon pack: {st.IconPack} ({st.IconFileCount} .ico files). Personal files and installed apps stay untouched during updates.";

            SyncTintSwatchSelection(_stagedIconTintHex);
            UpdateFinishBadges();
        }

        private void SyncTintSwatchSelection(string? hex)
        {
            _suppressTintEvent = true;
            try
            {
                string target = string.IsNullOrWhiteSpace(hex) ? "Default" : hex!.Trim();
                // RadioButtons live in the Icons tab swatch row
                foreach (var rb in FindVisualChildren<RadioButton>(PanelIcons))
                {
                    if (rb.Tag is string t)
                    {
                        rb.IsChecked = string.Equals(t, target, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            finally
            {
                _suppressTintEvent = false;
            }
        }

        private void UpdateSyncMetric()
        {
            bool active = ChkIconSyncTask.IsChecked == true;
            TxtMetricSync.Text = active ? "Active" : "Off";
            TxtMetricSync.Foreground = active ? EmeraldBrush : AmberBrush;
        }

        private async Task LoadIconPreviewsAsync()
        {
            var (rawList, total) = await Task.Run(() =>
            {
                var raws = new List<(string Label, byte[] Bytes)>();
                int count = 0;
                if (Directory.Exists(ControlEngine.IconsDir))
                {
                    count = Directory.GetFiles(ControlEngine.IconsDir, "*.ico").Length;
                    string sourceDir = Directory.Exists(ControlEngine.IconsOriginalDir) && Directory.GetFiles(ControlEngine.IconsOriginalDir, "*.ico").Length > 0
                        ? ControlEngine.IconsOriginalDir
                        : ControlEngine.IconsDir;

                    foreach (var (file, label) in PreviewIcons)
                    {
                        string path = Path.Combine(sourceDir, file);
                        if (!File.Exists(path))
                        {
                            string fallback = Path.Combine(ControlEngine.IconsDir, file);
                            if (!File.Exists(fallback)) continue;
                            path = fallback;
                        }
                        try
                        {
                            raws.Add((label, File.ReadAllBytes(path)));
                        }
                        catch { }
                    }
                }
                return (raws, count);
            });

            _rawPreviewIcons = rawList;
            _totalInstalledIconCount = total;
            UpdateFinishBadges();
            await RenderIconPreviewsForTintAsync(_stagedIconTintHex);
        }

        private async Task RenderIconPreviewsForTintAsync(string tintHex)
        {
            int myVersion = ++_previewRenderVersion;
            var snapshot = _rawPreviewIcons.ToList();
            int total = _totalInstalledIconCount;

            if (snapshot.Count == 0)
            {
                ListIconPreviews.ItemsSource = Array.Empty<IconPreviewEntry>();
                TxtNoIconsHint.Visibility = Visibility.Visible;
                TxtIconPreviewCount.Text = total > 0 ? $"{total} .ico files installed" : "Not installed yet";
                return;
            }

            var rendered = await Task.Run(() =>
            {
                var list = new List<IconPreviewEntry>();
                foreach (var (label, rawBytes) in snapshot)
                {
                    try
                    {
                        byte[] tinted = ControlEngine.RenderPreviewIconBytes(rawBytes, tintHex);
                        using (var ms = new MemoryStream(tinted))
                        {
                            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                            BitmapSource best = dec.Frames.OrderByDescending(f => f.PixelWidth).First();
                            best.Freeze();
                            list.Add(new IconPreviewEntry(best, label));
                        }
                    }
                    catch { }
                }
                return list;
            });

            if (myVersion != _previewRenderVersion) return;
            ListIconPreviews.ItemsSource = rendered;
            TxtNoIconsHint.Visibility = rendered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtIconPreviewCount.Text = total > 0 ? $"{total} .ico files installed" : "Not installed yet";
        }

        // ---- Toast Helper ----
        private void ShowToast(string message, Brush? dotColor = null)
        {
            TxtStatus.Text = message;
            TxtToastMessage.Text = message;
            ToastDot.Fill = dotColor ?? EmeraldBrush;
            _toastTimer.Stop();
            MotionHelper.AnimateToastIn(ToastBanner);
            _toastTimer.Start();
        }

        // ---- Updates Tab ----
        private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            await CheckUpdatesCoreAsync(showToast: true);
        }

        private async Task CheckUpdatesCoreAsync(bool showToast)
        {
            BtnCheckUpdates.IsEnabled = false;
            TxtUpdateBadge.Text = "CHECKING...";
            TxtSidebarUpdateStatus.Text = "Checking GitHub...";
            TxtSidebarUpdateStatus.Foreground = MutedInkBrush;
            if (showToast) TxtStatus.Text = "Checking GitHub releases...";

            var res = await ControlEngine.CheckLatestReleaseAsync();
            BtnCheckUpdates.IsEnabled = true;
            ApplyReleaseCheckToUi(res, showToast);
        }

        private void ApplyReleaseCheckToUi(ReleaseCheckResult res, bool showToast)
        {
            if (!res.Succeeded)
            {
                TxtUpdateBadge.Text = "OFFLINE";
                TxtUpdateBadge.Foreground = RoseBrush;
                BadgeUpdateState.Background = RoseBgBrush;
                BadgeUpdateState.BorderBrush = RoseBrush;
                TxtUpdateTitle.Text = "Could not reach GitHub releases.";
                TxtUpdateNotes.Text = res.ErrorMessage;
                BtnApplyUpdate.IsEnabled = false;
                BtnApplyUpdate.Content = "Update unavailable";

                SidebarDot.Fill = RoseBrush;
                TxtSidebarUpdateStatus.Text = "Offline — couldn't check";
                TxtSidebarUpdateStatus.Foreground = RoseBrush;
                DotUpdatesNav.Visibility = Visibility.Collapsed;

                if (showToast) ShowToast("Update check failed — check internet connection.", RoseBrush);
                return;
            }

            _latestRelease = res;
            _appliedLatestUpdate = false;

            if (res.IsUpdateAvailable)
            {
                TxtUpdateBadge.Text = "UPDATE AVAILABLE";
                TxtUpdateBadge.Foreground = AmberBrush;
                BadgeUpdateState.Background = AmberBgBrush;
                BadgeUpdateState.BorderBrush = AmberBrush;
                TxtUpdateTitle.Text = $"Project Zero v{res.LatestVersion} is ready to install.";

                bool canApply = !string.IsNullOrWhiteSpace(res.UpdatePackUrl);
                BtnApplyUpdate.IsEnabled = canApply;
                BtnApplyUpdate.Content = canApply
                    ? $"Update to v{res.LatestVersion} (keep all data & apps)"
                    : "Update pack missing in release";

                SidebarDot.Fill = AmberBrush;
                TxtSidebarUpdateStatus.Text = $"Update available: v{res.LatestVersion}";
                TxtSidebarUpdateStatus.Foreground = AmberBrush;
                DotUpdatesNav.Visibility = Visibility.Visible;
            }
            else
            {
                TxtUpdateBadge.Text = "UP TO DATE";
                TxtUpdateBadge.Foreground = EmeraldBrush;
                BadgeUpdateState.Background = EmeraldBgBrush;
                BadgeUpdateState.BorderBrush = EmeraldBrush;
                TxtUpdateTitle.Text = $"You are on the latest release (v{res.LatestVersion}).";

                BtnApplyUpdate.IsEnabled = false;
                BtnApplyUpdate.Content = "Already up to date";

                SidebarDot.Fill = EmeraldBrush;
                TxtSidebarUpdateStatus.Text = "Up to date";
                TxtSidebarUpdateStatus.Foreground = EmeraldBrush;
                DotUpdatesNav.Visibility = Visibility.Collapsed;
            }

            TxtUpdateNotes.Text = string.IsNullOrWhiteSpace(res.ReleaseNotes)
                ? "Verified via SHA256SUMS.txt. Personal files and installed apps stay untouched."
                : res.ReleaseNotes;

            if (showToast)
            {
                ShowToast(
                    res.IsUpdateAvailable ? $"Update v{res.LatestVersion} available." : "Already up to date.",
                    res.IsUpdateAvailable ? AmberBrush : EmeraldBrush);
            }
        }

        private async void BtnApplyUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_latestRelease == null || !_latestRelease.IsUpdateAvailable || _appliedLatestUpdate) return;
            BtnApplyUpdate.IsEnabled = false;
            BtnCheckUpdates.IsEnabled = false;
            UpdateProgressRow.Visibility = Visibility.Visible;
            MotionHelper.AnimateScaleProgress(UpdateProgressScale, 0.05);

            var (ok, msg) = await ControlEngine.ApplyGitHubUpdateAsync(_latestRelease, (pct, status) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    TxtUpdateProgressLabel.Text = status;
                    TxtUpdateProgressPct.Text = $"{pct}%";
                    MotionHelper.AnimateScaleProgress(UpdateProgressScale, pct / 100.0);
                    TxtStatus.Text = status;
                }));
            });

            if (ok)
            {
                _appliedLatestUpdate = true;
                TxtUpdateBadge.Text = "UP TO DATE";
                TxtUpdateBadge.Foreground = EmeraldBrush;
                BadgeUpdateState.Background = EmeraldBgBrush;
                BadgeUpdateState.BorderBrush = EmeraldBrush;
                TxtUpdateTitle.Text = $"You are on the latest release (v{_latestRelease.LatestVersion}).";
                BtnApplyUpdate.IsEnabled = false;
                BtnApplyUpdate.Content = "Already up to date";
                if (File.Exists(Path.Combine(ControlEngine.InstallDir, "ProjectZeroControl.exe")))
                {
                    BtnRestartControl.Visibility = Visibility.Visible;
                }

                SidebarDot.Fill = EmeraldBrush;
                TxtSidebarUpdateStatus.Text = "Up to date";
                TxtSidebarUpdateStatus.Foreground = EmeraldBrush;
                DotUpdatesNav.Visibility = Visibility.Collapsed;
            }
            else
            {
                BtnApplyUpdate.IsEnabled = _latestRelease.IsUpdateAvailable && !string.IsNullOrWhiteSpace(_latestRelease.UpdatePackUrl);
            }

            _originalIconTintHex = NormalizeTintHex(ControlEngine.DetectInstalledState().IconTintHex);
            _stagedIconTintHex = _originalIconTintHex;
            RefreshInstalledState();
            await LoadIconPreviewsAsync();
            bool syncInstalled = await Task.Run(() => ControlEngine.IsIconSyncTaskInstalled());
            _originalIconSyncTask = syncInstalled;
            _stagedIconSyncTask = syncInstalled;
            ChkIconSyncTask.IsChecked = syncInstalled;
            UpdateSyncMetric();
            RefreshPendingChanges();
            BtnCheckUpdates.IsEnabled = true;
            ShowToast(msg, ok ? EmeraldBrush : RoseBrush);
        }

        private void BtnRestartControl_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string exe = Path.Combine(ControlEngine.InstallDir, "ProjectZeroControl.exe");
                if (File.Exists(exe))
                {
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                    Application.Current.Shutdown();
                }
            }
            catch (Exception ex)
            {
                ShowToast("Could not relaunch Control: " + ex.Message, RoseBrush);
            }
        }

        private void BtnOpenRelease_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string url = ControlEngine.IsTrustedReleasePageUrl(_latestRelease?.ReleaseUrl)
                    ? _latestRelease!.ReleaseUrl
                    : "https://github.com/SoimulAuriu2/project-zero/releases";
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        // ---- Icons Tab ----
        private void ChkIconSyncTask_Click(object sender, RoutedEventArgs e)
        {
            _stagedIconSyncTask = ChkIconSyncTask.IsChecked == true;
            UpdateSyncMetric();
            RefreshPendingChanges();
            bool changed = _stagedIconSyncTask != _originalIconSyncTask;
            ShowToast(changed
                ? $"Icon sync task staged ({(_stagedIconSyncTask ? "enabled" : "off")}). Open Review & apply."
                : "Icon sync task matches current system state.",
                changed ? SapphireBrush : EmeraldBrush);
        }

        private async void BtnSyncIcons_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn != null) btn.IsEnabled = false;
            try
            {
                bool synced = await Task.Run(() => ControlEngine.SyncIcons(rebuildCache: true, restartExplorer: true));
                await LoadIconPreviewsAsync();
                ShowToast(
                    synced ? $"{_totalInstalledIconCount} icons synced and icon cache rebuilt." : "No custom icons found yet. Run an update from the Updates tab first.",
                    synced ? EmeraldBrush : AmberBrush);
            }
            finally
            {
                if (btn != null) btn.IsEnabled = true;
            }
        }

        private async void BtnRestoreIcons_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn != null) btn.IsEnabled = false;
            try
            {
                await Task.Run(() => ControlEngine.RestoreStockIcons());
                _originalIconSyncTask = false;
                _stagedIconSyncTask = false;
                _originalIconTintHex = "Default";
                _stagedIconTintHex = "Default";
                ChkIconSyncTask.IsChecked = false;
                UpdateSyncMetric();
                RefreshInstalledState();
                await LoadIconPreviewsAsync();
                RefreshPendingChanges();
                ShowToast("Restored stock Windows 11 icons.", AmberBrush);
            }
            finally
            {
                if (btn != null) btn.IsEnabled = true;
            }
        }

        private void TintSwatch_Checked(object sender, RoutedEventArgs e)
        {
            if (_suppressTintEvent) return;
            if (sender is RadioButton rb && rb.Tag is string hex)
            {
                _stagedIconTintHex = NormalizeTintHex(hex);
                UpdateFinishBadges();
                _ = RenderIconPreviewsForTintAsync(_stagedIconTintHex);
                RefreshPendingChanges();
                bool changed = !string.Equals(_stagedIconTintHex, _originalIconTintHex, StringComparison.OrdinalIgnoreCase);
                ShowToast(changed
                    ? $"Previewing {FormatTintLabel(_stagedIconTintHex)}. Open Review & apply to save."
                    : "Icon finish matches current system state.",
                    changed ? SapphireBrush : EmeraldBrush);
            }
        }

        // ---- Tweaks & Privacy Tab ----
        private void ApplyTweakFilter()
        {
            string query = (TxtTweakSearch?.Text ?? string.Empty).Trim();
            string cat = FilterAppearance?.IsChecked == true ? "Appearance & Explorer"
                : FilterPrivacy?.IsChecked == true ? "Privacy & Edge"
                : FilterPower?.IsChecked == true ? "Power & Performance"
                : string.Empty;

            var filtered = _allTweaks.Where(t =>
                (string.IsNullOrEmpty(cat) || string.Equals(t.Category, cat, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrEmpty(query) ||
                 t.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 t.Description.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();

            if (ListTweaks != null) ListTweaks.ItemsSource = filtered;
            if (TxtTweaksActiveCount != null)
            {
                int active = _allTweaks.Count(t => t.IsEnabled);
                TxtTweaksActiveCount.Text = $"{active} / {_allTweaks.Count} active";
            }
        }

        private void TweakFilter_Changed(object sender, RoutedEventArgs e) => ApplyTweakFilter();
        private void TxtTweakSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyTweakFilter();

        private void TweakToggle_Click(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox cb && cb.Tag is string id)
            {
                bool enable = cb.IsChecked == true;
                var item = _allTweaks.FirstOrDefault(t => t.Id == id);
                int active = _allTweaks.Count(t => t.IsEnabled);
                TxtTweaksActiveCount.Text = $"{active} / {_allTweaks.Count} active";
                RefreshPendingChanges();

                bool orig = _originalTweakStates.TryGetValue(id, out bool o) && o;
                bool changed = orig != enable;
                ShowToast(changed
                    ? $"{item?.Title ?? id} staged ({(enable ? "ON" : "OFF")}). Open Review & apply."
                    : $"{item?.Title ?? id} reverted to current state.",
                    changed ? SapphireBrush : AmberBrush);
            }
        }

        private async void BtnRestartExplorer_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn != null) btn.IsEnabled = false;
            BannerRestartExplorer.Visibility = Visibility.Collapsed;
            try
            {
                await Task.Run(() => ControlEngine.RestartExplorerSafely());
                ShowToast("File Explorer restarted.");
            }
            finally
            {
                if (btn != null) btn.IsEnabled = true;
            }
        }

        private void BtnDismissBanner_Click(object sender, RoutedEventArgs e) =>
            BannerRestartExplorer.Visibility = Visibility.Collapsed;

        // ---- Apps & Recovery Tab ----
        private async Task RefreshInstalledAppsAsync()
        {
            var installed = await Task.Run(() => ControlEngine.DetectInstalledStarterApps());
            foreach (var app in _apps)
            {
                app.IsInstalled = installed.Contains(app.Id);
            }
            UpdateAppsSummary();
            RefreshPendingChanges();
        }

        private void StarterApp_Click(object sender, RoutedEventArgs e)
        {
            UpdateAppsSummary();
            RefreshPendingChanges();
        }

        private void BtnClearApps_Click(object sender, RoutedEventArgs e)
        {
            foreach (var a in _apps) a.IsSelected = false;
            UpdateAppsSummary();
            RefreshPendingChanges();
        }

        private void UpdateAppsSummary()
        {
            int installed = _apps.Count(a => a.IsInstalled);
            int count = _apps.Count(a => a.IsSelected && !a.IsInstalled);
            if (count == 0)
            {
                TxtAppsSummary.Text = installed > 0
                    ? $"{installed} already installed · 0 selected — installs silently via Microsoft Winget."
                    : "0 selected — installs silently via Microsoft Winget.";
            }
            else
            {
                TxtAppsSummary.Text = installed > 0
                    ? $"{installed} already installed · {count} selected — ready to install via Microsoft Winget."
                    : $"{count} selected — ready to install via Microsoft Winget.";
            }
            BtnClearApps.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task<(int Succeeded, int Total, bool Cancelled, string Summary)> RunWingetCornerWindowAsync(
            IReadOnlyList<(string Id, string Name)> apps)
        {
            var corner = new WingetCornerWindow(apps);
            var tcs = new TaskCompletionSource<bool>();
            corner.Closed += (_, _) => tcs.TrySetResult(true);
            corner.Show();
            await tcs.Task;
            return corner.Result;
        }

        private async void BtnInstallApps_Click(object sender, RoutedEventArgs e)
        {
            var selected = _apps
                .Where(a => a.IsSelected && !a.IsInstalled)
                .Select(a => (a.Id, a.Name))
                .ToList();
            if (selected.Count == 0)
            {
                ShowToast("Select at least one app that isn't already installed.", AmberBrush);
                return;
            }

            BtnInstallApps.IsEnabled = false;
            AppsProgressRow.Visibility = Visibility.Visible;
            MotionHelper.AnimateScaleProgress(AppsProgressScale, 0.2);
            TxtStatus.Text = $"Installing {selected.Count} app(s) via Winget corner installer...";

            var res = await RunWingetCornerWindowAsync(selected);

            MotionHelper.AnimateScaleProgress(AppsProgressScale, 1.0);
            AppsProgressRow.Visibility = Visibility.Collapsed;
            foreach (var a in _apps) a.IsSelected = false;
            await RefreshInstalledAppsAsync();
            BtnInstallApps.IsEnabled = true;
            ShowToast(res.Summary, res.Succeeded == res.Total && !res.Cancelled ? EmeraldBrush : AmberBrush);
        }

        private async void BtnRepairSettings_Click(object sender, RoutedEventArgs e)
        {
            TxtStatus.Text = "Repairing Settings app...";
            string msg = await ControlEngine.RepairSettingsAppAsync();
            ShowToast(msg);
        }

        private async void BtnRestoreAll_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(
                "Restore all Project Zero icons and optional policies back to stock Windows 11 defaults?\n\nYour personal files, installed apps, Defender, Store, and Windows Update will remain untouched.",
                "Restore Stock Defaults",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            var btn = sender as Button;
            if (btn != null) btn.IsEnabled = false;
            try
            {
                await Task.Run(() => ControlEngine.RestoreAllDefaults());
                _allTweaks = ControlEngine.LoadLiveTweaks();
                _originalTweakStates = _allTweaks.ToDictionary(t => t.Id, t => t.IsEnabled, StringComparer.OrdinalIgnoreCase);
                ApplyTweakFilter();
                _originalIconSyncTask = false;
                _stagedIconSyncTask = false;
                _originalIconTintHex = "Default";
                _stagedIconTintHex = "Default";
                ChkIconSyncTask.IsChecked = false;
                UpdateSyncMetric();
                RefreshInstalledState();
                await LoadIconPreviewsAsync();
                RefreshPendingChanges();
                ShowToast("Restored stock Windows 11 icons and policies.", AmberBrush);
            }
            finally
            {
                if (btn != null) btn.IsEnabled = true;
            }
        }

        // ---- Review & Apply Tab ----
        private List<PendingChangeItem> BuildPendingChanges()
        {
            var list = new List<PendingChangeItem>();

            foreach (var t in _allTweaks)
            {
                if (_originalTweakStates.TryGetValue(t.Id, out bool orig) && orig != t.IsEnabled)
                {
                    list.Add(new PendingChangeItem(
                        "tweak:" + t.Id,
                        "Tweak",
                        t.Category,
                        t.Title,
                        orig ? "On" : "Off",
                        t.IsEnabled ? "On" : "Off"));
                }
            }

            if (!string.Equals(_stagedIconTintHex, _originalIconTintHex, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(new PendingChangeItem(
                    "icon-finish",
                    "IconFinish",
                    "Icons",
                    "Anodized icon finish",
                    FormatTintLabel(_originalIconTintHex),
                    FormatTintLabel(_stagedIconTintHex)));
            }

            if (_stagedIconSyncTask != _originalIconSyncTask)
            {
                list.Add(new PendingChangeItem(
                    "icon-sync",
                    "IconSync",
                    "Icons",
                    "Update-resilient icon sync task",
                    _originalIconSyncTask ? "Enabled" : "Off",
                    _stagedIconSyncTask ? "Enabled" : "Off"));
            }

            foreach (var a in _apps.Where(x => x.IsSelected))
            {
                list.Add(new PendingChangeItem(
                    "app:" + a.Id,
                    "WingetApp",
                    "Starter app",
                    a.Name,
                    "Not queued",
                    "Install via Winget"));
            }

            return list;
        }

        private void RefreshPendingChanges()
        {
            if (ListPendingChanges == null) return;
            var pending = BuildPendingChanges();

            int tweaksCount = pending.Count(p => p.Kind == "Tweak");
            int iconsCount = pending.Count(p => p.Kind == "IconFinish" || p.Kind == "IconSync");
            int appsCount = pending.Count(p => p.Kind == "WingetApp");
            int total = pending.Count;

            TxtReviewTweaksCount.Text = tweaksCount.ToString();
            TxtReviewIconsCount.Text = iconsCount.ToString();
            TxtReviewAppsCount.Text = appsCount.ToString();

            TxtPendingNavCount.Text = total.ToString();
            BadgePendingNav.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;

            BtnJumpToReview.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnJumpToReview.Content = total > 0 ? $"Review & apply ({total})" : "Review & apply";

            ListPendingChanges.ItemsSource = pending;
            ListPendingChanges.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
            CardNoPending.Visibility = total > 0 ? Visibility.Collapsed : Visibility.Visible;

            BtnApplyAllChanges.IsEnabled = total > 0 && !_isApplyingReview;
            BtnDiscardAllChanges.IsEnabled = total > 0 && !_isApplyingReview;
        }

        private void BtnRemovePending_Click(object sender, RoutedEventArgs e)
        {
            if (_isApplyingReview) return;
            if (sender is not Button btn || btn.Tag is not string key) return;

            if (key.StartsWith("tweak:", StringComparison.Ordinal))
            {
                string id = key.Substring("tweak:".Length);
                var t = _allTweaks.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                if (t != null && _originalTweakStates.TryGetValue(t.Id, out bool orig))
                {
                    t.IsEnabled = orig;
                    int active = _allTweaks.Count(x => x.IsEnabled);
                    TxtTweaksActiveCount.Text = $"{active} / {_allTweaks.Count} active";
                }
            }
            else if (key == "icon-finish")
            {
                _stagedIconTintHex = _originalIconTintHex;
                SyncTintSwatchSelection(_stagedIconTintHex);
                UpdateFinishBadges();
                _ = RenderIconPreviewsForTintAsync(_stagedIconTintHex);
            }
            else if (key == "icon-sync")
            {
                _stagedIconSyncTask = _originalIconSyncTask;
                ChkIconSyncTask.IsChecked = _stagedIconSyncTask;
                UpdateSyncMetric();
            }
            else if (key.StartsWith("app:", StringComparison.Ordinal))
            {
                string id = key.Substring("app:".Length);
                var app = _apps.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                if (app != null) app.IsSelected = false;
                UpdateAppsSummary();
            }

            RefreshPendingChanges();
        }

        private void BtnDiscardAllChanges_Click(object sender, RoutedEventArgs e)
        {
            if (_isApplyingReview) return;

            foreach (var t in _allTweaks)
            {
                if (_originalTweakStates.TryGetValue(t.Id, out bool orig))
                    t.IsEnabled = orig;
            }
            ApplyTweakFilter();

            _stagedIconTintHex = _originalIconTintHex;
            SyncTintSwatchSelection(_stagedIconTintHex);
            UpdateFinishBadges();
            _ = RenderIconPreviewsForTintAsync(_stagedIconTintHex);

            _stagedIconSyncTask = _originalIconSyncTask;
            ChkIconSyncTask.IsChecked = _stagedIconSyncTask;
            UpdateSyncMetric();

            foreach (var a in _apps) a.IsSelected = false;
            UpdateAppsSummary();

            RefreshPendingChanges();
            ShowToast("Discarded all pending changes.", AmberBrush);
        }

        private async void BtnApplyAllChanges_Click(object sender, RoutedEventArgs e)
        {
            if (_isApplyingReview) return;

            var tweaksToApply = _allTweaks
                .Where(t => _originalTweakStates.TryGetValue(t.Id, out bool orig) && orig != t.IsEnabled)
                .Select(t => (t.Id, t.Title, Enable: t.IsEnabled))
                .ToList();
            bool applyIconTint = !string.Equals(_stagedIconTintHex, _originalIconTintHex, StringComparison.OrdinalIgnoreCase);
            string targetTint = _stagedIconTintHex;
            bool applyIconSync = _stagedIconSyncTask != _originalIconSyncTask;
            bool targetSync = _stagedIconSyncTask;
            var appsToInstall = _apps
                .Where(a => a.IsSelected && !a.IsInstalled)
                .Select(a => (a.Id, a.Name))
                .ToList();

            int totalSteps = tweaksToApply.Count + (applyIconTint ? 1 : 0) + (applyIconSync ? 1 : 0) + appsToInstall.Count;
            if (totalSteps == 0) return;

            _isApplyingReview = true;
            NavUpdates.IsEnabled = false;
            NavIcons.IsEnabled = false;
            NavTweaks.IsEnabled = false;
            NavRecovery.IsEnabled = false;
            NavReview.IsEnabled = false;
            SidebarBuildCard.IsEnabled = false;
            BtnApplyAllChanges.IsEnabled = false;
            BtnDiscardAllChanges.IsEnabled = false;
            ListPendingChanges.IsEnabled = false;
            ReviewProgressRow.Visibility = Visibility.Visible;
            TxtReviewProgressLabel.Text = "Preparing changes...";
            TxtReviewProgressPct.Text = "0%";
            MotionHelper.AnimateScaleProgress(ReviewProgressScale, 0.04);

            int completed = 0;
            bool anyShellTweakChanged = false;
            var failures = new List<string>();
            string? wingetResult = null;

            void ReportStep(string label)
            {
                int pct = Math.Min(96, (int)Math.Round(100.0 * completed / Math.Max(1, totalSteps)));
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    TxtReviewProgressLabel.Text = label;
                    TxtReviewProgressPct.Text = $"{pct}%";
                    MotionHelper.AnimateScaleProgress(ReviewProgressScale, pct / 100.0);
                    TxtStatus.Text = label;
                }));
            }

            try
            {
                await Task.Run(() =>
                {
                    foreach (var tw in tweaksToApply)
                    {
                        ReportStep($"Applying {tw.Title}...");
                        var (ok, err) = ControlEngine.ApplyTweak(tw.Id, tw.Enable);
                        if (!ok) failures.Add($"{tw.Title}: {err}");
                        else if (ShellRestartTweaks.Contains(tw.Id)) anyShellTweakChanged = true;
                        completed++;
                        ReportStep(ok ? $"Applied {tw.Title}." : $"Skipped {tw.Title} ({err}).");
                    }

                    if (applyIconTint)
                    {
                        ReportStep($"Applying {FormatTintLabel(targetTint)}...");
                        var (ok, msg) = ControlEngine.ApplyIconTintAndSync(targetTint);
                        if (!ok) failures.Add($"Icon finish: {msg}");
                        completed++;
                        ReportStep(msg);
                    }

                    if (applyIconSync)
                    {
                        ReportStep(targetSync ? "Enabling icon sync task..." : "Removing icon sync task...");
                        ControlEngine.InstallIconSyncTask(targetSync);
                        completed++;
                        ReportStep("Icon sync task updated.");
                    }
                });

                if (appsToInstall.Count > 0)
                {
                    ReportStep($"Launching corner installer for {appsToInstall.Count} app(s)...");
                    var cornerRes = await RunWingetCornerWindowAsync(appsToInstall);
                    wingetResult = cornerRes.Summary;
                    completed += appsToInstall.Count;
                    ReportStep(wingetResult);
                }

                TxtReviewProgressLabel.Text = failures.Count == 0 ? "All changes applied." : $"Completed with {failures.Count} warning(s).";
                TxtReviewProgressPct.Text = "100%";
                MotionHelper.AnimateScaleProgress(ReviewProgressScale, 1.0);

                _allTweaks = ControlEngine.LoadLiveTweaks();
                _originalTweakStates = _allTweaks.ToDictionary(t => t.Id, t => t.IsEnabled, StringComparer.OrdinalIgnoreCase);
                ApplyTweakFilter();

                bool syncInstalled = await Task.Run(() => ControlEngine.IsIconSyncTaskInstalled());
                _originalIconSyncTask = syncInstalled;
                _stagedIconSyncTask = syncInstalled;
                ChkIconSyncTask.IsChecked = syncInstalled;
                UpdateSyncMetric();

                _originalIconTintHex = NormalizeTintHex(ControlEngine.DetectInstalledState().IconTintHex);
                _stagedIconTintHex = _originalIconTintHex;

                foreach (var a in _apps) a.IsSelected = false;
                await RefreshInstalledAppsAsync();

                RefreshInstalledState();
                await LoadIconPreviewsAsync();

                if (anyShellTweakChanged)
                {
                    MotionHelper.AnimateBannerIn(BannerRestartExplorer);
                }

                int appliedOk = Math.Max(0, totalSteps - appsToInstall.Count - failures.Count);
                string toast;
                if (failures.Count > 0)
                {
                    toast = $"Applied {appliedOk} change(s); {failures.Count} warning(s): {failures[0]}";
                    ShowToast(toast, AmberBrush);
                }
                else
                {
                    toast = wingetResult != null
                        ? $"Applied {appliedOk} change(s). {wingetResult}"
                        : anyShellTweakChanged
                            ? $"Applied {totalSteps} change(s). Restart Explorer if shell items haven't updated."
                            : $"Applied {totalSteps} change(s) cleanly.";
                    ShowToast(toast, EmeraldBrush);
                }
            }
            catch (Exception ex)
            {
                ShowToast("Failed to apply changes: " + ex.Message, RoseBrush);
            }
            finally
            {
                _isApplyingReview = false;
                NavUpdates.IsEnabled = true;
                NavIcons.IsEnabled = true;
                NavTweaks.IsEnabled = true;
                NavRecovery.IsEnabled = true;
                NavReview.IsEnabled = true;
                SidebarBuildCard.IsEnabled = true;
                ListPendingChanges.IsEnabled = true;
                RefreshPendingChanges();
            }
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
                Directory.CreateDirectory(ControlEngine.LogsDir);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ControlEngine.LogsDir}\"") { UseShellExecute = true });
            }
            catch { }
        }

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) yield break;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typed) yield return typed;
                foreach (var desc in FindVisualChildren<T>(child)) yield return desc;
            }
        }
    }
}
