using System;
using System.Collections.Generic;

namespace DP.LabelInspection.V2.Results;

/// <summary>
/// 发现属于哪一方面。识别（能不能读出来、读得准不准）与印刷质量（印得好不好）是两条独立的轴：
/// 质量差的标签可能仍然读得出，读不出的标签也可能印得没问题（成像、读码设置的原因）。
/// </summary>
public enum EFindingAspect
{
    /// <summary>识别：读不出、置信度低、码数量不对。</summary>
    Recognition,

    /// <summary>内容：读出来了，但与期望值/格式/下发数据不符。</summary>
    Content,

    /// <summary>印刷质量：等级、粘连断笔漏印、压缩、污点、静区等。</summary>
    PrintQuality,

    /// <summary>成像：噪声、反光、对比度、分辨率、透视等相机/光源问题，不是印刷 NG。</summary>
    Imaging,

    /// <summary>定位与版面：锚点、区域越界、自动分区。</summary>
    Layout,

    /// <summary>系统：引擎/模型/配置缺失或出错。</summary>
    System,
}

/// <summary>发现代码 → 所属方面。未登记的代码按前缀推断，再不行归为印刷质量。</summary>
public static class FindingAspects
{
    private static readonly Dictionary<string, EFindingAspect> Map = new(StringComparer.Ordinal)
    {
        ["code_unreadable"] = EFindingAspect.Recognition,
        ["code_not_decoded"] = EFindingAspect.Recognition,
        ["barcode_not_decoded"] = EFindingAspect.Recognition,
        ["text_unreadable"] = EFindingAspect.Recognition,
        ["text_low_confidence"] = EFindingAspect.Recognition,
        ["code_count"] = EFindingAspect.Recognition,
        ["glyph_identity_unknown"] = EFindingAspect.Recognition,
        ["recognition_margin_low"] = EFindingAspect.Recognition,
        ["recognition_disagreement"] = EFindingAspect.Recognition,

        ["code_symbology"] = EFindingAspect.Content,
        ["job_data_expired"] = EFindingAspect.Content,
        ["unexpected_object"] = EFindingAspect.Content,

        ["code_low_resolution"] = EFindingAspect.Imaging,
        ["code_perspective"] = EFindingAspect.Imaging,
        ["zone_clipped"] = EFindingAspect.Imaging,
        ["color_white_unknown"] = EFindingAspect.Imaging,
        ["anomaly_low_coverage"] = EFindingAspect.Imaging,
        ["rectify_failed"] = EFindingAspect.Imaging,

        ["anchor_not_found"] = EFindingAspect.Layout,
        ["zone_out_of_image"] = EFindingAspect.Layout,
        ["auto_no_objects"] = EFindingAspect.Layout,
        ["anomaly_align_failed"] = EFindingAspect.Layout,
        ["graphic_align_failed"] = EFindingAspect.Layout,
        ["text_line_mismatch"] = EFindingAspect.Layout,

        ["inspection_error"] = EFindingAspect.System,
        ["recipe_invalid"] = EFindingAspect.System,
        ["image_size_mismatch"] = EFindingAspect.System,
        ["image_load_failed"] = EFindingAspect.System,
        ["glyph_library_missing"] = EFindingAspect.System,
        ["label_model_failed"] = EFindingAspect.System,
        ["anomaly_model_invalid"] = EFindingAspect.System,
        ["color_reference_missing"] = EFindingAspect.System,
        ["color_image_missing"] = EFindingAspect.System,
        ["color_image_mismatch"] = EFindingAspect.System,
        ["color_measure_failed"] = EFindingAspect.System,
    };

    public static EFindingAspect Of(string code)
    {
        if (Map.TryGetValue(code, out EFindingAspect a))
        {
            return a;
        }

        if (code.StartsWith("image_", StringComparison.Ordinal))
        {
            return EFindingAspect.Imaging;
        }

        if (code.StartsWith("content_", StringComparison.Ordinal) || code.StartsWith("binding_", StringComparison.Ordinal))
        {
            return EFindingAspect.Content;
        }

        if (code.EndsWith("_unavailable", StringComparison.Ordinal))
        {
            return EFindingAspect.System;
        }

        return EFindingAspect.PrintQuality;
    }

    public static string ToDisplay(this EFindingAspect a)
    {
        return a switch
        {
            EFindingAspect.Recognition => "识别",
            EFindingAspect.Content => "内容",
            EFindingAspect.PrintQuality => "印刷质量",
            EFindingAspect.Imaging => "成像",
            EFindingAspect.Layout => "定位",
            EFindingAspect.System => "系统",
            _ => a.ToString(),
        };
    }
}
