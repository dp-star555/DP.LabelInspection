using System;
using System.Collections.Generic;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Quality;

/// <summary>一项可调的评级阈值：对应哪个质量参数（Key）、适用哪些区域类型、读写 <see cref="GradingProfile"/> 的哪个字段。</summary>
public sealed record GradingEntry(
    string Group,
    string Name,
    string MetricKey,
    EZoneKind[] Kinds,
    Func<GradingProfile, GradeThresholds> Get,
    Action<GradingProfile, GradeThresholds> Set)
{
    public bool Applies(EZoneKind kind)
    {
        return Kinds.Length == 0 || Array.IndexOf(Kinds, kind) >= 0;
    }
}

/// <summary>全部评级阈值的目录（界面阈值表、复核后的阈值建议共用同一份）。</summary>
public static class GradingCatalog
{
    private static readonly EZoneKind[] Linear = { EZoneKind.Barcode1D };
    private static readonly EZoneKind[] Matrix = { EZoneKind.QrCode, EZoneKind.DataMatrix };
    private static readonly EZoneKind[] Codes = { EZoneKind.Barcode1D, EZoneKind.QrCode, EZoneKind.DataMatrix };
    private static readonly EZoneKind[] Text = { EZoneKind.Text };
    private static readonly EZoneKind[] Graphic = { EZoneKind.Graphic };

    public static IReadOnlyList<GradingEntry> Entries { get; } = new[]
    {
        new GradingEntry("码", "符号反差 SC(%)", "symbol_contrast", Codes, g => g.SymbolContrast, (g, v) => g.SymbolContrast = v),
        new GradingEntry("一维码", "调制比 MOD", "modulation", Linear, g => g.LinearModulation, (g, v) => g.LinearModulation = v),
        new GradingEntry("一维码", "缺陷度 Defects", "defects", Linear, g => g.LinearDefects, (g, v) => g.LinearDefects = v),
        new GradingEntry("一维码", "可译码度 Decodability", "decodability", Linear, g => g.LinearDecodability, (g, v) => g.LinearDecodability = v),
        new GradingEntry("一维码", "横向尺寸偏差（压缩/拉伸）", "width_deviation", Linear, g => g.BarcodeWidthDeviation, (g, v) => g.BarcodeWidthDeviation = v),
        new GradingEntry("二维码", "调制比 MOD", "modulation", Matrix, g => g.MatrixModulation, (g, v) => g.MatrixModulation = v),
        new GradingEntry("二维码", "轴向不均匀 AN", "axial_nonuniformity", Matrix, g => g.AxialNonUniformity, (g, v) => g.AxialNonUniformity = v),
        new GradingEntry("二维码", "网格不均匀 GN", "grid_nonuniformity", Matrix, g => g.GridNonUniformity, (g, v) => g.GridNonUniformity = v),
        new GradingEntry("字符", "边缘锐度", "edge_sharpness", Text, g => g.TextEdgeSharpness, (g, v) => g.TextEdgeSharpness = v),
        new GradingEntry("字符", "笔画宽度变异", "stroke_variation", Text, g => g.TextStrokeVariation, (g, v) => g.TextStrokeVariation = v),
        new GradingEntry("字符", "笔画空洞率", "void_ratio", Text, g => g.TextVoidRatio, (g, v) => g.TextVoidRatio = v),
        new GradingEntry("字符", "杂点面积比", "spots", Text, g => g.TextSpotRatio, (g, v) => g.TextSpotRatio = v),
        new GradingEntry("字符", "识别置信度", "ocr_confidence", Text, g => g.TextConfidence, (g, v) => g.TextConfidence = v),
        new GradingEntry("字符", "单字笔画偏差（逐字）", "char_stroke_deviation", Text, g => g.TextCharStroke, (g, v) => g.TextCharStroke = v),
        new GradingEntry("字符", "单字差异（字库）", "glyph_difference", Text, g => g.GlyphDifference, (g, v) => g.GlyphDifference = v),
        new GradingEntry("字符维度", "印刷反差信号 PCS（逐字）", "dim_pcs", Text, g => g.TextPrintContrast, (g, v) => g.TextPrintContrast = v),
        new GradingEntry("字符维度", "同字笔画偏差", "dim_same_stroke", Text, g => g.TextSameCharStroke, (g, v) => g.TextSameCharStroke = v),
        new GradingEntry("字符维度", "相对锐度（单字/全区）", "dim_rel_sharpness", Text, g => g.TextRelativeSharpness, (g, v) => g.TextRelativeSharpness = v),
        new GradingEntry("字符维度", "易混余量（有字库时）", "dim_confusion_gap", Text, g => g.TextConfusionGap, (g, v) => g.TextConfusionGap = v),
        new GradingEntry("字符维度", "同字尺寸偏差", "dim_same_size", Text, g => g.TextSameCharSize, (g, v) => g.TextSameCharSize = v),
        new GradingEntry("字符维度", "墨色不均（逐字）", "dim_ink_uniformity", Text, g => g.TextInkUniformity, (g, v) => g.TextInkUniformity = v),
        new GradingEntry("字符维度", "边缘毛刺（逐字）", "dim_edge_roughness", Text, g => g.TextEdgeRoughness, (g, v) => g.TextEdgeRoughness = v),
        new GradingEntry("字符维度", "同字一致性（无字库时）", "dim_same_char", Text, g => g.TextSameCharDifference, (g, v) => g.TextSameCharDifference = v),
        new GradingEntry("字符维度", "字高偏差", "dim_height", Text, g => g.TextHeightDeviation, (g, v) => g.TextHeightDeviation = v),
        new GradingEntry("字符维度", "基线偏移", "dim_baseline", Text, g => g.TextBaselineOffset, (g, v) => g.TextBaselineOffset = v),
        new GradingEntry("图形", "相关度 NCC", "correlation", Graphic, g => g.GraphicCorrelation, (g, v) => g.GraphicCorrelation = v),
        new GradingEntry("通用", "缺陷面积 / 允许面积", "", Array.Empty<EZoneKind>(), g => g.DefectAreaRatio, (g, v) => g.DefectAreaRatio = v),
    };
}
