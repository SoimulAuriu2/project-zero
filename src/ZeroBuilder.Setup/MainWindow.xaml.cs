using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ZeroBuilder.Setup
{
    public partial class MainWindow : Window
    {
        private readonly bool _previewMode;
        private readonly bool _walkthroughMode;
        private readonly bool _isOnlineOobe;
        private readonly SetupPlan _plan;
        private readonly string? _capturePath;
        private readonly int? _previewWidth;
        private readonly int? _previewHeight;
        private int _currentStep;
        private int FirstStep => _isOnlineOobe ? 3 : 0;
        private bool _setupFinished;
        private bool _updatesCompleted;
        private bool _updatesRunning;
        private System.Threading.CancellationTokenSource? _updateCts;
        private bool _needsRebootAfterSetup;
        private bool _applyFailed;
        private string _currentArtFile = string.Empty;
        private List<StarterAppOption> _starterApps = new List<StarterAppOption>();
        private readonly Dictionary<string, BitmapImage> _artworkCache = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadKeyboardLayout(string pwszKLID, uint flags);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ChangeDisplaySettingsW(ref DEVMODEW lpDevMode, uint dwFlags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODEW
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public ushort dmSpecVersion;
            public ushort dmDriverVersion;
            public ushort dmSize;
            public ushort dmDriverExtra;
            public uint dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public uint dmDisplayOrientation;
            public uint dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public ushort dmLogPixels;
            public uint dmBitsPerPel;
            public uint dmPelsWidth;
            public uint dmPelsHeight;
            public uint dmDisplayFlags;
            public uint dmDisplayFrequency;
            public uint dmICMMethod;
            public uint dmICMIntent;
            public uint dmMediaType;
            public uint dmDitherType;
            public uint dmReserved1;
            public uint dmReserved2;
            public uint dmPanningWidth;
            public uint dmPanningHeight;
        }

        private static void TrySwitchToBestDisplayMode()
        {
            try
            {
                const uint DM_BITSPERPEL = 0x00040000;
                const uint DM_PELSWIDTH = 0x00080000;
                const uint DM_PELSHEIGHT = 0x00100000;
                const uint CDS_TEST = 0x00000002;
                const int DISP_CHANGE_SUCCESSFUL = 0;

                int curW = GetSystemMetrics(0);
                int curH = GetSystemMetrics(1);
                long curArea = (curW > 0 && curH > 0) ? (long)curW * curH : 0L;

                var best = default(DEVMODEW);
                long bestArea = curArea;
                bool bestWide = false;

                int i = 0;
                while (true)
                {
                    var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf(typeof(DEVMODEW)) };
                    if (!EnumDisplaySettingsW(null, i++, ref dm)) break;
                    if (dm.dmBitsPerPel != 32 || dm.dmPelsWidth < 800 || dm.dmPelsHeight < 600 ||
                        dm.dmPelsWidth > 3840 || dm.dmPelsHeight > 2160)
                    {
                        continue;
                    }

                    long area = (long)dm.dmPelsWidth * dm.dmPelsHeight;
                    bool wide = (dm.dmPelsWidth * 9 == dm.dmPelsHeight * 16) || (dm.dmPelsWidth * 10 == dm.dmPelsHeight * 16);
                    if (area > bestArea || (area == bestArea && wide && !bestWide))
                    {
                        var probe = dm;
                        probe.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_BITSPERPEL;
                        if (ChangeDisplaySettingsW(ref probe, CDS_TEST) == DISP_CHANGE_SUCCESSFUL)
                        {
                            best = probe;
                            bestArea = area;
                            bestWide = wide;
                        }
                    }
                }

                if (bestArea > curArea && best.dmPelsWidth > 0)
                {
                    ChangeDisplaySettingsW(ref best, 0);
                }
            }
            catch { }
        }

        public MainWindow(bool previewMode, int initialStep, string? capturePath = null, int? previewWidth = null, int? previewHeight = null, bool walkthroughMode = false, bool forceOnlineOobe = false)
        {
            InitializeComponent();
            _previewMode = previewMode;
            _walkthroughMode = walkthroughMode;
            _capturePath = capturePath;
            _previewWidth = previewWidth;
            _previewHeight = previewHeight;
            _plan = SetupExecutor.LoadPlanOrDefault();
            _isOnlineOobe = forceOnlineOobe || _plan.IsOnlineMicrosoftAccount;

            ConfigureWindowChrome();
            SizeChanged += (_, _) => UpdateResponsiveCardBounds();
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            Closed += (_, _) => SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            PreloadArtworks();
            PopulateInitialState();
            UpdateResponsiveCardBounds();

            int requested = initialStep < 0 ? FirstStep : initialStep;
            int start = string.IsNullOrWhiteSpace(_capturePath)
                ? Math.Max(FirstStep, Math.Min(6, requested))
                : Math.Max(0, Math.Min(6, requested));
            NavigateTo(start, direction: 1, animate: false);
            if (start == 3 && !string.IsNullOrWhiteSpace(_capturePath) && _previewMode)
            {
                TxtUpdateHeadline.Text = "Installing 2 updates (64%)...";
                TxtUpdateDetail.Text = "Defender Security Intelligence, Hardware Display Driver, small security patch";
                TxtUpdatePct.Text = "64%";
                Loaded += (_, _) => SetPillProgress(UpdateProgressTrack, UpdateProgressFill, 0.64, animate: false);
                BtnRunUpdates.IsEnabled = false;
                BtnRunUpdates.Content = "Installing...";
            }
            if (start == 6)
            {
                _ = BeginApplyAsync();
            }

            if (!string.IsNullOrWhiteSpace(_capturePath))
            {
                ContentRendered += OnContentRenderedCapture;
            }
            else if (_walkthroughMode && _previewMode)
            {
                ContentRendered += OnContentRenderedWalkthrough;
            }

            Closing += (_, e) =>
            {
                if (!_previewMode && !_setupFinished)
                {
                    e.Cancel = true;
                    return;
                }
                CancelPendingUpdates();
            };
        }

        private async void OnContentRenderedWalkthrough(object? sender, EventArgs e)
        {
            ContentRendered -= OnContentRenderedWalkthrough;
            try
            {
                // Exercise smooth step transitions from FirstStep -> 5 -> 6 -> finish
                for (int step = FirstStep; step <= 5; step++)
                {
                    await System.Threading.Tasks.Task.Delay(140);
                    BtnPrimary_Click(BtnPrimary, new RoutedEventArgs());
                }

                // Wait for simulated setup (step 6) to reach _setupFinished
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (!_setupFinished && DateTime.UtcNow < deadline)
                {
                    await System.Threading.Tasks.Task.Delay(80);
                }

                if (!_setupFinished)
                {
                    Application.Current.Shutdown(2);
                    return;
                }

                BtnPrimary_Click(BtnPrimary, new RoutedEventArgs());
            }
            catch
            {
                Application.Current.Shutdown(2);
            }
        }

        private void OnContentRenderedCapture(object? sender, EventArgs e)
        {
            ContentRendered -= OnContentRenderedCapture;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var dir = Path.GetDirectoryName(_capturePath);
                    if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                    var dpi = VisualTreeHelper.GetDpi(this);
                    int pw = Math.Max(1, (int)Math.Round(ActualWidth * dpi.DpiScaleX));
                    int ph = Math.Max(1, (int)Math.Round(ActualHeight * dpi.DpiScaleY));
                    var rtb = new RenderTargetBitmap(pw, ph, 96.0 * dpi.DpiScaleX, 96.0 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                    rtb.Render(this);
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(rtb));
                    using (var fs = File.Create(_capturePath!))
                    {
                        enc.Save(fs);
                    }
                }
                finally
                {
                    Close();
                }
            }), DispatcherPriority.ApplicationIdle);
        }

        private void ConfigureWindowChrome()
        {
            if (_previewMode)
            {
                Width = _previewWidth ?? 1120;
                Height = _previewHeight ?? 700;
                Topmost = false;
                BtnPreviewClose.Visibility = string.IsNullOrWhiteSpace(_capturePath) ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                TrySwitchToBestDisplayMode();
                WindowState = WindowState.Maximized;
                Topmost = true;
            }
            UpdateResponsiveCardBounds();
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_previewMode)
                {
                    WindowState = WindowState.Maximized;
                }
                UpdateResponsiveCardBounds();
            }));
        }

        private void UpdateResponsiveCardBounds()
        {
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : Height;
            if (double.IsNaN(w) || double.IsNaN(h) || w <= 0 || h <= 0) return;

            if (_previewMode)
            {
                CardViewbox.Margin = new Thickness(24);
                CardViewbox.MaxWidth = 964;
                CardViewbox.MaxHeight = 624;
            }
            else if (w >= 1020 && w <= 1560 && h >= 680 && h <= 960)
            {
                // 1:1 unscaled pixels on typical VMs / 768p-900p screens (zero Viewbox resampling overhead)
                CardViewbox.Margin = new Thickness(28);
                CardViewbox.MaxWidth = 964;
                CardViewbox.MaxHeight = 624;
            }
            else
            {
                double padX = Math.Max(32, Math.Round(w * 0.09));
                double padY = Math.Max(28, Math.Round(h * 0.09));
                CardViewbox.Margin = new Thickness(padX, padY, padX, padY);
                CardViewbox.MaxWidth = 964 * 1.85;
                CardViewbox.MaxHeight = 624 * 1.85;
            }
        }

        private void PopulateInitialState()
        {
            ListRegions.ItemsSource = SetupCatalog.Regions;
            ListRegions.SelectedIndex = 0;

            ListKeyboards.ItemsSource = SetupCatalog.Keyboards;
            ListKeyboards.SelectedIndex = 0;

            string defaultAccount = string.IsNullOrWhiteSpace(_plan.DefaultAccountName) ||
                                    _plan.DefaultAccountName.Equals("ZeroUser", StringComparison.OrdinalIgnoreCase)
                ? "User"
                : _plan.DefaultAccountName.Trim();
            TxtAccountName.Text = defaultAccount;
            TxtPcName.Text = string.IsNullOrWhiteSpace(_plan.DefaultPcName) ? "ProjectZero" : _plan.DefaultPcName.Trim();

            ChkClipboard.IsChecked = _plan.EnableClipboardHistory;
            ChkStorageSense.IsChecked = _plan.EnableStorageSenseDaily;
            ChkClassicMenu.IsChecked = _plan.UseClassicContextMenu;

            _starterApps = SetupCatalog.CreateStarterApps();
            if (_plan.PreselectedWingetApps != null && _plan.PreselectedWingetApps.Count > 0)
            {
                var pre = new HashSet<string>(_plan.PreselectedWingetApps, StringComparer.OrdinalIgnoreCase);
                foreach (var app in _starterApps)
                {
                    if (pre.Contains(app.Id)) app.IsSelected = true;
                }
            }
            ListStarterApps.ItemsSource = _starterApps;
            UpdateAppsSummary();
        }

        private static readonly IEasingFunction StrongEaseOut = CreateStrongEaseOut();

        private static ExponentialEase CreateStrongEaseOut()
        {
            var ease = new ExponentialEase { Exponent = 4.5, EasingMode = EasingMode.EaseOut };
            ease.Freeze();
            return ease;
        }

        private void NavigateTo(int nextStep, int direction, bool animate)
        {
            _currentStep = nextStep;

            StepRegion.Visibility = nextStep == 0 ? Visibility.Visible : Visibility.Collapsed;
            StepKeyboard.Visibility = nextStep == 1 ? Visibility.Visible : Visibility.Collapsed;
            StepAccount.Visibility = nextStep == 2 ? Visibility.Visible : Visibility.Collapsed;
            StepUpdates.Visibility = nextStep == 3 ? Visibility.Visible : Visibility.Collapsed;
            StepApps.Visibility = nextStep == 4 ? Visibility.Visible : Visibility.Collapsed;
            StepDefaults.Visibility = nextStep == 5 ? Visibility.Visible : Visibility.Collapsed;
            StepApplying.Visibility = nextStep == 6 ? Visibility.Visible : Visibility.Collapsed;

            BtnBack.Visibility = nextStep > FirstStep && nextStep < 6 ? Visibility.Visible : Visibility.Collapsed;
            BtnPrimary.Visibility = nextStep < 6 || _setupFinished ? Visibility.Visible : Visibility.Collapsed;
            UpdatePrimaryButtonLabel(nextStep);

            if (nextStep == 1 && ListRegions.SelectedItem is RegionOption reg)
            {
                // Auto-select matching default keyboard cleanly alongside the transition
                var match = SetupCatalog.Keyboards.FirstOrDefault(k => k.InputTip == reg.DefaultKeyboardInputTip);
                if (match != null) ListKeyboards.SelectedItem = match;
            }

            UpdateStepDots(nextStep);
            UpdateArtwork(nextStep, animate);

            if (animate)
            {
                ContentSlide.BeginAnimation(
                    TranslateTransform.XProperty,
                    new DoubleAnimation(direction >= 0 ? 10 : -10, 0, TimeSpan.FromMilliseconds(130)) { EasingFunction = StrongEaseOut },
                    HandoffBehavior.SnapshotAndReplace);
                ContentHost.BeginAnimation(
                    UIElement.OpacityProperty,
                    new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(100)) { EasingFunction = StrongEaseOut },
                    HandoffBehavior.SnapshotAndReplace);
            }
            else
            {
                ContentSlide.BeginAnimation(TranslateTransform.XProperty, null);
                ContentSlide.X = 0;
                ContentHost.BeginAnimation(UIElement.OpacityProperty, null);
                ContentHost.Opacity = 1.0;
            }
        }

        private static readonly Brush DotActiveBrush = CreateFrozenBrush(0x5B, 0x46, 0xD9);
        private static readonly Brush DotIdleBrush = CreateFrozenBrush(0xDF, 0xD9, 0xEE);

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        private void UpdatePrimaryButtonLabel(int step)
        {
            if (step == 3)
            {
                BtnPrimary.Content = _updatesCompleted ? "Next" : "Skip for now";
            }
            else if (step == 4)
            {
                int selectedCount = _starterApps.Count(a => a.IsSelected);
                BtnPrimary.Content = selectedCount > 0 ? "Next" : "Skip for now";
            }
            else if (step == 5)
            {
                BtnPrimary.Content = "Finish";
            }
            else if (step == 6)
            {
                BtnPrimary.Content = _needsRebootAfterSetup ? "Restart & enter desktop" : "Start using Windows";
            }
            else
            {
                BtnPrimary.Content = "Next";
            }
        }

        private void UpdateAppsSummary()
        {
            int selectedCount = _starterApps.Count(a => a.IsSelected);
            TxtAppsSummary.Text = selectedCount == 0
                ? "0 selected · Click Skip for now to continue"
                : $"{selectedCount} selected · Installs quietly after sign-in via Microsoft Winget";
            BtnClearApps.Visibility = selectedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_currentStep == 4) UpdatePrimaryButtonLabel(4);
        }

        private void StarterApp_Toggled(object sender, RoutedEventArgs e) => UpdateAppsSummary();

        private void BtnClearApps_Click(object sender, RoutedEventArgs e)
        {
            foreach (var app in _starterApps) app.IsSelected = false;
            UpdateAppsSummary();
        }

        private void UpdateStepDots(int step)
        {
            Border[] dots = { Dot0, Dot1, Dot2, Dot3, Dot4, Dot5, Dot6 };
            for (int i = 0; i < dots.Length; i++)
            {
                if (_isOnlineOobe && i < 3)
                {
                    dots[i].Visibility = Visibility.Collapsed;
                    continue;
                }
                dots[i].Visibility = Visibility.Visible;
                bool active = i == step;
                dots[i].Width = active ? 18.0 : 6.0;
                dots[i].Background = active ? DotActiveBrush : DotIdleBrush;
            }
        }

        private void PreloadArtworks()
        {
            string[] files = { "art-globe.png", "art-keyboard.png", "art-account.png", "art-updates.png", "art-apps.png", "art-drive.png" };
            foreach (var f in files)
            {
                string[] candidates =
                {
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, f),
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", f),
                    @"C:\Windows\Setup\ProjectZero\Assets\" + f
                };
                string? resolved = candidates.FirstOrDefault(File.Exists);
                if (resolved == null) continue;
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(resolved, UriKind.Absolute);
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 380;
                    bmp.EndInit();
                    bmp.Freeze();
                    _artworkCache[f] = bmp;
                }
                catch { }
            }
        }

        private void UpdateArtwork(int step, bool animate)
        {
            string targetFile = step switch
            {
                0 => "art-globe.png",
                1 => "art-keyboard.png",
                2 => "art-account.png",
                3 => "art-updates.png",
                4 => "art-apps.png",
                5 => "art-account.png",
                _ => _setupFinished ? "art-account.png" : "art-drive.png"
            };

            if (targetFile == _currentArtFile && StageArtwork.Source != null) return;
            _currentArtFile = targetFile;

            if (_artworkCache.TryGetValue(targetFile, out var cached))
            {
                StageArtwork.Source = cached;
            }
        }

        private bool ValidateAccountStep()
        {
            string err = SetupExecutor.ValidateAccountName(TxtAccountName.Text);
            if (string.IsNullOrEmpty(err)) err = SetupExecutor.ValidatePcName(TxtPcName.Text);
            if (string.IsNullOrEmpty(err) &&
                string.Equals(TxtAccountName.Text.Trim(), TxtPcName.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                err = "Account name and PC name cannot be identical on Windows.";
            }
            if (string.IsNullOrEmpty(err) && PwdPrimary.Password != PwdConfirm.Password)
            {
                err = "Passwords do not match.";
            }

            if (string.IsNullOrEmpty(err))
            {
                TxtAccountError.Visibility = Visibility.Collapsed;
                return true;
            }

            TxtAccountError.Text = err;
            TxtAccountError.Visibility = Visibility.Visible;
            return false;
        }

        private void IdentityField_Changed(object sender, RoutedEventArgs e)
        {
            if (TxtAccountError.Visibility == Visibility.Visible) ValidateAccountStep();
        }

        private void ListKeyboards_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_previewMode) return;
            if (ListKeyboards.SelectedItem is KeyboardOption kb && !string.IsNullOrWhiteSpace(kb.InputTip))
            {
                int colon = kb.InputTip.IndexOf(':');
                string klid = colon >= 0 ? kb.InputTip.Substring(colon + 1).Trim() : kb.InputTip.Trim();
                if (klid.Length == 8)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { LoadKeyboardLayout(klid, 1); } catch { }
                    }), DispatcherPriority.Background);
                }
            }
        }

        private void CancelPendingUpdates()
        {
            try
            {
                _updateCts?.Cancel();
            }
            catch { }
            _updateCts = null;
            _updatesRunning = false;
            BtnRunUpdates.IsEnabled = true;
            ChkIncludeCumulativeUpdates.IsEnabled = true;
        }

        private async void BtnRunUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (_updatesRunning) return;
            CancelPendingUpdates();
            var myCts = new System.Threading.CancellationTokenSource();
            _updateCts = myCts;
            var token = myCts.Token;

            _updatesRunning = true;
            BtnRunUpdates.IsEnabled = false;
            ChkIncludeCumulativeUpdates.IsEnabled = false;
            BtnRunUpdates.Content = "Checking...";
            TxtUpdatePct.Text = "5%";
            SetPillProgress(UpdateProgressTrack, UpdateProgressFill, 0.05, animate: true);

            try
            {
                bool includeCumulative = ChkIncludeCumulativeUpdates.IsChecked == true;
                bool ok = await SetupExecutor.RunWindowsAndDriverUpdatesAsync(
                    _previewMode,
                    includeCumulative,
                    (pct, headline, detail, btnLabel) => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!ReferenceEquals(_updateCts, myCts)) return;
                        TxtUpdateHeadline.Text = headline;
                        TxtUpdateDetail.Text = detail;
                        TxtUpdatePct.Text = pct + "%";
                        if (!string.IsNullOrEmpty(btnLabel) && _updatesRunning)
                        {
                            BtnRunUpdates.Content = btnLabel;
                        }
                        SetPillProgress(UpdateProgressTrack, UpdateProgressFill, Math.Min(1.0, pct / 100.0), animate: true);
                    })),
                    token);

                if (ok)
                {
                    _updatesCompleted = true;
                    BtnRunUpdates.Content = "Check again";
                    if (_currentStep == 3) BtnPrimary.Content = "Next";
                }
                else
                {
                    BtnRunUpdates.Content = "Try again";
                }
            }
            catch (OperationCanceledException)
            {
                TxtUpdateHeadline.Text = "Update check paused";
                TxtUpdateDetail.Text = "You can continue anytime — Windows Update stays enabled in Settings.";
                BtnRunUpdates.Content = "Install updates now";
            }
            finally
            {
                if (ReferenceEquals(_updateCts, myCts))
                {
                    _updateCts = null;
                    _updatesRunning = false;
                    BtnRunUpdates.IsEnabled = true;
                    ChkIncludeCumulativeUpdates.IsEnabled = true;
                }
                try { myCts.Dispose(); } catch { }
            }
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e)
        {
            if (_currentStep > FirstStep && (_currentStep < 6 || _applyFailed))
            {
                if (_currentStep == 3) CancelPendingUpdates();
                NavigateTo(_currentStep - 1, direction: -1, animate: true);
            }
        }

        private async void BtnPrimary_Click(object sender, RoutedEventArgs e)
        {
            if (_currentStep == 0 || _currentStep == 1)
            {
                NavigateTo(_currentStep + 1, direction: 1, animate: true);
                return;
            }
            if (_currentStep == 2)
            {
                if (!ValidateAccountStep()) return;
                NavigateTo(3, direction: 1, animate: true);
                return;
            }
            if (_currentStep == 3)
            {
                CancelPendingUpdates();
                NavigateTo(4, direction: 1, animate: true);
                return;
            }
            if (_currentStep == 4)
            {
                NavigateTo(5, direction: 1, animate: true);
                return;
            }
            if (_currentStep == 5 || (_currentStep == 6 && _applyFailed))
            {
                NavigateTo(6, direction: 1, animate: true);
                await BeginApplyAsync();
                return;
            }
            if (_currentStep == 6 && _setupFinished)
            {
                if (!_previewMode)
                {
                    SetupExecutor.EnsureExplorerShellRestored();
                    if (_needsRebootAfterSetup)
                    {
                        BtnPrimary.IsEnabled = false;
                        TxtApplyHeading.Text = "Restarting...";
                        TxtApplyDetail.Text = "Signing into your new Project Zero desktop...";
                        SetupExecutor.RebootNow();
                        return;
                    }
                    else
                    {
                        SetupExecutor.RestartExplorer();
                        SetupExecutor.LaunchFinishFirstLogonDetached();
                    }
                }
                Close();
            }
        }

        private void ShowAccountRetry()
        {
            _applyFailed = true;
            TxtApplyHeading.Text = "Your account wasn't created";
            TxtApplyDetail.Text = "Windows could not create your local account, so setup is not finished. Try again, or go Back to change the account name or password.";
            BtnPrimary.Content = "Try again";
            BtnPrimary.Visibility = Visibility.Visible;
            BtnBack.Visibility = Visibility.Visible;
        }

        private async System.Threading.Tasks.Task BeginApplyAsync()
        {
            _applyFailed = false;
            TxtApplyHeading.Text = "Finishing your setup";
            var region = ListRegions.SelectedItem as RegionOption ?? SetupCatalog.Regions[0];
            var keyboard = ListKeyboards.SelectedItem as KeyboardOption ?? SetupCatalog.Keyboards[0];
            string acc = TxtAccountName.Text.Trim();
            string pc = TxtPcName.Text.Trim();
            string pwd = PwdPrimary.Password;
            bool clip = ChkClipboard.IsChecked == true;
            bool sense = ChkStorageSense.IsChecked == true;
            bool classic = ChkClassicMenu.IsChecked == true;
            var selectedApps = _starterApps.Where(a => a.IsSelected).Select(a => a.Id).ToList();
            bool installZeroAura = ChkInstallZeroAura.IsChecked == true;
            if (installZeroAura)
            {
                selectedApps.Add(SetupExecutor.ZeroAuraQueueId);
            }

            var result = await SetupExecutor.ExecuteAsync(
                _plan, region, keyboard, acc, pc, pwd, clip, sense, classic, selectedApps, _previewMode,
                (pct, msg) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    TxtApplyDetail.Text = msg;
                    TxtApplyPct.Text = pct + "%";
                    SetPillProgress(ProgressTrack, ProgressFill, Math.Max(0.02, Math.Min(1.0, pct / 100.0)), animate: true);
                })));

            if (!result.AccountReady)
            {
                ShowAccountRetry();
                return;
            }

            _needsRebootAfterSetup = result.NeedsReboot;
            _setupFinished = true;
            TxtApplyHeading.Text = "Your PC is ready";
            TxtApplyDetail.Text = _needsRebootAfterSetup
                ? (selectedApps.Count > 0
                    ? $"Your account, region, theme, and icons are saved. Restart once to enter your desktop and install {selectedApps.Count} starter app(s)."
                    : "Your account, region, theme, and icons are saved. Restart once to sign directly into your new desktop.")
                : (_isOnlineOobe && selectedApps.Count > 0
                    ? $"Your theme, icons, and preferences are applied. Click Start using Windows to open the desktop and install {selectedApps.Count} starter app(s) via Winget."
                    : "Microsoft Defender, Windows Update, and Microsoft Store remain active alongside your preferences.");
            UpdateArtwork(6, animate: true);
            BtnPrimary.Content = _needsRebootAfterSetup ? "Restart & enter desktop" : "Start using Windows";
            BtnPrimary.MinWidth = 196;
            BtnPrimary.Visibility = Visibility.Visible;
        }

        private static void SetPillProgress(Border track, Border fill, double fraction, bool animate)
        {
            double trackW = track.ActualWidth > 0 ? track.ActualWidth : 420.0;
            double targetW = fraction <= 0.001 ? 0.0 : Math.Max(8.0, Math.Min(trackW, Math.Round(trackW * fraction)));
            if (animate)
            {
                fill.BeginAnimation(
                    FrameworkElement.WidthProperty,
                    new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(150)) { EasingFunction = StrongEaseOut },
                    HandoffBehavior.SnapshotAndReplace);
            }
            else
            {
                fill.BeginAnimation(FrameworkElement.WidthProperty, null);
                fill.Width = targetW;
            }
        }

        private void Backdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_previewMode && e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void BtnPreviewClose_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _previewMode) Close();
        }
    }
}
