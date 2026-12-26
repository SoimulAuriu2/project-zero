using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ZeroBuilder.Setup
{
    public partial class WingetInstallWindow : Window
    {
        private readonly bool _previewMode;
        private readonly IReadOnlyList<string> _appIds;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private Task<SetupExecutor.WingetQueueResult>? _installTask;
        private bool _completed;
        private bool _cancelling;
        private string? _scriptFolder;

        public WingetInstallWindow(bool previewMode, IReadOnlyList<string> appIds)
        {
            InitializeComponent();
            ApplySystemTheme();
            _previewMode = previewMode;
            _appIds = appIds;

            Loaded += OnLoaded;
            Closed += (_, _) =>
            {
                try { _cts.Cancel(); } catch { }
            };
        }

        private void ApplySystemTheme()
        {
            bool useLight = false;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key?.GetValue("AppsUseLightTheme") is int v)
                    {
                        useLight = v == 1;
                    }
                }
            }
            catch { }

            if (!useLight) return;

            Resources["CardBgBrush"] = FreezeBrush(0xFF, 0xFF, 0xFF);
            Resources["CardBorderBrush"] = FreezeBrush(0xDC, 0xD5, 0xEC);
            Resources["InkPrimaryBrush"] = FreezeBrush(0x17, 0x14, 0x22);
            Resources["InkMutedBrush"] = FreezeBrush(0x5C, 0x56, 0x70);
            Resources["AccentBrush"] = FreezeBrush(0x25, 0x63, 0xEB);
            Resources["AccentTextBrush"] = FreezeBrush(0x1D, 0x4E, 0xD8);
            Resources["TrackBgBrush"] = FreezeBrush(0xE8, 0xEC, 0xF5);
            Resources["BtnBgBrush"] = FreezeBrush(0xF8, 0xFA, 0xFC);
            Resources["BtnHoverBrush"] = FreezeBrush(0xEE, 0xF2, 0xF9);
            Resources["BtnPressedBrush"] = FreezeBrush(0xE2, 0xE8, 0xF0);
            Resources["BtnBorderBrush"] = FreezeBrush(0xD5, 0xDC, 0xE8);
        }

        private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            var area = SystemParameters.WorkArea;
            Left = Math.Max(area.Left + 12, area.Right - ActualWidth - 18);
            Top = Math.Max(area.Top + 12, area.Bottom - ActualHeight - 18);

            _installTask = SetupExecutor.RunWingetInstallQueueAsync(
                _previewMode,
                _appIds,
                (pct, headline, detail) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_cancelling) return;
                    TxtHeadline.Text = headline;
                    TxtDetail.Text = detail;
                    TxtPct.Text = pct + "%";
                    double trackW = Track.ActualWidth > 0 ? Track.ActualWidth : 346.0;
                    Fill.Width = pct <= 0 ? 0.0 : Math.Max(8.0, Math.Min(trackW, Math.Round(trackW * (pct / 100.0))));
                })),
                _cts.Token);

            SetupExecutor.WingetQueueResult? res = null;
            try
            {
                res = await _installTask;
            }
            catch { }

            _completed = true;
            if (_cancelling)
            {
                Close();
                return;
            }

            if (res != null && (res.WasOffline || res.SucceededCount < res.TotalCount))
            {
                _scriptFolder = !string.IsNullOrWhiteSpace(res.ScriptPath)
                    ? Path.GetDirectoryName(res.ScriptPath)
                    : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                BtnOpenFolder.Visibility = Visibility.Visible;
                BtnAction.Content = "Close";
                return;
            }

            BtnAction.Content = "Done";
            await Task.Delay(2200);
            Close();
        }

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string folder = !string.IsNullOrWhiteSpace(_scriptFolder) && Directory.Exists(_scriptFolder)
                    ? _scriptFolder!
                    : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
            catch { }
        }

        private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private async void BtnAction_Click(object sender, RoutedEventArgs e)
        {
            if (_completed)
            {
                Close();
                return;
            }

            if (_cancelling) return;
            _cancelling = true;
            BtnAction.IsEnabled = false;
            BtnAction.Content = "Cancelling...";
            TxtHeadline.Text = "Cancelling starter app install...";
            TxtDetail.Text = "Stopping Winget and any active installer cleanly...";
            try { _cts.Cancel(); } catch { }

            if (_installTask != null)
            {
                try { await Task.WhenAny(_installTask, Task.Delay(6000)); } catch { }
            }
            Close();
        }
    }
}
