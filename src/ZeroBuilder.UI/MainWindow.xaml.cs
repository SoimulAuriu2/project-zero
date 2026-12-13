using System.ComponentModel;
using System.Windows;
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
        var hasIso = e.Data.GetDataPresent(DataFormats.FileDrop) &&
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
        if (DataContext is not MainViewModel vm) return;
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
