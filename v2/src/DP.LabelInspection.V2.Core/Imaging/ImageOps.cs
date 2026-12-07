using System;

namespace DP.LabelInspection.V2.Imaging;

public static class ImageOps
{
    /// <summary>顺时针旋转 90°：原图 (x, y) → 新图 (H-1-y, x)。</summary>
    public static GrayImage Rotate90(GrayImage src)
    {
        int w = src.Width;
        int h = src.Height;
        var dst = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            int o = y * w;
            int nx = h - 1 - y;
            for (int x = 0; x < w; x++)
            {
                dst[x * h + nx] = src.Pixels[o + x];
            }
        }

        return new GrayImage(h, w, dst);
    }

    /// <summary><see cref="Rotate90"/> 后图像中的矩形换算回原图（原图高 <paramref name="originalHeight"/>）。</summary>
    public static ImageRect UnrotateRect90(ImageRect r, int originalHeight)
    {
        return new ImageRect(r.Y, originalHeight - r.X - r.Width, r.Height, r.Width);
    }

    public static GrayImage Transpose(GrayImage src)
    {
        var dst = new byte[src.Pixels.Length];
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                dst[x * src.Height + y] = src.Pixels[y * src.Width + x];
            }
        }

        return new GrayImage(src.Height, src.Width, dst);
    }

    public static double Mean(GrayImage img, BinaryMask? mask, bool maskValue)
    {
        double sum = 0;
        long n = 0;
        for (int i = 0; i < img.Pixels.Length; i++)
        {
            if (mask == null || mask.Data[i] == maskValue)
            {
                sum += img.Pixels[i];
                n++;
            }
        }

        return n == 0 ? double.NaN : sum / n;
    }

    public static double Median(double[] values)
    {
        if (values.Length == 0)
        {
            return 0;
        }

        var copy = (double[])values.Clone();
        Array.Sort(copy);
        int m = copy.Length / 2;
        return copy.Length % 2 == 1 ? copy[m] : (copy[m - 1] + copy[m]) / 2;
    }

    public static double StdDev(double[] values)
    {
        if (values.Length < 2)
        {
            return 0;
        }

        double mean = 0;
        foreach (double v in values)
        {
            mean += v;
        }

        mean /= values.Length;
        double sq = 0;
        foreach (double v in values)
        {
            sq += (v - mean) * (v - mean);
        }

        return Math.Sqrt(sq / (values.Length - 1));
    }

    /// <summary>参考图序列化格式："宽,高,Base64灰度"。</summary>
    public static string EncodeReference(GrayImage img)
    {
        return $"{img.Width},{img.Height},{Convert.ToBase64String(img.Pixels)}";
    }

    public static GrayImage DecodeReference(string encoded)
    {
        string[] parts = encoded.Split(',', 3);
        if (parts.Length != 3)
        {
            throw new FormatException("参考图格式无效");
        }

        int w = int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
        int h = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
        return new GrayImage(w, h, Convert.FromBase64String(parts[2]));
    }
}
