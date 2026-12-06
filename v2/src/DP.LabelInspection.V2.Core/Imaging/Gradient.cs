using System;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>Sobel 梯度。</summary>
public static class Gradient
{
    public static (float[] gx, float[] gy) Sobel(GrayImage img)
    {
        int w = img.Width;
        int h = img.Height;
        var gx = new float[w * h];
        var gy = new float[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int a = img.GetClamped(x - 1, y - 1);
                int b = img.GetClamped(x, y - 1);
                int c = img.GetClamped(x + 1, y - 1);
                int d = img.GetClamped(x - 1, y);
                int f = img.GetClamped(x + 1, y);
                int g = img.GetClamped(x - 1, y + 1);
                int hh = img.GetClamped(x, y + 1);
                int i = img.GetClamped(x + 1, y + 1);
                gx[y * w + x] = (c + 2 * f + i) - (a + 2 * d + g);
                gy[y * w + x] = (g + 2 * hh + i) - (a + 2 * b + c);
            }
        }

        return (gx, gy);
    }

    /// <summary>拉普拉斯方差，用作清晰度（对焦）指标。</summary>
    public static double LaplacianVariance(GrayImage img, ImageRect rect)
    {
        ImageRect r = rect.ClampTo(img.Width, img.Height);
        double sum = 0;
        double sq = 0;
        long n = 0;
        for (int y = r.Y + 1; y < r.Bottom - 1; y++)
        {
            for (int x = r.X + 1; x < r.Right - 1; x++)
            {
                double l = img[x - 1, y] + img[x + 1, y] + img[x, y - 1] + img[x, y + 1] - 4.0 * img[x, y];
                sum += l;
                sq += l * l;
                n++;
            }
        }

        if (n == 0)
        {
            return 0;
        }

        double mean = sum / n;
        return Math.Max(0, sq / n - mean * mean);
    }
}
