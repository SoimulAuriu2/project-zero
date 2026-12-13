using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ZeroBuilder.Core.Models;

namespace ZeroBuilder.UI.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        var isNull = value is null || (value is string s && string.IsNullOrWhiteSpace(s));
        var visible = Invert ? !isNull : isNull;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class IndexEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int idx && parameter is string s && int.TryParse(s, out var target))
        {
            return idx == target;
        }
        return false;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool b && b && parameter is string s && int.TryParse(s, out var target))
        {
            return target;
        }
        return Binding.DoNothing;
    }
}

public sealed class IndexToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int idx && parameter is string s && int.TryParse(s, out var target))
        {
            return idx == target ? Visibility.Visible : Visibility.Collapsed;
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SeverityToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush PassBrush = CreateBrush("#34D399");
    private static readonly SolidColorBrush WarnBrush = CreateBrush("#FBBF24");
    private static readonly SolidColorBrush FailBrush = CreateBrush("#FB7185");
    private static readonly SolidColorBrush InfoBrush = CreateBrush("#3B82F6");

    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) =>
        value switch
        {
            PreflightSeverity.Pass => PassBrush,
            PreflightSeverity.Warning => WarnBrush,
            PreflightSeverity.Fail => FailBrush,
            _ => InfoBrush
        };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static SolidColorBrush CreateBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

public sealed class CategoryToBadgeBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush SafeBg = CreateBrush("#122B23");
    private static readonly SolidColorBrush SafeFg = CreateBrush("#34D399");
    private static readonly SolidColorBrush OptBg = CreateBrush("#2E2411");
    private static readonly SolidColorBrush OptFg = CreateBrush("#FBBF24");
    private static readonly SolidColorBrush ProtBg = CreateBrush("#2D171F");
    private static readonly SolidColorBrush ProtFg = CreateBrush("#FB7185");

    public bool IsForeground { get; set; }

    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        var cat = value is ModificationCategory c ? c : ModificationCategory.B_Optional;
        return cat switch
        {
            ModificationCategory.A_Safe => IsForeground ? SafeFg : SafeBg,
            ModificationCategory.C_Protected => IsForeground ? ProtFg : ProtBg,
            _ => IsForeground ? OptFg : OptBg
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static SolidColorBrush CreateBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
