using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Recipes;

/// <summary>判定策略：把“不确定”情况映射为 Review 或 Fail，由现场决定严格程度。</summary>
public sealed class InspectionPolicy
{
    /// <summary>配方有数据绑定但本次没有下发数据。</summary>
    public EVerdict MissingJobData { get; set; } = EVerdict.Fail;

    /// <summary>识别置信度不足。</summary>
    public EVerdict LowConfidence { get; set; } = EVerdict.Review;

    /// <summary>
    /// 能正确读出（内容也对）、但打印质量低于要求时的判定。识别与质量分开：默认仍判 NG（按要求等级出货），
    /// 只要求“读得出”的现场可设为 Review 或 Pass，质量照常输出、照常进趋势。
    /// </summary>
    public EVerdict QualityBelowMinWhenReadable { get; set; } = EVerdict.Fail;

    /// <summary>
    /// 是否测识别余量：读出后再在逐级变差（降反差、模糊、噪声）的图上重读，看还能撑几级。
    /// 每个能读的区域最多多读 4 次，默认关闭；开启后余量结果写入 <see cref="Results.Recognition.Margin"/>。
    /// </summary>
    public bool MeasureRecognitionMargin { get; set; }

    /// <summary>识别余量 ≤ 1 级（稍微变差就会读不出）时的判定。识别方面，不影响印刷质量等级。</summary>
    public EVerdict LowRecognitionMargin { get; set; } = EVerdict.Review;

    /// <summary>识别引擎与第二识别方法（字库模板逐字分类）结论不一致时的判定。</summary>
    public EVerdict RecognitionDisagreement { get; set; } = EVerdict.Review;

    /// <summary>成像条件差（对比度/清晰度不足）。</summary>
    public EVerdict PoorImage { get; set; } = EVerdict.Review;

    /// <summary>字符粘连/断笔/漏印，字符身份来自固定期望值时的判定。</summary>
    public EVerdict CharacterStructure { get; set; } = EVerdict.Fail;

    /// <summary>
    /// 字符身份来自识别结果时的粘连/断笔/漏印/多印判定：识别本身可能读错，成像差（过曝、反光）也会让笔画断开，
    /// 默认只复核、不计入质量等级；设为 Pass 则只在逐字结果里标出。
    /// </summary>
    public EVerdict CharacterStructureFromOcr { get; set; } = EVerdict.Review;

    /// <summary>单区域超时（毫秒），0 不限。</summary>
    public int ZoneTimeoutMs { get; set; } = 5000;

    /// <summary>区域并行度。</summary>
    public int MaxParallelZones { get; set; } = 4;

    /// <summary>自动绑定的最低相似度：低于此值认为“字段未找到”，高于此值但不完全相同判“不一致”。</summary>
    public double AutoBindMinSimilarity { get; set; } = 0.5;
}
