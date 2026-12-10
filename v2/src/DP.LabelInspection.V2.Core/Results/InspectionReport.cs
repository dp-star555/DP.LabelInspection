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

    /// <summary>各阶段耗时（毫秒，按执行顺序）：用于定位产线节拍瓶颈。</summary>
    public Dictionary<string, double> Timings { get; set; } = new();

    /// <summary>检测前把图像顺时针旋转的角度（0/90/180/270：文字行定横竖，码的读向定正反）；报告中的所有坐标都已换算回原图。</summary>
    public int Rotation { get; set; }

    /// <summary>本次检测读到的码多数“倒着读”（内部用于决定是否转 180° 重检）；null 表示没有可判断的码。</summary>
    internal bool? UpsideDown { get; set; }

    /// <summary>检测前纠正的小角度倾斜（度，文字行相对水平的角度）；0 表示未纠偏。坐标同样已换算回原图。</summary>
    public double Skew { get; set; }

    /// <summary>纸面灰度（用于反射率归一化）；null 表示未归一化。</summary>
    public double? PaperGray { get; set; }

    /// <summary>做了几何矫正时：方式与原图中的标签四角（左上、右上、右下、左下，x,y 交替）。报告中的坐标都在矫正后的图上。</summary>
    public string? Rectification { get; set; }

    public double[]? RectifyCorners { get; set; }

    public List<ZoneResult> Zones { get; set; } = new();

    public List<BindingResult> Bindings { get; set; } = new();

    /// <summary>与具体区域无关的全局发现（杂墨、未匹配对象、数据过期等）。</summary>
    public List<Finding> Findings { get; set; } = new();

    public EVerdict Verdict { get; set; }

    /// <summary>识别与内容（含数据绑定）方面的最差判定：标签能不能被正确读出。</summary>
    public EVerdict ReadVerdict { get; set; }

    /// <summary>印刷质量方面的最差判定：印得好不好（质量差的标签可能仍然读得出）。</summary>
    public EVerdict QualityVerdict { get; set; }

    /// <summary>成像方面的最差判定：调相机/光源，不是印刷问题。</summary>
    public EVerdict ImagingVerdict { get; set; }

    /// <summary>质量趋势预警（由 <see cref="Trends.QualityTrendMonitor"/> 填写；不影响判定）。</summary>
    public List<Trends.TrendAlert> TrendAlerts { get; set; } = new();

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
        EVerdict read = EVerdict.Pass;
        EVerdict quality = EVerdict.Pass;
        EVerdict imaging = EVerdict.Pass;
        foreach (ZoneResult z in Zones)
        {
            z.Assess();
            read = Max(read, z.ReadVerdict);
            quality = Max(quality, z.QualityVerdict);
            imaging = Max(imaging, z.ImagingVerdict);
        }

        foreach (BindingResult b in Bindings)
        {
            read = Max(read, b.Verdict);
        }

        foreach (Finding f in Findings)
        {
            switch (f.Aspect)
            {
                case EFindingAspect.Recognition:
                case EFindingAspect.Content:
                    read = Max(read, f.Verdict);
                    break;
                case EFindingAspect.PrintQuality:
                    quality = Max(quality, f.Verdict);
                    break;
                case EFindingAspect.Imaging:
                    imaging = Max(imaging, f.Verdict);
                    break;
            }
        }

        ReadVerdict = read;
        QualityVerdict = quality;
        ImagingVerdict = imaging;
        return v;
    }

    private static EVerdict Max(EVerdict a, EVerdict b)
    {
        return b > a ? b : a;
    }
}
