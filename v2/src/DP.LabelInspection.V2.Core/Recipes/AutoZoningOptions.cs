namespace DP.LabelInspection.V2.Recipes;

/// <summary>自动分区参数。</summary>
public sealed class AutoZoningOptions
{
    /// <summary>小于该面积（像素）的孤立墨迹视为杂点/污点。</summary>
    /// <summary>
    /// 读不出的码也按结构分区（褪色条码的条纹、二维码的定位图形/L 形边），随后因译码失败判 NG。
    /// 关闭后只有读得出的码才成为码区（读不出的会落入图形/文字区）。
    /// </summary>
    public bool DetectFadedCodes { get; set; } = true;

    /// <summary>
    /// 自动判断文字方向：文字行竖排（整张标签转了 90°）时先把图像旋正再检测，报告坐标换算回原图。
    /// 仅全自动分区且未使用整标良品模型时生效。
    /// </summary>
    public bool DetectOrientation { get; set; } = true;

    /// <summary>自动纠正小角度倾斜（±15° 内，贴标歪斜/相机安装角度）：按文字行与条码边的投影估计角度，旋正后检测。仅全自动分区且未使用整标良品模型时生效。</summary>
    public bool Deskew { get; set; } = true;

    /// <summary>噪声相对反差偏大时，找墨迹前先轻度平滑（只影响分区，不影响读码与评级）。</summary>
    public bool Denoise { get; set; } = true;

    /// <summary>先找出标签纸面，只在纸面内分区（排除底纸纹理、设备背景、黑边）。</summary>
    public bool DetectLabelRegion { get; set; } = true;

    public int NoiseArea { get; set; } = 6;

    /// <summary>自动区域中，杂点超过该面积判为“非预期墨迹”（实际下限取它与 (字高/6)² 的较大者，随印刷尺度自适应）。0 关闭杂墨检查。</summary>
    public int StrayInkArea { get; set; } = 25;

    /// <summary>字符合并为行的水平间隙系数（× 字高）。</summary>
    public double WordGapFactor { get; set; } = 0.9;

    /// <summary>最小字高（像素）。</summary>
    public int MinTextHeight { get; set; } = 6;

    /// <summary>自动区域默认启用质量评分。</summary>
    public bool GradeAutoZones { get; set; } = true;

    /// <summary>自动区域的默认最低等级（字母）。</summary>
    public Results.EGrade DefaultMinGrade { get; set; } = Results.EGrade.C;

    /// <summary>下发数据中没有任何字段与之匹配的自动对象如何处理。</summary>
    public Results.EVerdict UnmatchedObjectVerdict { get; set; } = Results.EVerdict.Pass;

    /// <summary>条码正下/上方的文字视为人读文本(HRI)，自动与条码交叉校验。</summary>
    public bool LinkHumanReadableText { get; set; } = true;
}
