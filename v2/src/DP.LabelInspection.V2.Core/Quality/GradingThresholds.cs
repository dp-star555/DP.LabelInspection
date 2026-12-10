using System;
using System.Text.Json.Serialization;

namespace DP.LabelInspection.V2.Quality;

/// <summary>
/// 评分参数分级阈值与反射率标定，随配方保存（<c>InspectionRecipe.Grading</c>），可按产线样本校准。
/// 码类参数默认值取自 ISO/IEC 15416 / 15415；字符、图形、空白为自研经验值。
/// </summary>
public sealed class GradingProfile
{
    /// <summary>默认实例（只读用途；需要修改请 new 一个）。</summary>
    public static GradingProfile Default { get; } = new();

    // ---- ISO 15416 一维码（反射率单位：%） ----
    public GradeThresholds SymbolContrast { get; set; } = new(70, 55, 40, 20, true);
    public GradeThresholds LinearModulation { get; set; } = new(0.70, 0.60, 0.50, 0.40, true);
    public GradeThresholds LinearDefects { get; set; } = new(0.15, 0.20, 0.25, 0.30, false);
    public GradeThresholds LinearDecodability { get; set; } = new(0.62, 0.50, 0.37, 0.25, true);
    public double MinEdgeContrast { get; set; } = 15;

    /// <summary>
    /// 一维码可靠测量所需的最小模块宽（像素）。低于该值时，调制比/缺陷度/可译码度主要反映相机采样而不是印刷，
    /// 只作参考、不参与等级（译码、反差、边缘反差、静区仍然评级）。
    /// </summary>
    public double MinModulePixels { get; set; } = 5;

    /// <summary>一维码宽高比相对标准值的偏差（横向压缩/拉伸，自研）。</summary>
    public GradeThresholds BarcodeWidthDeviation { get; set; } = new(0.03, 0.05, 0.08, 0.12, false);

    // ---- ISO 15415 二维码 ----
    public GradeThresholds MatrixModulation { get; set; } = new(0.50, 0.40, 0.30, 0.20, true);
    public GradeThresholds AxialNonUniformity { get; set; } = new(0.06, 0.08, 0.10, 0.12, false);
    public GradeThresholds GridNonUniformity { get; set; } = new(0.38, 0.50, 0.63, 0.75, false);

    // ---- 字符（自研） ----
    public GradeThresholds TextEdgeSharpness { get; set; } = new(0.45, 0.35, 0.25, 0.15, true);
    public GradeThresholds TextStrokeVariation { get; set; } = new(0.12, 0.18, 0.25, 0.35, false);
    public GradeThresholds TextVoidRatio { get; set; } = new(0.01, 0.03, 0.06, 0.10, false);
    public GradeThresholds TextSpotRatio { get; set; } = new(0.004, 0.01, 0.02, 0.04, false);
    public GradeThresholds TextConfidence { get; set; } = new(0.95, 0.90, 0.80, 0.60, true);

    /// <summary>单字笔画宽度相对本行中位数的偏差（逐字等级用）。</summary>
    public GradeThresholds TextCharStroke { get; set; } = new(0.20, 0.30, 0.40, 0.55, false);

    /// <summary>单字印刷反差信号 PCS =（局部纸面反射率 − 字墨反射率）/ 局部纸面反射率（ISO/IEC 30116 思路；与照明强弱无关）。</summary>
    public GradeThresholds TextPrintContrast { get; set; } = new(0.75, 0.60, 0.45, 0.30, true);

    /// <summary>同字笔画偏差：同一个字多次出现时，与其中位笔画宽度的相对偏差（同字比较不受字形差异影响，可以收紧）。</summary>
    public GradeThresholds TextSameCharStroke { get; set; } = new(0.08, 0.12, 0.17, 0.24, false);

    /// <summary>相对锐度：单字边缘锐度 / 全区中位锐度。整图模糊不影响，单字拖墨、虚印会明显偏低。</summary>
    public GradeThresholds TextRelativeSharpness { get; set; } = new(0.80, 0.70, 0.55, 0.40, true);

    /// <summary>同字尺寸偏差：同一个字多次出现时，宽或高与其中位值的相对偏差（挤窄、缩小）。</summary>
    public GradeThresholds TextSameCharSize { get; set; } = new(0.06, 0.10, 0.15, 0.22, false);

    /// <summary>易混余量：最像的另一个字的字库差异 − 与本字字库的差异（越大越不易认错）。识别方面。</summary>
    public GradeThresholds TextConfusionGap { get; set; } = new(0.30, 0.20, 0.12, 0.06, true);

