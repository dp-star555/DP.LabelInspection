namespace DP.LabelInspection.V2.Results;

/// <summary>整图成像条件（不是印刷质量），用于提示相机/光源问题。</summary>
public sealed class ImageQuality
{
    public double Contrast { get; set; }

    public double Sharpness { get; set; }

    public double MeanGray { get; set; }

    /// <summary>随机噪声标准差（灰度级）。</summary>
    public double Noise { get; set; }

    /// <summary>噪声占整图反差的比例超过成像可接受范围（读码/文字评级会受影响，问题在成像而不在印刷）。</summary>
    public bool Noisy { get; set; }

    public bool Adequate { get; set; } = true;
}
