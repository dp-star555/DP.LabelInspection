namespace DP.LabelInspection.V2.Trends;

public enum ETrendAlertKind
{
    /// <summary>比基线明显下降。</summary>
    Drop,

    /// <summary>平均等级已接近要求的下限。</summary>
    NearLimit,

    /// <summary>持续下滑，预计若干张后跌破下限。</summary>
    Forecast,

    /// <summary>尺寸类参数（宽高比、印刷增益）偏离基线。</summary>
    Drift,
}

/// <summary>一条质量趋势预警。只是提醒，不改变本张标签的判定。</summary>
public sealed class TrendAlert
{
    public string ZoneId { get; set; } = "";

    public string ZoneName { get; set; } = "";

    /// <summary>参数键；综合等级为 <c>_overall</c>。</summary>
    public string MetricKey { get; set; } = "";

    public string MetricName { get; set; } = "";

    public ETrendAlertKind Kind { get; set; }

    /// <summary>基线平均值（等级类为 0–4）。</summary>
    public double Baseline { get; set; }

    /// <summary>最近窗口平均值。</summary>
    public double Current { get; set; }

    /// <summary>预计还有多少张跌破下限（只有 Forecast 有）。</summary>
    public double? LabelsToLimit { get; set; }

    /// <summary>参与计算的最近样本数。</summary>
    public int Samples { get; set; }

    /// <summary>本张才出现（上一张还没有）的预警；宿主可以只在新出现时提醒操作员。</summary>
    public bool IsNew { get; set; }

    public string Message { get; set; } = "";

    /// <summary>可能原因与处理建议。</summary>
    public string? Hint { get; set; }

    public TrendAlert Copy(bool isNew)
    {
        var c = (TrendAlert)MemberwiseClone();
        c.IsNew = isNew;
        return c;
    }

    public override string ToString()
    {
        return Hint == null ? Message : $"{Message}。{Hint}";
    }
}
