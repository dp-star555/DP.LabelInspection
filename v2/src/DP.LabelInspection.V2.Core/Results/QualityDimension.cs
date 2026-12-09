namespace DP.LabelInspection.V2.Results;

/// <summary>一个字在某个质量维度上的测量与等级。</summary>
public sealed class DimensionScore
{
    public string Key { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>主要测量值（含义见 <see cref="Note"/>）；无单一数值时为 null。</summary>
    public double? Value { get; set; }

    /// <summary>0–4。</summary>
    public double Grade { get; set; }

    public string? Note { get; set; }
}

/// <summary>
/// 区域在某个维度上的汇总：最差的字、平均等级、测到了几个字。
/// <see cref="Graded"/> 为 false 的维度只做分析，不计入区域等级（尚无足够现场数据确定阈值，或属于识别方面）。
/// </summary>
public sealed class DimensionSummary
{
    public string Key { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>所属方面：印刷质量或识别。</summary>
    public EFindingAspect Aspect { get; set; } = EFindingAspect.PrintQuality;

    public int Measured { get; set; }

    public double WorstGrade { get; set; }

    public double MeanGrade { get; set; }

    /// <summary>最差的字在逐字列表里的序号。</summary>
    public int? WorstIndex { get; set; }

    public string? WorstChar { get; set; }

    public bool Graded { get; set; }

    public string? Note { get; set; }
}
