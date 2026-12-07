using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Anomaly;

/// <summary>
/// 统计异常检测：配准 → 全局亮度补偿（中位差）→ 逐像素与 3×3 邻域均值比较取最小差（容忍亚像素抖动）→
/// 超限像素连通成块 → 面积评级。
/// </summary>
public sealed class AnomalyDetector
{
    private readonly GradingProfile _p;

    public AnomalyDetector(GradingProfile? profile = null)
    {
        _p = profile ?? GradingProfile.Default;
    }

    public QualityMetric Detect(GrayImage image, ImageRect rect, AnomalyModel model, List<Finding> findings)
    {
        if (!model.IsValid)
        {
            findings.Add(new Finding("anomaly_model_invalid", EVerdict.Error, $"异常检测模型无效（良品数 {model.SampleCount}，至少 {AnomalyTrainer.MinSamples}）", rect));
            return new QualityMetric("anomaly_area", "异常面积", 0, 0, "px") { Note = "模型无效" };
        }

        var meanImg = new GrayImage(model.Width, model.Height, model.DecodeMean());
        byte[] std = model.DecodeStdDev();
        MatchResult m = TemplateMatcher.Search(image, meanImg, rect.X, rect.Y, Math.Max(0, model.SearchRadius));
        if (m.Score <= -1)
        {
            findings.Add(new Finding("anomaly_align_failed", EVerdict.Fail, "异常检测配准失败（区域越界或模型无纹理）", rect));
            return new QualityMetric("anomaly_area", "异常面积", 0, 0, "px") { Note = "配准失败" };
        }

        var aligned = new ImageRect(m.X, m.Y, model.Width, model.Height);
        GrayImage actual = image.Crop(aligned);
        int w = model.Width;
        int h = model.Height;
        var diffs = new double[actual.Pixels.Length];
        for (int i = 0; i < diffs.Length; i++)
        {
            diffs[i] = actual.Pixels[i] - meanImg.Pixels[i];
        }

        double offset = ImageOps.Median(diffs);
        var mask = new BinaryMask(w, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double v = actual[x, y] - offset;
                double best = double.MaxValue;
                int bestIdx = y * w + x;
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int xx = x + dx;
                        int yy = y + dy;
                        if (xx < 0 || yy < 0 || xx >= w || yy >= h)
                        {
                            continue;
                        }

                        double d = Math.Abs(v - meanImg[xx, yy]);
                        if (d < best)
                        {
                            best = d;
                            bestIdx = yy * w + xx;
                        }
                    }
                }

                double limit = Math.Max(model.Sigma * std[bestIdx], model.MinDifference);
                mask[x, y] = best > limit;
            }
        }

        List<Blob> blobs = ConnectedComponents.Find(mask, 2);
        int maxArea = blobs.Count == 0 ? 0 : blobs.Max(b => b.Area);
        foreach (Blob b in blobs.Where(b => b.Area > model.MaxDefectArea).OrderByDescending(b => b.Area).Take(10))
        {
            findings.Add(new Finding("anomaly", EVerdict.Fail, $"与良品统计不一致 {b.Area}px", b.Bounds.Offset(aligned.X, aligned.Y)));
        }

        double grade = _p.DefectAreaRatio.Continuous((double)maxArea / Math.Max(1, model.MaxDefectArea));
        return new QualityMetric("anomaly_area", "最大异常块", maxArea, grade, "px")
        {
            Note = $"良品 {model.SampleCount} 张，相关度 {m.Score:F2}，亮度补偿 {offset:+0;-0;0}",
        };
    }
}
