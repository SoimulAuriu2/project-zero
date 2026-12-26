using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ZeroBuilder.UI.Helpers;
using ZeroBuilder.UI.ViewModels;

namespace ZeroBuilder.UI;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        WindowNativeHelper.ApplyDarkWindowChrome(this);
        SourceInitialized += (_, _) => FitWindowToWorkArea(center: true, scaleFactor: 0.92);
        PreviewKeyDown += OnWindowPreviewKeyDown;
        StateChanged += OnWindowStateChanged;
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                AnimateActiveView(vm.SelectedNavIndex);
            }
        };
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F11 || e.IsRepeat) return;

        var work = SystemParameters.WorkArea;
        var exceedsWorkArea =
            ActualWidth >= work.Width * 0.96 ||
            ActualHeight >= work.Height * 0.96 ||
            Top < work.Top - 2 ||
            Left < work.Left - 2 ||
            Left + ActualWidth > work.Right + 2 ||
            Top + ActualHeight > work.Bottom + 2;

        if (WindowState == WindowState.Maximized || exceedsWorkArea)
        {
            WindowState = WindowState.Normal;
            FitWindowToWorkArea(center: true, scaleFactor: 0.84);
        }
        else
        {
            WindowState = WindowState.Maximized;
        }

        e.Handled = true;
    }

    private void FitWindowToWorkArea(bool center, double scaleFactor = 0.92)
    {
        var work = SystemParameters.WorkArea;
        if (work.Width <= 0 || work.Height <= 0) return;

        // Dynamically lower minimums on very small displays or high DPI scaling (e.g. 1080p TV at 150%).
        var effectiveMinW = Math.Min(760, Math.Max(480, work.Width * 0.90));
        var effectiveMinH = Math.Min(500, Math.Max(360, work.Height * 0.86));
        MinWidth = effectiveMinW;
        MinHeight = effectiveMinH;

        var targetW = Math.Min(1180, work.Width * scaleFactor);
        var targetH = Math.Min(740, work.Height * Math.Min(scaleFactor, 0.90));
        targetW = Math.Max(effectiveMinW, Math.Min(targetW, work.Width));
        targetH = Math.Max(effectiveMinH, Math.Min(targetH, work.Height));

        Width = targetW;
        Height = targetH;

        if (center)
        {
            var left = work.Left + (work.Width - targetW) * 0.5;
            var top = work.Top + (work.Height - targetH) * 0.5;
            Left = Math.Max(work.Left, Math.Min(left, work.Right - targetW));
            Top = Math.Max(work.Top, Math.Min(top, work.Bottom - targetH));
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainViewModel oldVm)
        {
            oldVm.PropertyChanged -= OnViewModelPropertyChanged;
        }
        if (e.NewValue is MainViewModel newVm)
        {
            newVm.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm) return;

        if (e.PropertyName == nameof(MainViewModel.SelectedNavIndex))
        {
            AnimateActiveView(vm.SelectedNavIndex);
        }
        else if (e.PropertyName == nameof(MainViewModel.SelectedModification) && ModInspectorCard is not null)
        {
            MotionHelper.AnimateSubtleSettle(ModInspectorCard);
        }
        else if (e.PropertyName == nameof(MainViewModel.IsPreBuildDiffExpanded) && vm.IsPreBuildDiffExpanded && PreBuildDiffExpandedPanel is not null)
        {
            MotionHelper.AnimateSubtleSettle(PreBuildDiffExpandedPanel);
        }
        else if (e.PropertyName is nameof(MainViewModel.IsBusy)
              or nameof(MainViewModel.IsoSummary)
              or nameof(MainViewModel.HasEditions))
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
            {
                RootFrame?.InvalidateVisual();
                InvalidateVisual();
            });
        }
    }

    private void AnimateActiveView(int index)
    {
        UIElement? target = index switch
        {
            0 => View0Panel,
            1 => View1Panel,
            2 => ViewPrivacyPanel,
            3 => View2Panel,
            4 => View3Panel,
            5 => View4Panel,
            6 => View5Panel,
            _ => null
        };

        if (target is not null)
        {
            MotionHelper.AnimateEntrance(target);
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        var isMax = WindowState == WindowState.Maximized;
        RootFrame.BorderThickness = isMax ? new Thickness(7) : new Thickness(1);
        if (MaximizeGlyph is not null && RestoreGlyph is not null)
        {
            MaximizeGlyph.Visibility = isMax ? Visibility.Collapsed : Visibility.Visible;
            RestoreGlyph.Visibility = isMax ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        bool busy = DataContext is MainViewModel vm && vm.IsBusy;
        var hasIso = !busy &&
                     e.Data.GetDataPresent(DataFormats.FileDrop) &&
                     e.Data.GetData(DataFormats.FileDrop) is string[] files &&
                     files.Length > 0 &&
                     files[0].EndsWith(".iso", StringComparison.OrdinalIgnoreCase);

        e.Effects = hasIso ? DragDropEffects.Copy : DragDropEffects.None;
        if (hasIso && DropZoneBorder is not null)
        {
            DropZoneBorder.BorderBrush = (Brush)FindResource("SapphireBrush");
            DropZoneBorder.Background = (Brush)FindResource("ElevatedBrush");
        }
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        ResetDropZoneHighlight();
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        ResetDropZoneHighlight();
        if (DataContext is not MainViewModel vm || vm.IsBusy) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            vm.SetIsoFromDrop(files[0]);
        }
    }

    private void ResetDropZoneHighlight()
    {
        if (DropZoneBorder is null) return;
        DropZoneBorder.BorderBrush = (Brush)FindResource("HeroBorderBrush");
        DropZoneBorder.Background = (Brush)FindResource("HeroSurfaceBrush");
    }
}
