using System.Collections.Generic;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Zoning;

public sealed class AutoZoningResult
{
    public List<Zone> Zones { get; } = new();

    /// <summary>检测到的标签纸面（自动分区只在其中进行）；null 表示未限制。</summary>
    public Imaging.ImageRect? LabelRegion { get; set; }

    /// <summary>自动分区阶段的全局发现（杂墨等）。</summary>
    public List<Finding> Findings { get; } = new();

    /// <summary>人读文字区 → 条码区 的自动关联（用于交叉校验）。</summary>
    public List<(string TextZoneId, string CodeZoneId)> HumanReadableLinks { get; } = new();

    /// <summary>分区时已经解码成功的码，按区域 ID 缓存，检测阶段直接复用，避免重复解码。</summary>
    public Dictionary<string, BarcodeReading> Readings { get; } = new();

    /// <summary>自动分区内部各步骤耗时（毫秒）。</summary>
    public Dictionary<string, double> Timings { get; } = new();

    /// <summary>纸面内估计的随机噪声标准差（灰度级）；未估计时为 null。</summary>
    public double? NoiseLevel { get; set; }
}
