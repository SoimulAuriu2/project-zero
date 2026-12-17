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
        private readonly SetupPlan _plan;
        private readonly string? _capturePath;
        private readonly int? _previewWidth;
        private readonly int? _previewHeight;
        private int _currentStep;
        private bool _setupFinished;
        private bool _updatesCompleted;
        private bool _updatesRunning;
        private System.Threading.CancellationTokenSource? _updateCts;
        private bool _needsRebootAfterSetup;
        private string _currentArtFile = string.Empty;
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

        public MainWindow(bool previewMode, int initialStep, string? capturePath = null, int? previewWidth = null, int? previewHeight = null, bool walkthroughMode = false)
        {
            InitializeComponent();
            _previewMode = previewMode;
            _walkthroughMode = walkthroughMode;
            _capturePath = capturePath;
            _previewWidth = previewWidth;
            _previewHeight = previewHeight;
            _plan = SetupExecutor.LoadPlanOrDefault();

            ConfigureWindowChrome();
            SizeChanged += (_, _) => UpdateResponsiveCardBounds();
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            Closed += (_, _) => SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            PreloadArtworks();
            PopulateInitialState();
            UpdateResponsiveCardBounds();

            int start = Math.Max(0, Math.Min(5, initialStep));
            NavigateTo(start, direction: 1, animate: false);
            if (start == 3 && !string.IsNullOrWhiteSpace(_capturePath) && _previewMode)
            {
                TxtUpdateHeadline.Text = "Installing 2 updates (64%)...";
                TxtUpdateDetail.Text = "Defender Security Intelligence, Hardware Display Driver, small security patch";
                TxtUpdatePct.Text = "64%";
                UpdateProgressScale.ScaleX = 0.64;
                BtnRunUpdates.IsEnabled = false;
                BtnRunUpdates.Content = "Installing...";
            }
            if (start == 5)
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
        }

        private async void OnContentRenderedWalkthrough(object? sender, EventArgs e)
        {
            ContentRendered -= OnContentRenderedWalkthrough;
            try
            {
                // Exercise press down/up transforms and step transitions 0 -> 1 -> 2 -> 3 -> 4 -> 5 -> finish
                for (int step = 0; step <= 4; step++)
                {
                    await System.Threading.Tasks.Task.Delay(120);
                    Button_PressDown(BtnPrimary, null!);
                    await System.Threading.Tasks.Task.Delay(60);
                    Button_PressUp(BtnPrimary, null!);
                    BtnPrimary_Click(BtnPrimary, new RoutedEventArgs());
                }

                // Wait for simulated setup (step 4) to reach _setupFinished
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

                Button_PressDown(BtnPrimary, null!);
                await System.Threading.Tasks.Task.Delay(60);
                Button_PressUp(BtnPrimary, null!);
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
            else
            {
                double padX = Math.Max(32, Math.Round(w * 0.09));
                double padY = Math.Max(28, Math.Round(h * 0.09));
                CardViewbox.Margin = new Thickness(padX, padY, padX, padY);
                CardViewbox.MaxWidth = 964 * 1.9;
                CardViewbox.MaxHeight = 624 * 1.9;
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
            StepDefaults.Visibility = nextStep == 4 ? Visibility.Visible : Visibility.Collapsed;
            StepApplying.Visibility = nextStep == 5 ? Visibility.Visible : Visibility.Collapsed;

            BtnBack.Visibility = nextStep > 0 && nextStep < 5 ? Visibility.Visible : Visibility.Collapsed;
            BtnPrimary.Visibility = nextStep < 5 || _setupFinished ? Visibility.Visible : Visibility.Collapsed;
            BtnPrimary.Content = nextStep == 3
                ? (_updatesCompleted ? "Next" : "Skip for now")
                : nextStep == 4
                    ? "Finish"
                    : nextStep == 5
                        ? "Start using Windows"
                        : "Next";

            if (nextStep == 1 && ListRegions.SelectedItem is RegionOption reg)
            {
                // Auto-select matching default keyboard cleanly alongside the transition
                var match = SetupCatalog.Keyboards.FirstOrDefault(k => k.InputTip == reg.DefaultKeyboardInputTip);
                if (match != null) ListKeyboards.SelectedItem = match;
            }

            UpdateStepDots(nextStep, animate);
            UpdateArtwork(nextStep, animate);

            if (animate)
            {
                ContentSlide.BeginAnimation(
                    TranslateTransform.XProperty,
                    new DoubleAnimation(direction >= 0 ? 18 : -18, 0, TimeSpan.FromMilliseconds(210)) { EasingFunction = StrongEaseOut },
                    HandoffBehavior.SnapshotAndReplace);
                ContentHost.BeginAnimation(
                    UIElement.OpacityProperty,
                    new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(170)) { EasingFunction = StrongEaseOut },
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

        private void UpdateStepDots(int step, bool animate)
        {
            Border[] dots = { Dot0, Dot1, Dot2, Dot3, Dot4, Dot5 };
            for (int i = 0; i < dots.Length; i++)
            {
                bool active = i == step;
                double targetW = active ? 18.0 : 6.0;
                dots[i].Background = active ? DotActiveBrush : DotIdleBrush;
                if (animate)
                {
                    dots[i].BeginAnimation(
                        FrameworkElement.WidthProperty,
                        new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(200)) { EasingFunction = StrongEaseOut },
                        HandoffBehavior.SnapshotAndReplace);
                }
                else
                {
                    dots[i].BeginAnimation(FrameworkElement.WidthProperty, null);
                    dots[i].Width = targetW;
                }
            }
        }

        private void PreloadArtworks()
        {
            string[] files = { "art-globe.png", "art-keyboard.png", "art-account.png", "art-updates.png", "art-drive.png" };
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
                4 => "art-account.png",
                _ => _setupFinished ? "art-account.png" : "art-drive.png"
            };

            if (targetFile == _currentArtFile && StageArtwork.Source != null) return;
            _currentArtFile = targetFile;

            if (_artworkCache.TryGetValue(targetFile, out var cached))
            {
                StageArtwork.Source = cached;
                if (animate)
                {
                    StageArtwork.BeginAnimation(
                        UIElement.OpacityProperty,
                        new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = StrongEaseOut },
                        HandoffBehavior.SnapshotAndReplace);
                    ArtworkScale.BeginAnimation(
                        ScaleTransform.ScaleXProperty,
                        new DoubleAnimation(0.96, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = StrongEaseOut },
                        HandoffBehavior.SnapshotAndReplace);
                    ArtworkScale.BeginAnimation(
                        ScaleTransform.ScaleYProperty,
                        new DoubleAnimation(0.96, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = StrongEaseOut },
                        HandoffBehavior.SnapshotAndReplace);
                }
                else
                {
                    StageArtwork.BeginAnimation(UIElement.OpacityProperty, null);
                    StageArtwork.Opacity = 1.0;
                    ArtworkScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    ArtworkScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    ArtworkScale.ScaleX = 1.0;
                    ArtworkScale.ScaleY = 1.0;
                }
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
                _updateCts?.Dispose();
            }
            catch { }
            _updateCts = null;
            _updatesRunning = false;
        }

        private async void BtnRunUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (_updatesRunning) return;
            CancelPendingUpdates();
            _updateCts = new System.Threading.CancellationTokenSource();
            var token = _updateCts.Token;

            _updatesRunning = true;
            BtnRunUpdates.IsEnabled = false;
            ChkIncludeCumulativeUpdates.IsEnabled = false;
            BtnRunUpdates.Content = "Checking...";
            TxtUpdatePct.Text = "5%";
            UpdateProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.05, TimeSpan.FromMilliseconds(150)));

            try
            {
                bool includeCumulative = ChkIncludeCumulativeUpdates.IsChecked == true;
                bool ok = await SetupExecutor.RunWindowsAndDriverUpdatesAsync(
                    _previewMode,
                    includeCumulative,
                    (pct, headline, detail, btnLabel) => Dispatcher.Invoke(() =>
                    {
                        TxtUpdateHeadline.Text = headline;
                        TxtUpdateDetail.Text = detail;
                        TxtUpdatePct.Text = pct + "%";
                        if (!string.IsNullOrEmpty(btnLabel) && _updatesRunning)
                        {
                            BtnRunUpdates.Content = btnLabel;
                        }
                        double frac = Math.Max(0.02, Math.Min(1.0, pct / 100.0));
                        UpdateProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(frac, TimeSpan.FromMilliseconds(180))
                        {
                            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                        });
                    }),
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
                _updatesRunning = false;
                BtnRunUpdates.IsEnabled = true;
                ChkIncludeCumulativeUpdates.IsEnabled = true;
            }
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e)
        {
            if (_currentStep > 0 && _currentStep < 5)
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
                await BeginApplyAsync();
                return;
            }
            if (_currentStep == 5 && _setupFinished)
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
                    }
                }
                Close();
            }
        }

        private async System.Threading.Tasks.Task BeginApplyAsync()
        {
            var region = ListRegions.SelectedItem as RegionOption ?? SetupCatalog.Regions[0];
            var keyboard = ListKeyboards.SelectedItem as KeyboardOption ?? SetupCatalog.Keyboards[0];
            string acc = TxtAccountName.Text.Trim();
            string pc = TxtPcName.Text.Trim();
            string pwd = PwdPrimary.Password;
            bool clip = ChkClipboard.IsChecked == true;
            bool sense = ChkStorageSense.IsChecked == true;
            bool classic = ChkClassicMenu.IsChecked == true;

            _needsRebootAfterSetup = await SetupExecutor.ExecuteAsync(
                _plan, region, keyboard, acc, pc, pwd, clip, sense, classic, _previewMode,
                (pct, msg) => Dispatcher.Invoke(() =>
                {
                    TxtApplyDetail.Text = msg;
                    TxtApplyPct.Text = pct + "%";
                    double frac = Math.Max(0.04, Math.Min(1.0, pct / 100.0));
                    ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(frac, TimeSpan.FromMilliseconds(180))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
                }));

            _setupFinished = true;
            TxtApplyHeading.Text = "Your PC is ready";
            TxtApplyDetail.Text = _needsRebootAfterSetup
                ? "Your account, region, theme, and icons are saved. Restart once to sign directly into your new desktop."
                : "Microsoft Defender, Windows Update, and Microsoft Store remain active alongside your preferences.";
            UpdateArtwork(5, animate: true);
            BtnPrimary.Content = _needsRebootAfterSetup ? "Restart & enter desktop" : "Start using Windows";
            BtnPrimary.MinWidth = 196;
            BtnPrimary.Visibility = Visibility.Visible;
        }

        private static ScaleTransform EnsureMutableScale(Button btn)
        {
            btn.RenderTransformOrigin = new Point(0.5, 0.5);
            if (btn.RenderTransform is ScaleTransform existing && !existing.IsFrozen) return existing;
            var fresh = new ScaleTransform(1.0, 1.0);
            btn.RenderTransform = fresh;
            return fresh;
        }

        private void Button_PressDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is Button btn)
            {
                var st = EnsureMutableScale(btn);
                var dur = TimeSpan.FromMilliseconds(90);
                st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, dur) { EasingFunction = StrongEaseOut }, HandoffBehavior.SnapshotAndReplace);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, dur) { EasingFunction = StrongEaseOut }, HandoffBehavior.SnapshotAndReplace);
            }
        }

        private void Button_PressUp(object sender, MouseEventArgs e)
        {
            if (sender is Button btn)
            {
                var st = EnsureMutableScale(btn);
                var dur = TimeSpan.FromMilliseconds(140);
                st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, dur) { EasingFunction = StrongEaseOut }, HandoffBehavior.SnapshotAndReplace);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, dur) { EasingFunction = StrongEaseOut }, HandoffBehavior.SnapshotAndReplace);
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
