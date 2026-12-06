namespace DP.LabelInspection.V2.Results;

/// <summary>整图成像条件（不是印刷质量），用于提示相机/光源问题。</summary>
public sealed class ImageQuality
{
    public double Contrast { get; set; }

    public double Sharpness { get; set; }

    public double MeanGray { get; set; }

    public bool Adequate { get; set; } = true;
}