    /// <summary>单字墨色不均：笔画内部灰度标准差 / 反差（色带褶皱、墨量不均、局部褪色）。</summary>
    public GradeThresholds TextInkUniformity { get; set; } = new(0.10, 0.15, 0.22, 0.30, false);

    /// <summary>单字边缘毛刺：墨迹轮廓与灰度平滑后轮廓的平均偏离（像素）/ 笔画宽度，超出全区中位的部分（锯齿、毛边、飞白）。</summary>
    public GradeThresholds TextEdgeRoughness { get; set; } = new(0.05, 0.08, 0.12, 0.18, false);

    /// <summary>同字一致性：同一个字多次出现时，与其多数形状的差异面积比（无字库时的形状维度）。</summary>
    public GradeThresholds TextSameCharDifference { get; set; } = new(0.15, 0.22, 0.30, 0.40, false);

    /// <summary>字高偏差：相对本行同类字（数字/大写、汉字）中位字高。</summary>
    public GradeThresholds TextHeightDeviation { get; set; } = new(0.06, 0.10, 0.15, 0.22, false);

    /// <summary>基线偏移：字底相对本行基线的偏移 / 字高（跳字、走纸抖动）。</summary>
    public GradeThresholds TextBaselineOffset { get; set; } = new(0.05, 0.08, 0.12, 0.18, false);

    /// <summary>单字与字库参考的差异面积比（缺墨+多墨 / 参考墨迹）。</summary>
    public GradeThresholds GlyphDifference { get; set; } = new(0.03, 0.06, 0.10, 0.15, false);

    // ---- 图形（自研） ----
    public GradeThresholds GraphicCorrelation { get; set; } = new(0.95, 0.90, 0.85, 0.75, true);

    /// <summary>缺陷面积 / 允许面积。</summary>
    public GradeThresholds DefectAreaRatio { get; set; } = new(0.25, 0.50, 0.75, 1.0, false);

    /// <summary>
    /// 未做反射率标定时，按每张图的纸面亮度归一化：纸面灰度 → <see cref="PaperReflectance"/>，0 → 0%。
    /// 使不同曝光/光源/相机下的反差类等级可比（同一张标签曝光暗一点不应从 A 掉到 F）。
    /// 关闭后反射率 = 灰度/255。启用了标定时以标定为准。
    /// </summary>
    public bool NormalizeToPaper { get; set; } = true;

    /// <summary>归一化时把纸面视为的反射率(%)，常见标签纸约 80–90%。</summary>
    public double PaperReflectance { get; set; } = 85;

    /// <summary>按实测纸面灰度生成本次检测使用的评分参数（不修改配方）。</summary>
    public GradingProfile ForPaperLevel(double paperGray)
    {
        if (Calibration.Enabled || !NormalizeToPaper || paperGray < 30)
        {
            return this;
        }

        var copy = (GradingProfile)MemberwiseClone();
        copy.Calibration = new ReflectanceCalibration
        {
            Enabled = true,
            MeasuredDark = 0,
            MeasuredLight = paperGray,
            ReferenceDark = 0,
            ReferenceLight = PaperReflectance,
        };
        return copy;
    }

    /// <summary>反射率标定。未启用时反射率 = 灰度/255。</summary>
    public ReflectanceCalibration Calibration { get; set; } = new();

    /// <summary>灰度 → 反射率(%)。</summary>
    public double Reflectance(double gray)
    {
        return Calibration.Enabled ? Calibration.Map(gray) : gray * 100.0 / 255.0;
    }
}

/// <summary>
/// 反射率线性标定：用标准校准卡（已知暗/亮块反射率）在本工位拍一次，记录两块的实测灰度，
/// 之后所有评分把灰度换算为标定反射率，使 SC/ECmin 等绝对值可与验码仪对照。
/// </summary>
public sealed class ReflectanceCalibration
{
    public bool Enabled { get; set; }

    /// <summary>暗块实测灰度。</summary>
    public double MeasuredDark { get; set; } = 10;

    /// <summary>亮块实测灰度。</summary>
    public double MeasuredLight { get; set; } = 245;

    /// <summary>暗块标称反射率(%)。</summary>
    public double ReferenceDark { get; set; } = 5;

    /// <summary>亮块标称反射率(%)。</summary>
    public double ReferenceLight { get; set; } = 85;

    [JsonIgnore]
    public bool IsValid
    {
        get { return MeasuredLight - MeasuredDark >= 10 && ReferenceLight > ReferenceDark; }
    }

    public double Map(double gray)
    {
        if (!IsValid)
        {
            return gray * 100.0 / 255.0;
        }

        double r = ReferenceDark + (gray - MeasuredDark) * (ReferenceLight - ReferenceDark) / (MeasuredLight - MeasuredDark);
        return Math.Clamp(r, 0, 100);
    }
}
