using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ZeroBuilder.Control
{
    public partial class WingetCornerWindow : Window
    {
        private readonly IReadOnlyList<(string Id, string Name)> _apps;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private bool _completed;
        private volatile bool _closing;

        public (int Succeeded, int Total, bool Cancelled, string Summary) Result { get; private set; }

        public WingetCornerWindow(IReadOnlyList<(string Id, string Name)> apps)
        {
            InitializeComponent();
            _apps = apps;
            Loaded += WingetCornerWindow_Loaded;
            SizeChanged += (_, _) => PositionBottomRight();
            Closed += (_, _) =>
            {
                _closing = true;
                try { _cts.Cancel(); } catch { }
                try { _cts.Dispose(); } catch { }
            };
        }

        private void PositionBottomRight()
        {
            var area = SystemParameters.WorkArea;
            Left = Math.Max(area.Left + 12, area.Right - ActualWidth - 20);
            Top = Math.Max(area.Top + 12, area.Bottom - ActualHeight - 20);
        }

        private async void WingetCornerWindow_Loaded(object sender, RoutedEventArgs e)
        {
            PositionBottomRight();
            MotionHelper.AnimateToastIn(CardBorder);

            try
            {
                Result = await ControlEngine.InstallWingetAppsAsync(
                    _apps,
                    (pct, headline, detail) =>
                    {
                        if (_closing) return;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_closing || !IsLoaded) return;
                            TxtPct.Text = $"{pct}%";
                            TxtHeadline.Text = headline;
                            TxtDetail.Text = detail;
                            MotionHelper.AnimateScaleProgress(ProgressScale, pct / 100.0);
                        }));
                    },
                    _cts.Token);
            }
            catch (Exception ex)
            {
                Result = (0, _apps.Count, false, "Winget install failed: " + ex.Message);
                TxtHeadline.Text = "Starter app install failed";
                TxtDetail.Text = ex.Message;
            }

            _completed = true;
            if (_closing || Result.Cancelled)
            {
                Close();
                return;
            }

            bool allOk = Result.Total > 0 && Result.Succeeded == Result.Total;
            FillBar.Background = allOk
                ? new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99))
                : new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24));

            if (allOk)
            {
                BtnAction.Content = "Done";
                await Task.Delay(2200);
                if (IsLoaded) Close();
            }
            else
            {
                BtnAction.Content = "Close";
            }
        }

        private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState.Minimized;

        private void BtnAction_Click(object sender, RoutedEventArgs e)
        {
            if (_completed)
            {
                Close();
                return;
            }

            _closing = true;
            BtnAction.IsEnabled = false;
            TxtHeadline.Text = "Cancelling starter app install...";
            TxtDetail.Text = "Already installed apps will remain on your PC.";
            try { _cts.Cancel(); } catch { }
        }
    }
}
