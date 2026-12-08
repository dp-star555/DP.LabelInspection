namespace DP.LabelInspection.V2.Quality;

/// <summary>阈值表：A/B/C/D 四个边界；HigherIsBetter 决定方向。</summary>
public readonly record struct GradeThresholds(double A, double B, double C, double D, bool HigherIsBetter)
{
    /// <summary>ISO 参数的离散等级（0..4）。</summary>
    public double Discrete(double value)
    {
        if (HigherIsBetter)
        {
            return value >= A ? 4 : value >= B ? 3 : value >= C ? 2 : value >= D ? 1 : 0;
        }

        return value <= A ? 4 : value <= B ? 3 : value <= C ? 2 : value <= D ? 1 : 0;
    }

    /// <summary>连续等级（分段线性），用于非 ISO 的自研评分，使分数随缺陷程度平滑变化。</summary>
    public double Continuous(double value)
    {
        return HigherIsBetter
            ? Results.GradeScale.HigherIsBetter(value, A, B, C, D)
            : Results.GradeScale.LowerIsBetter(value, A, B, C, D);
    }
}
