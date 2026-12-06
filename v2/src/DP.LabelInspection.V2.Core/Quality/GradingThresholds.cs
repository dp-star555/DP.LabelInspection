namespace DP.LabelInspection.V2.Quality;

/// <summary>
/// 各评分参数的分级阈值。码类参数取自 ISO/IEC 15416 / 15415；
/// 字符、图形、空白为自研经验阈值（已在设计文档列出，可按产线样本校准）。
/// </summary>
public static class GradingThresholds
{
    // ---- ISO 15416 一维码（反射率单位：%） ----
    public static readonly GradeThresholds SymbolContrast = new(70, 55, 40, 20, true);
    public static readonly GradeThresholds LinearModulation = new(0.70, 0.60, 0.50, 0.40, true);
    public static readonly GradeThresholds LinearDefects = new(0.15, 0.20, 0.25, 0.30, false);
    public static readonly GradeThresholds LinearDecodability = new(0.62, 0.50, 0.37, 0.25, true);
    public const double MinEdgeContrast = 15;

    // ---- ISO 15415 二维码 ----
    public static readonly GradeThresholds MatrixModulation = new(0.50, 0.40, 0.30, 0.20, true);
    public static readonly GradeThresholds AxialNonUniformity = new(0.06, 0.08, 0.10, 0.12, false);
    public static readonly GradeThresholds GridNonUniformity = new(0.38, 0.50, 0.63, 0.75, false);

    // ---- 字符（自研） ----
    public static readonly GradeThresholds TextEdgeSharpness = new(0.45, 0.35, 0.25, 0.15, true);
    public static readonly GradeThresholds TextStrokeVariation = new(0.12, 0.18, 0.25, 0.35, false);
    public static readonly GradeThresholds TextVoidRatio = new(0.01, 0.03, 0.06, 0.10, false);
    public static readonly GradeThresholds TextSpotRatio = new(0.004, 0.01, 0.02, 0.04, false);
    public static readonly GradeThresholds TextConfidence = new(0.95, 0.90, 0.80, 0.60, true);

    // ---- 图形（自研） ----
    public static readonly GradeThresholds GraphicCorrelation = new(0.95, 0.90, 0.85, 0.75, true);

    /// <summary>缺陷面积 / 允许面积。</summary>
    public static readonly GradeThresholds DefectAreaRatio = new(0.25, 0.50, 0.75, 1.0, false);
}
