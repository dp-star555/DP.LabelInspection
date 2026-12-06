using System;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>归一化互相关（NCC）模板搜索，用于锚点定位与参考图配准。</summary>
public static class TemplateMatcher
{
    /// <summary>
    /// 在 image 中以 expected 为中心、±radius 范围内搜索 template 左上角的最佳位置。
    /// 先在 2 倍降采样上粗搜，再全分辨率局部精搜。
    /// </summary>
    public static MatchResult Search(GrayImage image, GrayImage template, int expectedX, int expectedY, int radius)
    {
        int step = radius > 16 && template.Width >= 16 && template.Height >= 16 ? 2 : 1;
        MatchResult coarse = Scan(image, template, expectedX, expectedY, radius, step);
        if (step == 1 || coarse.Score <= -1)
        {
            return coarse;
        }

        return Scan(image, template, coarse.X, coarse.Y, step + 1, 1);
    }

    private static MatchResult Scan(GrayImage image, GrayImage template, int cx, int cy, int radius, int step)
    {
        double tMean = 0;
        foreach (byte b in template.Pixels)
        {
            tMean += b;
        }

        tMean /= template.Pixels.Length;
        double tVar = 0;
        foreach (byte b in template.Pixels)
        {
            tVar += (b - tMean) * (b - tMean);
        }

        var best = new MatchResult(cx, cy, -1);
        if (tVar < 1e-6)
        {
            return best;
        }

        for (int dy = -radius; dy <= radius; dy += step)
        {
            for (int dx = -radius; dx <= radius; dx += step)
            {
                int ox = cx + dx;
                int oy = cy + dy;
                if (ox < 0 || oy < 0 || ox + template.Width > image.Width || oy + template.Height > image.Height)
                {
                    continue;
                }

                double s = Ncc(image, template, ox, oy, tMean, tVar, step);
                if (s > best.Score)
                {
                    best = new MatchResult(ox, oy, s);
                }
            }
        }

        return best;
    }

    private static double Ncc(GrayImage image, GrayImage t, int ox, int oy, double tMean, double tVar, int step)
    {
        double sumI = 0;
        double sumI2 = 0;
        double sumIT = 0;
        int n = 0;
        double tVarSub = 0;
        for (int y = 0; y < t.Height; y += step)
        {
            int irow = (oy + y) * image.Width + ox;
            int trow = y * t.Width;
            for (int x = 0; x < t.Width; x += step)
            {
                double iv = image.Pixels[irow + x];
                double tv = t.Pixels[trow + x] - tMean;
                sumI += iv;
                sumI2 += iv * iv;
                sumIT += iv * tv;
                tVarSub += tv * tv;
                n++;
            }
        }

        double iVar = sumI2 - sumI * sumI / n;
        double denom = Math.Sqrt(Math.Max(iVar, 1e-9) * Math.Max(step == 1 ? tVar : tVarSub, 1e-9));
        return sumIT / denom;
    }
}
