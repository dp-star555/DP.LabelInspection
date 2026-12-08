using System.Collections.Generic;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Results;

/// <summary>单个区域的结果。一个区域失败不影响其他区域继续检测。</summary>
public sealed class ZoneResult
{
    public string ZoneId { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>实际执行的类型（Auto 区域会被解析为具体类型）。</summary>
    public EZoneKind Kind { get; set; }

    public EZoneOrigin Origin { get; set; }

    public EZoneTasks Tasks { get; set; }

    /// <summary>对齐后原图坐标。</summary>
    public ImageRect Rect { get; set; }

    public Recognition? Recognition { get; set; }

    public QualityResult? Quality { get; set; }

    /// <summary>文字区的逐字结果（做了打印质量评分时才有）。</summary>
    public List<CharacterResult> Characters { get; set; } = new();

    public List<Finding> Findings { get; set; } = new();

    public EVerdict Verdict { get; set; }

    public double ElapsedMs { get; set; }

    public void Add(Finding finding)
    {
        Findings.Add(finding);
    }

    public EVerdict ComputeVerdict()
    {
        EVerdict v = EVerdict.Pass;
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
