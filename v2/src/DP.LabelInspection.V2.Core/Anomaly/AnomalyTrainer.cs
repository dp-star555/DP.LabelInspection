using System;
using System.Collections.Generic;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Anomaly;

/// <summary>由多张良品训练逐像素统计模型。</summary>
public static class AnomalyTrainer
{
    public const int MinSamples = 3;

    /// <param name="samples">每张良品图及其中该区域的位置（已经过整体定位）。</param>
    public static AnomalyModel Train(IReadOnlyList<(GrayImage Image, ImageRect Rect)> samples, int searchRadius = 6)
    {
        if (samples.Count < MinSamples)
        {
            throw new ArgumentException($"至少需要 {MinSamples} 张良品才能训练（当前 {samples.Count} 张）");
        }

        ImageRect r0 = samples[0].Rect.ClampTo(samples[0].Image.Width, samples[0].Image.Height);
        if (r0.Width < 4 || r0.Height < 4)
        {
            throw new ArgumentException("区域超出图像或过小");
        }

        GrayImage template = samples[0].Image.Crop(r0);
        int n = template.Pixels.Length;
        var sum = new double[n];
        var sq = new double[n];
        int used = 0;
        foreach ((GrayImage img, ImageRect rect) in samples)
        {
            MatchResult m = TemplateMatcher.Search(img, template, rect.X, rect.Y, Math.Max(0, searchRadius));
            if (m.Score < 0.5)
            {
                throw new ArgumentException($"有良品无法与首张配准（相关度 {m.Score:F2}），请检查样本是否同一版式");
            }

            GrayImage crop = img.Crop(new ImageRect(m.X, m.Y, template.Width, template.Height));
            for (int i = 0; i < n; i++)
            {
                double v = crop.Pixels[i];
                sum[i] += v;
                sq[i] += v * v;
            }

            used++;
        }

        var mean = new byte[n];
        var std = new byte[n];
        for (int i = 0; i < n; i++)
        {
            double mu = sum[i] / used;
            double var = Math.Max(0, sq[i] / used - mu * mu) * used / (used - 1);
            mean[i] = (byte)Math.Clamp(Math.Round(mu), 0, 255);
            std[i] = (byte)Math.Clamp(Math.Round(Math.Sqrt(var)), 0, 255);
        }

        return new AnomalyModel
        {
            Width = template.Width,
            Height = template.Height,
            Mean = Convert.ToBase64String(mean),
            StdDev = Convert.ToBase64String(std),
            SampleCount = used,
            TrainedAt = DateTime.Now,
            SearchRadius = searchRadius,
        };
    }
}
