using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Wpf.Controls;

namespace DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

/// <summary>业务判定 → 通用色调/文字（控件层不认识 EVerdict）。</summary>
public static class VerdictPresentation
{
    public static Tone ToTone(EVerdict? v)
    {
        return v switch
        {
            EVerdict.Pass => Tone.Ok,
            EVerdict.Review => Tone.Review,
            EVerdict.Fail => Tone.Ng,
            EVerdict.Error => Tone.Error,
            _ => Tone.Neutral,
        };
    }

    public static string ToText(EVerdict? v)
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

    public static Tone GradeTone(EGrade g)
    {
        return g switch
        {
            EGrade.A or EGrade.B => Tone.Ok,
            EGrade.C => Tone.Review,
            _ => Tone.Ng,
        };
    }
}

/// <summary>
/// 下拉框里的枚举显示为中文（区域类型、判定、比较方式、数据来源、码制“自动”）。
/// 用法：ComboBox.ItemTemplate 用 <c>{StaticResource EnumItem}</c>（编辑器资源里定义）。
/// </summary>
[System.Windows.Data.ValueConversion(typeof(object), typeof(string))]
public sealed class DisplayTextConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, System.Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        return value switch
        {
            null => "",
            Zones.EZoneKind k => Zones.EZoneKindExtensions.ToDisplay(k),
            EVerdict v => VerdictPresentation.ToText(v),
            Data.EMatchMode m => m switch
            {
                Data.EMatchMode.Exact => "完全一致",
                Data.EMatchMode.IgnoreCase => "忽略大小写",
                Data.EMatchMode.IgnoreWhitespace => "忽略空格",
                Data.EMatchMode.Normalized => "归一化",
                Data.EMatchMode.Contains => "包含",
                _ => m.ToString(),
            },
            Data.EBindingSource s => s == Data.EBindingSource.Job ? "下发数据" : "区域",
            Engines.EBarcodeSymbology b => b == Engines.EBarcodeSymbology.Unknown ? "自动识别" : b.ToString(),
            _ => value.ToString() ?? "",
        };
    }

    public object ConvertBack(object? value, System.Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        throw new System.NotSupportedException();
    }
}
