using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Quality;

/// <summary>整图成像条件评估（与印刷质量区分）：对比度过低时提示光源/曝光问题。</summary>
public static class ImageQualityAnalyzer
{
    public const double MinContrast = 25;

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
        return new ImageQuality
        {
            Contrast = System.Math.Round(contrast, 1),
            MeanGray = System.Math.Round(mean, 1),
            Sharpness = System.Math.Round(Gradient.LaplacianVariance(image, image.Bounds), 1),
            Adequate = contrast >= MinContrast,
        };
    }
}
