using System;
using System.Collections.Generic;
using DP.LabelInspection.V2.Recipes;

namespace DP.LabelInspection.V2.Results;

/// <summary>一次检测的完整报告。</summary>
public sealed class InspectionReport
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;

    public string RecipeName { get; set; } = "";

    public EZoningMode ZoningMode { get; set; }

    public string? JobId { get; set; }

    public int ImageWidth { get; set; }

    public int ImageHeight { get; set; }

    /// <summary>锚点定位得到的平移量。</summary>
    public int OffsetX { get; set; }

    public int OffsetY { get; set; }

    public double? AnchorScore { get; set; }

    public ImageQuality ImageQuality { get; set; } = new();

    /// <summary>检测到的标签纸面（自动定位）；null 表示未定位到，按整图处理。</summary>
    public Imaging.ImageRect? LabelRegion { get; set; }

    /// <summary>检测前把图像顺时针旋转的角度（0 或 90，自动判断文字方向）；报告中的所有坐标都已换算回原图。</summary>
    public int Rotation { get; set; }

    /// <summary>纸面灰度（用于反射率归一化）；null 表示未归一化。</summary>
    public double? PaperGray { get; set; }

    public List<ZoneResult> Zones { get; set; } = new();

    public List<BindingResult> Bindings { get; set; } = new();

    /// <summary>与具体区域无关的全局发现（杂墨、未匹配对象、数据过期等）。</summary>
    public List<Finding> Findings { get; set; } = new();

    public EVerdict Verdict { get; set; }

    public double ElapsedMs { get; set; }

    /// <summary>产线简化输出：只有 Pass 才是 OK。</summary>
    public bool IsOk
    {
        get { return Verdict == EVerdict.Pass; }
    }

    public EVerdict ComputeVerdict()
    {
        EVerdict v = EVerdict.Pass;
        foreach (ZoneResult z in Zones)
        {
            if (z.Verdict > v)
            {
                v = z.Verdict;
            }
        }

        foreach (BindingResult b in Bindings)
        {
            if (b.Verdict > v)
            {
                v = b.Verdict;
            }
        }

        foreach (Finding f in Findings)
        {
            if (f.Verdict > v)
            {
                v = f.Verdict;
            }
        }

        Verdict = v;
        return v;
    }
}
