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
