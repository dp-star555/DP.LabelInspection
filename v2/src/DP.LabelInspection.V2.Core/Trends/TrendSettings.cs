namespace DP.LabelInspection.V2.Trends;

/// <summary>质量趋势预警参数，随配方保存。</summary>
public sealed class TrendSettings
{
    /// <summary>启用趋势记录与预警（只记录，不改变单张判定）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>基线张数：开机或重置后的前 N 张（视为当前打印状态良好）。</summary>
    public int BaselineCount { get; set; } = 30;

    /// <summary>当前水平取最近多少张的平均。</summary>
    public int Window { get; set; } = 20;

    /// <summary>比基线下降多少级（0–4 制）报警；0.75 级约 19 分。</summary>
    public double DropGrades { get; set; } = 0.75;

    /// <summary>综合等级平均值距要求下限不足这么多级时报“接近下限”。</summary>
    public double LimitMargin { get; set; } = 0.5;

    /// <summary>按当前下滑速度预计在这么多张内跌破下限时提前预警。</summary>
    public int ForecastLabels { get; set; } = 500;

    /// <summary>一维码宽高比相对基线漂移多少报警（横向压缩/拉伸的苗头）。</summary>
    public double AspectDrift { get; set; } = 0.04;

    /// <summary>印刷增益（模块宽倍数）相对基线变化多少报警。</summary>
    public double GrowthDrift { get; set; } = 0.15;

    public TrendSettings Clone()
    {
        return (TrendSettings)MemberwiseClone();
    }
}
