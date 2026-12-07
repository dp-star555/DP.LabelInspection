using System;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>归一化互相关（NCC）模板搜索，用于锚点定位与参考图配准。</summary>
public static class TemplateMatcher
{
    /// <summary>
    /// 在 image 中以 expected 为中心、±radius 范围内搜索 template 左上角的最佳位置。
    /// 搜索范围大时用块平均金字塔粗搜（每层约 ±12 个位置），再在全分辨率局部精搜，耗时与半径基本无关。
    /// </summary>
    public static MatchResult Search(GrayImage image, GrayImage template, int expectedX, int expectedY, int radius)
    {
        int factor = 1;
        while ((factor == 1 ? radius > 4 : radius / factor > 12) && template.Width / (factor * 2) >= 12 && template.Height / (factor * 2) >= 6 && factor < 16)
        {
            factor *= 2;
        }

        if (factor == 1)
        {
            return Scan(image, template, expectedX, expectedY, radius, 1);
        }

        // 只降采样搜索窗口，避免整图缩放。
        var window = new ImageRect(expectedX - radius, expectedY - radius, template.Width + 2 * radius, template.Height + 2 * radius);
        ImageRect clipped = window.ClampTo(image.Width, image.Height);
        if (clipped.Width < template.Width || clipped.Height < template.Height)
        {
            return new MatchResult(expectedX, expectedY, -1);
        }

        GrayImage smallImg = BlockMean(image, clipped, factor);
        GrayImage smallTpl = BlockMean(template, template.Bounds, factor);
        int ex = (expectedX - clipped.X) / factor;
        int ey = (expectedY - clipped.Y) / factor;
        MatchResult coarse = Scan(smallImg, smallTpl, ex, ey, radius / factor + 1, 1);
        if (coarse.Score <= -1)
        {
            return coarse;
        }

        // 逐层细化：每层只在上一层结果附近 ±2 搜索，大模板（整张标签）也能快速配准。
        int x = clipped.X + coarse.X * factor;
        int y = clipped.Y + coarse.Y * factor;
        for (int f = factor / 2; f >= 2; f /= 2)
        {
            var win = new ImageRect(x - 2 * f, y - 2 * f, template.Width + 4 * f, template.Height + 4 * f).ClampTo(image.Width, image.Height);
            if (win.Width < template.Width || win.Height < template.Height)
            {
                break;
            }

            MatchResult m = Scan(BlockMean(image, win, f), BlockMean(template, template.Bounds, f), (x - win.X) / f, (y - win.Y) / f, 2, 1);
            if (m.Score <= -1)
            {
                break;
            }

            x = win.X + m.X * f;
            y = win.Y + m.Y * f;
        }

        return Scan(image, template, x, y, 2, 1);
    }

    private static GrayImage BlockMean(GrayImage src, ImageRect r, int f)
    {
        int w = r.Width / f;
        int h = r.Height / f;
        var px = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int sum = 0;
                for (int yy = 0; yy < f; yy++)
                {
                    int row = (r.Y + y * f + yy) * src.Width + r.X + x * f;
                    for (int xx = 0; xx < f; xx++)
                    {
                        sum += src.Pixels[row + xx];
                    }
                }

                px[y * w + x] = (byte)(sum / (f * f));
            }
        }

        return new GrayImage(w, h, px);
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
