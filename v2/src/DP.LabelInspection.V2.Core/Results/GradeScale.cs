using System;

namespace DP.LabelInspection.V2.Results;

/// <summary>等级换算。0–4 连续分 → 字母等级（ISO/IEC 15415/15416 取整规则）；0–100 分与 0–4 线性对应。</summary>
public static class GradeScale
{
    public static EGrade ToLetter(double numeric)
    {
        if (numeric >= 3.5)
        {
            return EGrade.A;
        }

        if (numeric >= 2.5)
        {
            return EGrade.B;
        }

        if (numeric >= 1.5)
        {
            return EGrade.C;
        }

        if (numeric >= 0.5)
        {
            return EGrade.D;
        }

        return EGrade.F;
    }

    public static double ToScore(double numeric)
    {
        return Math.Round(Math.Clamp(numeric, 0, 4) * 25.0, 1);
    }

    /// <summary>“越大越好”的指标：按 A/B/C/D 下限分段线性插值成 0–4 连续分。</summary>
    public static double HigherIsBetter(double value, double a, double b, double c, double d)
    {
        if (value >= a)
        {
            return 4;
        }

        if (value >= b)
        {
            return 3 + (value - b) / (a - b);
        }

        if (value >= c)
        {
            return 2 + (value - c) / (b - c);
        }

        if (value >= d)
        {
            return 1 + (value - d) / (c - d);
        }

        return d <= 0 ? 0 : Math.Max(0, value / d);
    }

    /// <summary>“越小越好”的指标：按 A/B/C/D 上限分段线性插值成 0–4 连续分。</summary>
    public static double LowerIsBetter(double value, double a, double b, double c, double d)
    {
        return HigherIsBetter(-value, -a, -b, -c, -d);
    }

    /// <summary>离散等级（ISO 参数按区间取等级，不插值）。</summary>
    public static double Discrete(double continuous)
    {
        return Math.Floor(Math.Clamp(continuous, 0, 4));
    }
}
