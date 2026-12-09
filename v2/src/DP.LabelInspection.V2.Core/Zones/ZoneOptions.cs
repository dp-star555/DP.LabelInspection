using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Zones;

/// <summary>区域参数。不同类型只使用其中相关的部分，未用到的字段保留默认值即可。</summary>
public sealed class ZoneOptions
{
    /// <summary>质量最低等级，低于即 NG。</summary>
    public EGrade MinGrade { get; set; } = EGrade.C;

    /// <summary>质量等级处于 [MinGrade, ReviewBelowGrade) 时给出待复核；默认与 MinGrade 相同（不复核）。</summary>
    public EGrade? ReviewBelowGrade { get; set; }

    // ---------- 字符 ----------

    /// <summary>区域内可能有多行文字，自动按行切分后逐行识别。</summary>
    public bool MultiLine { get; set; } = true;

    /// <summary>识别置信度下限，低于即视为读取不可靠（待复核）。</summary>
    public double MinConfidence { get; set; } = 0.80;

    /// <summary>单字比对使用的字库 Id；为空表示不做单字比对。</summary>
    public string? GlyphLibraryId { get; set; }

    /// <summary>绑定的字库版本（固定版本，字库更新不会悄悄改变已发布配方的判定）。</summary>
    public int GlyphLibraryRevision { get; set; }

    // ---------- 码 ----------

    /// <summary>期望码制；Unknown 表示接受区域类型对应的任意码制。</summary>
    public EBarcodeSymbology Symbology { get; set; } = EBarcodeSymbology.Unknown;

    /// <summary>区域内期望的码数量（默认 1，多读/少读都判 NG）。</summary>
    public int ExpectedCount { get; set; } = 1;

    /// <summary>检查静区（码两侧空白）。</summary>
    public bool CheckQuietZone { get; set; } = true;

    /// <summary>一维码标准宽高比（条码宽度 / 条高，良品上采集）；设置后检查横向压缩/拉伸。null 表示不检查。</summary>
    public double? BarcodeReferenceAspect { get; set; }

    // ---------- 空白/图形 ----------

    /// <summary>空白区：允许的最大污点面积（像素），超过即 NG。</summary>
    public int MaxSpotArea { get; set; } = 12;

    /// <summary>图形区：参考图（与区域同尺寸灰度，Base64），由“设为参考”采集。</summary>
    public string? ReferenceImage { get; set; }

    /// <summary>图形区：配准搜索半径（像素）。</summary>
    public int ReferenceSearchRadius { get; set; } = 6;

    /// <summary>图形区：允许的最大单个缺陷面积（像素）。</summary>
    public int MaxDefectArea { get; set; } = 20;

    // ---------- 统计异常检测（任意区域可选） ----------

    /// <summary>由多张良品训练得到的逐像素统计模型；为空表示不做异常检测。</summary>
    public Anomaly.AnomalyModel? AnomalyModel { get; set; }

    /// <summary>颜色区：参考颜色与容差。</summary>
    public Quality.ColorCheckOptions Color { get; set; } = new();

    public ZoneOptions Clone()
    {
        var c = (ZoneOptions)MemberwiseClone();
        c.Color = Color.Clone();
        return c;
    }
}
