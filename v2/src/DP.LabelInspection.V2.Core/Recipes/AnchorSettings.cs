using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Recipes;

/// <summary>
/// 锚点定位：配方中采集一块固定图案（Logo、边框等）作为模板，运行时在 ±SearchRadius 内搜索，
/// 求出标签平移后统一修正全部人工区域。
/// </summary>
public sealed class AnchorSettings
{
    public bool Enabled { get; set; }

    public ImageRect Rect { get; set; }

    /// <summary>模板灰度像素（Base64，尺寸 = Rect）。</summary>
    public string? Template { get; set; }

    public int SearchRadius { get; set; } = 40;

    /// <summary>NCC 最低得分；低于则判定定位失败（整单 NG，所有人工区域不再按错位坐标检测）。</summary>
    public double MinScore { get; set; } = 0.6;
}
