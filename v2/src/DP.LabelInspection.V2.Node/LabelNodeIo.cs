using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Node;

/// <summary>节点一次运行的输入。</summary>
public sealed class LabelNodeInputs
{
    public LabelNodeInputs(GrayImage image, JobData? jobData = null, string? cycleId = null, ColorImage? color = null)
    {
        Image = image ?? throw new ArgumentNullException(nameof(image));
        JobData = jobData;
        CycleId = cycleId;
        Color = color;
    }

    public GrayImage Image { get; }

    /// <summary>彩色原图（可空，只有颜色区需要）：与 <see cref="Image"/> 同尺寸。</summary>
    public ColorImage? Color { get; }

    public JobData? JobData { get; }

    public string? CycleId { get; }
}

/// <summary>
/// 节点一次运行的输出。三件事分开：契约完成（没抛 <see cref="NodeFaultException"/>）、
/// 检查完整（<see cref="ChecksComplete"/>）、业务判定（<see cref="Verdict"/>）。
/// </summary>
public sealed class LabelNodeOutputs
{
    public EVerdict Verdict { get; init; }

    public bool ChecksComplete { get; init; }

    /// <summary>识别结论（识别 + 内容）。</summary>
    public EVerdict ReadVerdict { get; init; }

    /// <summary>印刷质量结论。</summary>
    public EVerdict QualityVerdict { get; init; }

    /// <summary>各区域识别余量的最小值（0–4），未测时为 null。</summary>
    public int? ReadMargin { get; init; }

    /// <summary>未完成的检查（code: 说明）。</summary>
    public IReadOnlyList<string> IncompleteChecks { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> ImagingProblems { get; init; } = Array.Empty<string>();

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Readings { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    public InspectionReport Report { get; init; } = new();

    public string ConfigDigest { get; init; } = "";

    /// <summary>质量趋势预警（与 <see cref="InspectionReport.TrendAlerts"/> 相同）。</summary>
    public IReadOnlyList<Trends.TrendAlert> QualityAlerts { get; init; } = Array.Empty<Trends.TrendAlert>();

    public string? CycleId { get; init; }

    /// <summary>按端口键取值（宿主做通用绑定时用）。</summary>
    public object? Get(string portKey)
    {
        return portKey switch
        {
            NodePorts.Verdict => Verdict,
            NodePorts.ReadVerdict => ReadVerdict,
            NodePorts.QualityVerdict => QualityVerdict,
            NodePorts.ReadMargin => ReadMargin,
            NodePorts.ChecksComplete => ChecksComplete,
            NodePorts.ImagingProblems => ImagingProblems,
            NodePorts.Readings => Readings,
            NodePorts.Report => Report,
            NodePorts.ConfigDigest => ConfigDigest,
            NodePorts.QualityAlerts => QualityAlerts,
            _ => throw new ArgumentException($"未知输出端口 {portKey}", nameof(portKey)),
        };
    }

    /// <summary>由检测报告整理输出。</summary>
    public static LabelNodeOutputs From(InspectionReport report, string configDigest, string? cycleId)
    {
        IEnumerable<Finding> all = report.Findings.Concat(report.Zones.SelectMany(z => z.Findings));
        List<Finding> list = all.ToList();
        var incomplete = list.Where(f => f.Verdict == EVerdict.Error).Select(f => $"{f.Code}: {f.Message}").Distinct().ToList();
        var imaging = list.Where(f => f.Aspect == EFindingAspect.Imaging).Select(f => f.Code).Distinct().ToList();
        var readings = new Dictionary<string, IReadOnlyList<string>>();
        foreach (ZoneResult z in report.Zones)
        {
            if (z.Recognition == null || string.IsNullOrEmpty(z.Recognition.Text))
            {
                continue;
            }

            string key = string.IsNullOrEmpty(z.Name) ? z.ZoneId : z.Name;
            if (readings.ContainsKey(key))
            {
                key = $"{key}#{z.ZoneId}";
            }

            readings[key] = z.Recognition.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        return new LabelNodeOutputs
        {
            Verdict = report.Verdict,
            ReadVerdict = report.ReadVerdict,
            QualityVerdict = report.QualityVerdict,
            ReadMargin = report.Zones.Where(z => z.Recognition?.Margin != null).Select(z => z.Recognition!.Margin).Min(),
            ChecksComplete = incomplete.Count == 0,
            IncompleteChecks = incomplete,
            ImagingProblems = imaging,
            Readings = readings,
            Report = report,
            ConfigDigest = configDigest,
            QualityAlerts = report.TrendAlerts,
            CycleId = cycleId,
        };
    }
}

/// <summary>节点故障（配置无效、资源缺失、引擎创建失败）。走节点故障出口，不伪装成 NG。</summary>
public sealed class NodeFaultException : Exception
{
    public NodeFaultException(string code, string message, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
    }

    public string Code { get; }
}
