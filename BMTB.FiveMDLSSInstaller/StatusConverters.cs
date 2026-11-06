using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller;

/// Status is never communicated by colour alone: each level also has its own icon.
public sealed class StatusLevelToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value is StatusLevel level ? level : StatusLevel.Neutral;

        var resource = key switch
        {
            StatusLevel.Success => "AccentBrush",
            StatusLevel.Warning => "WarningBrush",
            StatusLevel.Error => "ErrorBrush",
            StatusLevel.Working => "TextSecondaryBrush",
            _ => "TextDisabledBrush"
        };

        return Application.Current?.TryFindResource(resource) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StatusLevelToIconConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value is StatusLevel level ? level : StatusLevel.Neutral;

        var resource = key switch
        {
            StatusLevel.Success => "IconCheck",
            StatusLevel.Warning => "IconWarning",
            StatusLevel.Error => "IconError",
            StatusLevel.Working => "IconDot",
            _ => "IconCircle"
        };

        return Application.Current?.TryFindResource(resource) as Geometry;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class PackageNameConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is DlssPackageType package ? package.DisplayName() + " Package" : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class BackupTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? "Available" : "Automatic";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// Highlights the active step of the compact top stepper.
public sealed class StepStateToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not int current || parameter is not string text || !int.TryParse(text, out var step))
        {
            return Application.Current?.TryFindResource("TextDisabledBrush") as Brush ?? Brushes.Gray;
        }

        var resource = current == step
            ? "AccentBrush"
            : current > step
                ? "TextSecondaryBrush"
                : "TextDisabledBrush";

        return Application.Current?.TryFindResource(resource) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
