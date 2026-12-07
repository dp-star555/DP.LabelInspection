using System;
using System.Text.Json.Serialization;

namespace DP.LabelInspection.V2.Anomaly;

/// <summary>
/// 逐像素统计模型：由多张良品同一区域（配准后）得到均值与标准差。
/// 判定：|实际 - 均值| 超过 max(Sigma·σ, MinDifference) 的像素连通成块，块面积超过 MaxDefectArea 即 NG。
/// 适合固定内容（Logo、固定文字、版式）的“与良品不一样”检测，不依赖任何识别。
/// </summary>
public sealed class AnomalyModel
{
    public int Width { get; set; }

    public int Height { get; set; }

    /// <summary>均值图（Base64 灰度）。</summary>
    public string Mean { get; set; } = "";

    /// <summary>标准差图（Base64，单位灰度级，截断到 255）。</summary>
    public string StdDev { get; set; } = "";

    public int SampleCount { get; set; }

    public DateTime TrainedAt { get; set; }

    /// <summary>σ 倍数。</summary>
    public double Sigma { get; set; } = 4.0;

    /// <summary>最小灰度差（防止 σ 极小时对噪声敏感）。</summary>
    public int MinDifference { get; set; } = 40;

    /// <summary>允许的最大单个异常块面积（像素）。</summary>
    public int MaxDefectArea { get; set; } = 20;

    /// <summary>错位容忍（像素）：实际值只要落在均值图该邻域范围内即视为正常。整标模型默认 2。</summary>
    public int EdgeTolerance { get; set; } = 1;

    /// <summary>
    /// 判定“确实有缺陷”的核心容差（像素，滞回的高阈值）：异常块里至少要有几个像素在这个更宽的邻域里也越界，
    /// 用来排除字符边缘的整体轻微位移。为空时取 <see cref="EdgeTolerance"/> + 2。细笔画需要更小的值，否则整段断笔也会被吞掉。
    /// </summary>
    public int? CoreTolerance { get; set; }

    /// <summary>训练时估计的典型笔画宽（像素，仅供显示/诊断）。</summary>
    public double StrokeWidth { get; set; }

    /// <summary>配准搜索半径（像素）。</summary>
    public int SearchRadius { get; set; } = 6;

    [JsonIgnore]
    public bool IsValid
    {
        get
        {
            return Width > 0 && Height > 0 && SampleCount >= AnomalyTrainer.MinSamples && Mean.Length > 0 && StdDev.Length > 0;
        }
    }

    internal byte[] DecodeMean()
    {
        return Decode(Mean);
    }

    internal byte[] DecodeStdDev()
    {
        return Decode(StdDev);
    }

    private byte[] Decode(string s)
    {
        byte[] data = Convert.FromBase64String(s);
        if (data.Length != Width * Height)
        {
            throw new FormatException("异常检测模型数据长度与尺寸不符");
        }

        return data;
    }
}
