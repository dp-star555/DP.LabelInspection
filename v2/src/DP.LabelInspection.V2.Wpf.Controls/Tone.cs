using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace DP.LabelInspection.V2.Wpf.Controls;

/// <summary>语义色调。控件只认色调，不认识“判定”等业务枚举；业务层负责把判定映射为色调。</summary>
public enum Tone
{
    Neutral,
    Ok,
    Ng,
    Review,
    Error,
    Imaging,
    Accent,
}

/// <summary>色调对应的画刷（全部冻结，可跨线程使用）。</summary>
public static class ToneBrushes
{
    private static readonly SolidColorBrush[] FillBrushes = Make("#8C95A1", "#15803D", "#C62828", "#B45309", "#6D28D9", "#0369A1", "#1D4ED8");
    private static readonly SolidColorBrush[] SoftBrushes = Make("#EEF0F3", "#E7F4EC", "#FDECEC", "#FFF4E5", "#F1EAFE", "#E0F2FE", "#EEF3FD");
    private static readonly SolidColorBrush[] TextBrushes = Make("#57606A", "#0F5E2E", "#8E1B1B", "#8A4B00", "#5B21B6", "#075985", "#1E3A8A");

    /// <summary>实色：标记框、判定徽章背景。</summary>
    public static SolidColorBrush Fill(Tone tone)
    {
        return FillBrushes[(int)tone];
    }

    /// <summary>浅底：标签/行背景。</summary>
    public static SolidColorBrush Soft(Tone tone)
    {
        return SoftBrushes[(int)tone];
    }

    /// <summary>浅底上的文字色。</summary>
    public static SolidColorBrush Text(Tone tone)
    {
        return TextBrushes[(int)tone];
    }

    private static SolidColorBrush[] Make(params string[] colors)
    {
        var result = new SolidColorBrush[colors.Length];
        for (int i = 0; i < colors.Length; i++)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
            b.Freeze();
            result[i] = b;
        }

        return result;
    }
}

/// <summary>Tone → Brush。ConverterParameter：Fill（默认）/ Soft / Text。</summary>
[ValueConversion(typeof(Tone), typeof(Brush))]
public sealed class ToneToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        Tone tone = value is Tone t ? t : Tone.Neutral;
        return (parameter as string) switch
        {
            "Soft" => ToneBrushes.Soft(tone),
            "Text" => ToneBrushes.Text(tone),
            _ => ToneBrushes.Fill(tone),
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}

/// <summary>数值乘以参数（视窗内按缩放反算线宽、字号、手柄大小）。</summary>
public sealed class ScaleConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double v = value is double d ? d : 1;
        double k = parameter is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double p) ? p : 1;
        return v * k;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}

/// <summary>bool → Visibility；参数 "Invert" 取反。</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool v = value is bool b && b;
        if (parameter as string == "Invert")
        {
            v = !v;
        }

        return v ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool v = value is System.Windows.Visibility vis && vis == System.Windows.Visibility.Visible;
        return parameter as string == "Invert" ? !v : v;
    }
}

/// <summary>null/空字符串 → Collapsed。</summary>
public sealed class EmptyToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool empty = value == null || (value is string s && s.Length == 0) || (value is int i && i == 0);
        if (parameter as string == "Invert")
        {
            empty = !empty;
        }

        return empty ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
