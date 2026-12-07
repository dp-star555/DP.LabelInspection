using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Quality;

/// <summary>整图成像条件评估（与印刷质量区分）：对比度过低时提示光源/曝光问题。</summary>
public static class ImageQualityAnalyzer
{
    public const double MinContrast = 25;

    /// <summary>噪声标准差 / 整图反差 超过该比例判为成像噪声过大（实测 σ/反差 ≤ 6% 时分区、读码、评级都不受影响）。</summary>
    public const double MaxNoiseRatio = 0.08;

    public static ImageQuality Analyze(GrayImage image)
    {
        int[] hist = Thresholding.Histogram(image);
        int lo = Thresholding.Percentile(hist, 0.02);
        int hi = Thresholding.Percentile(hist, 0.98);
        double mean = 0;
        for (int i = 0; i < 256; i++)
        {
            mean += (double)i * hist[i];
        }

        mean /= image.Pixels.Length;
        double contrast = (hi - lo) * 100.0 / 255;
        double noise = ImageOps.EstimateNoise(image);
        return new ImageQuality
        {
            Noise = System.Math.Round(noise, 1),
            Noisy = hi > lo && noise > MaxNoiseRatio * (hi - lo),
            Contrast = System.Math.Round(contrast, 1),
            MeanGray = System.Math.Round(mean, 1),
            Sharpness = System.Math.Round(Gradient.LaplacianVariance(image, image.Bounds), 1),
            Adequate = contrast >= MinContrast,
        };
    }
}
