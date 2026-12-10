using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Results;

/// <summary>单个区域的结果。一个区域失败不影响其他区域继续检测。</summary>
public sealed class ZoneResult
{
    /// <summary>读不出时由测量得出的印刷方面原因（条普遍变宽/变窄、被压缩、条空被填没），内部用。</summary>
    internal string? UnreadablePrintCause { get; set; }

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

    /// <summary>识别结论（能不能读、读得准不准），与印刷质量分开。</summary>
    public EReadStatus ReadStatus { get; set; }

    /// <summary>识别与内容方面发现的最差判定。</summary>
    public EVerdict ReadVerdict { get; set; }

    /// <summary>印刷质量方面发现的最差判定。</summary>
    public EVerdict QualityVerdict { get; set; }

    /// <summary>成像方面发现的最差判定（提示调相机/光源，不是印刷问题）。</summary>
    public EVerdict ImagingVerdict { get; set; }

    /// <summary>一句话结论，例如“可识别，但打印质量 D 低于要求 C”。</summary>
    public string Summary { get; set; } = "";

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
        Assess();
        return v;
    }

    /// <summary>按发现所属方面分别汇总识别、印刷质量、成像结论，并给出一句话结论。</summary>
    public void Assess()
    {
        ReadVerdict = Worst(EFindingAspect.Recognition, EFindingAspect.Content);
        QualityVerdict = Worst(EFindingAspect.PrintQuality);
        ImagingVerdict = Worst(EFindingAspect.Imaging);
        ReadStatus = ComputeReadStatus();
        Summary = BuildSummary();
    }

    private EVerdict Worst(params EFindingAspect[] aspects)
    {
        EVerdict v = EVerdict.Pass;
        foreach (Finding f in Findings)
        {
            if (f.Verdict > v && System.Array.IndexOf(aspects, f.Aspect) >= 0)
            {
                v = f.Verdict;
            }
        }

        return v;
    }

    private EReadStatus ComputeReadStatus()
    {
        bool unreadable = false;
        bool mismatch = false;
        bool uncertain = false;
        foreach (Finding f in Findings)
        {
            if (f.Code is "code_unreadable" or "text_unreadable" or "code_not_decoded" or "barcode_not_decoded")
            {
                unreadable = true;
            }
            else if (f.Aspect == EFindingAspect.Content && f.Verdict >= EVerdict.Review)
            {
                mismatch = true;
            }
            else if (f.Aspect == EFindingAspect.Recognition && f.Verdict >= EVerdict.Review)
            {
                uncertain = true;
            }
        }

        if (unreadable)
        {
            return EReadStatus.Unreadable;
        }

        bool attempted = Recognition != null || Kind is EZoneKind.Barcode1D or EZoneKind.QrCode or EZoneKind.DataMatrix;
        if (!attempted)
        {
            return EReadStatus.NotApplicable;
        }

        if (mismatch)
        {
            return EReadStatus.Mismatch;
        }

        if (uncertain || Recognition is { Reliable: false })
        {
            return EReadStatus.Uncertain;
        }

        return EReadStatus.Read;
    }

    private string BuildSummary()
    {
        string read = ReadStatus switch
        {
            EReadStatus.Read => "可识别",
            EReadStatus.Uncertain => "可识别但不稳定",
            EReadStatus.Mismatch => "可识别但内容不符",
            EReadStatus.Unreadable => "读不出",
            _ => "",
        };
        string quality = "";
        if (Quality != null && Quality.Metrics.Count > 0)
        {
            double? print = Quality.PrintOnlyGrade;
            quality = QualityVerdict >= EVerdict.Fail ? $"印刷质量 {Quality.Letter} 不达标" : QualityVerdict == EVerdict.Review ? $"印刷质量 {Quality.Letter} 需复核" : $"印刷质量 {Quality.Letter}";
            if (ReadStatus == EReadStatus.Unreadable && UnreadablePrintCause != null)
            {
                quality = $"印刷质量 F：{UnreadablePrintCause}";
            }
            else if (ReadStatus == EReadStatus.Unreadable && Quality.LimitingMetric == "decode" && print.HasValue && print.Value >= 2.5)
            {
                // 综合等级 F 只因读不出：印刷测量项本身不差，多半是成像、码内局部缺损或读码设置。
                quality = $"印刷测量项 {GradeScale.ToLetter(print.Value)}（综合 F 因读不出）";
            }
        }

        string imaging = ImagingVerdict >= EVerdict.Review ? "有成像问题" : "";
        return string.Join("，", new[] { read, quality, imaging }.Where(t => t.Length > 0));
    }
}
