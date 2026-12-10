using System.Collections.Generic;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Results;

/// <summary>单个字符的缺陷类型。</summary>
public enum ECharDefect
{
    None = 0,

    /// <summary>笔画内针孔、缺墨点。</summary>
    Void,

    /// <summary>边缘模糊、拖墨。</summary>
    Blur,

    /// <summary>笔画明显变细（墨淡）或变粗（洇墨）。</summary>
    StrokeWidth,

    /// <summary>与字库相比缺墨（笔画缺损）。</summary>
    MissingInk,

    /// <summary>与字库相比多墨（污点、飞墨、洇墨）。</summary>
    ExtraInk,

    /// <summary>断笔：一个字断成几块，或与字库相比多出断口。</summary>
    Broken,

    /// <summary>粘连：相邻几个字连成一块。</summary>
    Touching,

    /// <summary>漏印：应有的字不在。</summary>
    Missing,

    /// <summary>多印：多出一个不属于任何字的墨块。</summary>
    Extra,

    /// <summary>识别置信度低。识别方面的问题，不再作为印刷缺陷使用（保留以兼容旧数据）。</summary>
    LowConfidence,
}

/// <summary>
/// 逐字结果：每个字的位置、身份（已知时）、0–4 等级和主要缺陷。
/// 区域综合等级仍按“最差参数决定”计算；逐字结果用于界面标注是哪一个字、什么问题。
/// </summary>
public sealed class CharacterResult
{
    /// <summary>在区域内的顺序（从 0 开始，多行时逐行累计）。</summary>
    public int Index { get; set; }

    /// <summary>所在行（从 0 开始）。</summary>
    public int Line { get; set; }

    /// <summary>字符身份（识别结果或固定期望值）；粘连时为几个字连在一起，未知时为 null。</summary>
    public string? Char { get; set; }

    /// <summary>原图坐标。漏印时为推断位置。</summary>
    public ImageRect Rect { get; set; }

    /// <summary>0–4 等级。</summary>
    public double Grade { get; set; }

    public EGrade Letter
    {
        get { return GradeScale.ToLetter(Grade); }
    }

    public double Score
    {
        get { return GradeScale.ToScore(Grade); }
    }

    public ECharDefect Defect { get; set; }

    /// <summary>中文说明（例如“与字库差异 12%，缺墨为主”）。</summary>
    public string? Detail { get; set; }

    /// <summary>笔画空洞率。</summary>
    public double? VoidRatio { get; set; }

    /// <summary>边缘锐度（1 为理想阶跃）。</summary>
    public double? Sharpness { get; set; }

    /// <summary>笔画宽度相对本行中位数的偏差（0.2 = 粗/细 20%）。</summary>
    public double? StrokeDeviation { get; set; }

    /// <summary>与字库的差异比（缺墨+多墨）/ 参考墨迹；未做字库比对时为 null。</summary>
    public double? Difference { get; set; }

    public double? MissingInk { get; set; }

    public double? ExtraInk { get; set; }

    public double? Confidence { get; set; }

    /// <summary>多维度测量（反差、墨色均匀、笔画、边缘、完整、洁净、形状、位置、可识别性），由 <see cref="Quality.CharacterDimensions"/> 填写。</summary>
    public List<DimensionScore> Dimensions { get; set; } = new();

    /// <summary>识别等级 0–4（由识别置信度换算；与印刷等级 <see cref="Grade"/> 分开）。未识别时为 null。</summary>
    public double? ReadGrade { get; set; }

    /// <summary>字库模板逐字分类的结果（第二识别方法）：与字库里所有字比，差异最小的字。没有字库时为 null。</summary>
    public string? TemplateChar { get; set; }

    /// <summary>
    /// 易混余量：最像的“别的字”的差异 − 与本字字库的差异。越大越不容易被认错；接近 0 表示这个字已经印得像另一个字（8/B、0/D、1/7）。
    /// </summary>
    public double? ConfusionGap { get; set; }

    /// <summary>最容易被认成的另一个字。</summary>
    public string? ConfusableWith { get; set; }

    /// <summary>字库比对判断的缺陷类型（内部用，由汇总步骤并入 <see cref="Defect"/>）。</summary>
    internal ECharDefect GlyphDefect { get; set; }

    /// <summary>配对得出的结构缺陷（粘连/断笔/漏印/多印，内部用）。</summary>
    internal ECharDefect Structure { get; set; }

    public static string DefectText(ECharDefect d)
    {
        return d switch
        {
            ECharDefect.Void => "针孔/缺墨点",
            ECharDefect.Blur => "模糊/拖墨",
            ECharDefect.StrokeWidth => "笔画粗细异常",
            ECharDefect.MissingInk => "缺墨/缺损",
            ECharDefect.ExtraInk => "多墨/污点",
            ECharDefect.Broken => "断笔",
            ECharDefect.Touching => "粘连",
            ECharDefect.Missing => "漏印",
            ECharDefect.Extra => "多印/多余墨块",
            ECharDefect.LowConfidence => "识别置信度低",
            _ => "",
        };
    }
}
