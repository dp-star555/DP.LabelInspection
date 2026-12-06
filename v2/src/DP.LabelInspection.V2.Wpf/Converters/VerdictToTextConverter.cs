using System;
using System.Globalization;
using System.Windows.Data;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Wpf.Converters;

public sealed class VerdictToTextConverter : IValueConverter
{
    public static string For(EVerdict? v)
    {
        return v switch
        {
            EVerdict.Pass => "OK",
            EVerdict.Review => "复核",
            EVerdict.Fail => "NG",
            EVerdict.Error => "错误",
            _ => "—",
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
}
