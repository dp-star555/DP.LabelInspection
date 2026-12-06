namespace DP.LabelInspection.V2.Results;

/// <summary>一条数据绑定的校验结果。</summary>
public sealed class BindingResult
{
    public string BindingName { get; set; } = "";

    /// <summary>来源描述，例如 job:PartNo 或 zone:barcode-1。</summary>
    public string Source { get; set; } = "";

    /// <summary>实际匹配到的区域（自动绑定时由内容匹配决定）。</summary>
    public string? ZoneId { get; set; }

    public string? Expected { get; set; }

    public string? Actual { get; set; }

    /// <summary>0–1 文本相似度。</summary>
    public double Similarity { get; set; }

    /// <summary>是否由内容自动配对得到区域。</summary>
    public bool AutoAssigned { get; set; }

    public EVerdict Verdict { get; set; }

    public string Code { get; set; } = "";

    public string Message { get; set; } = "";
}
