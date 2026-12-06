using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Wpf.Converters;

namespace DP.LabelInspection.V2.Wpf.ViewModels;

/// <summary>结果表格的一行（区域、绑定或全局发现）。</summary>
public sealed class ResultRow
{
    public string Category { get; init; } = "";

    public string Name { get; init; } = "";

    public string Kind { get; init; } = "";

    public string Reading { get; init; } = "";

    public string Expected { get; init; } = "";

    public string Quality { get; init; } = "";

    public EVerdict Verdict { get; init; }

    public string VerdictText
    {
        get { return VerdictToTextConverter.For(Verdict); }
    }

    public string Message { get; init; } = "";

    public string? ZoneId { get; init; }

    public double ElapsedMs { get; init; }
}
