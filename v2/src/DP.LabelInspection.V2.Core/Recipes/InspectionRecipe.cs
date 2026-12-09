using System.Collections.Generic;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Recipes;

/// <summary>配方：一个标签版式的全部检测配置。</summary>
public sealed class InspectionRecipe
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string Name { get; set; } = "新配方";

    /// <summary>期望图像尺寸；0 表示不校验。人工区域的坐标以此为准。</summary>
    public int ImageWidth { get; set; }

    public int ImageHeight { get; set; }

    public EZoningMode ZoningMode { get; set; } = EZoningMode.Manual;

    public List<Zone> Zones { get; set; } = new();

    public List<FieldBinding> Bindings { get; set; } = new();

    public AnchorSettings Anchor { get; set; } = new();

    public AutoZoningOptions AutoZoning { get; set; } = new();

    public InspectionPolicy Policy { get; set; } = new();

    /// <summary>评分阈值与反射率标定。</summary>
    public Quality.GradingProfile Grading { get; set; } = new();

    /// <summary>整标良品统计模型（可选）：与多张良品逐像素比对，检出固定内容上的细小缺陷。</summary>
    public Anomaly.AnomalyModel? LabelModel { get; set; }

    /// <summary>整标模型在训练图上的位置（检测时以此为中心大范围配准）。</summary>
    public Imaging.ImageRect LabelModelRect { get; set; }

    /// <summary>质量趋势预警（色带将尽、打印头脏污等缓慢退化在出不良前提醒）。</summary>
    public Trends.TrendSettings Trend { get; set; } = new();

    /// <summary>可选的几何矫正（透视 / 柱面）。开启后区域坐标都在矫正后的图上。</summary>
    public RectifySettings Rectify { get; set; } = new();
}
