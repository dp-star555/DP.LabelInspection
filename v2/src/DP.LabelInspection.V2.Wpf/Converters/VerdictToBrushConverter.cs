using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Wpf.Converters;

public sealed class VerdictToBrushConverter : IValueConverter
{
    public static readonly SolidColorBrush PassBrush = Frozen(Color.FromRgb(0x2E, 0xA0, 0x43));
    public static readonly SolidColorBrush ReviewBrush = Frozen(Color.FromRgb(0xE0, 0x9B, 0x1A));
    public static readonly SolidColorBrush FailBrush = Frozen(Color.FromRgb(0xD9, 0x3A, 0x3A));
    public static readonly SolidColorBrush ErrorBrush = Frozen(Color.FromRgb(0x8E, 0x44, 0xAD));
    public static readonly SolidColorBrush NoneBrush = Frozen(Color.FromRgb(0x70, 0x70, 0x70));

    public static SolidColorBrush For(EVerdict? v)
    {
        return v switch
        {
            EVerdict.Pass => PassBrush,
            EVerdict.Review => ReviewBrush,
            EVerdict.Fail => FailBrush,
            EVerdict.Error => ErrorBrush,
            _ => NoneBrush,
        };
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return For(value as EVerdict?);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
