using System;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Bench;

/// <summary>成像退化：模拟不同现场的相机、光源、贴标与打印状态。全部确定性（固定随机种子）。</summary>
internal static class Degrade
{
    public static GrayImage Upscale(GrayImage src, int f)
    {
        var dst = new GrayImage(src.Width * f, src.Height * f);
        for (int y = 0; y < dst.Height; y++)
        {
            for (int x = 0; x < dst.Width; x++)
            {
                dst[x, y] = src[x / f, y / f];
            }
        }

        return dst;
    }

    /// <summary>面积平均缩小（模拟更低的相机分辨率 / 更大的视野）。</summary>
    public static GrayImage Downscale(GrayImage src, double f)
    {
        int w = Math.Max(1, (int)(src.Width * f));
        int h = Math.Max(1, (int)(src.Height * f));
        var dst = new GrayImage(w, h);
        double inv = 1 / f;
        for (int y = 0; y < h; y++)
        {
            int y0 = (int)(y * inv);
            int y1 = Math.Min(src.Height, Math.Max(y0 + 1, (int)((y + 1) * inv)));
            for (int x = 0; x < w; x++)
            {
                int x0 = (int)(x * inv);
                int x1 = Math.Min(src.Width, Math.Max(x0 + 1, (int)((x + 1) * inv)));
                long s = 0;
                for (int yy = y0; yy < y1; yy++)
                {
                    for (int xx = x0; xx < x1; xx++)
                    {
                        s += src[xx, yy];
                    }
                }

                dst[x, y] = (byte)(s / ((x1 - x0) * (y1 - y0)));
            }
        }

        return dst;
    }

    /// <summary>可分离高斯模糊（离焦/运动以外的光学模糊）。</summary>
    public static GrayImage Blur(GrayImage src, double sigma)
    {
        if (sigma <= 0)
        {
            return src;
        }

        int r = (int)Math.Ceiling(sigma * 3);
        var k = new double[2 * r + 1];
        double sum = 0;
        for (int i = -r; i <= r; i++)
        {
            k[i + r] = Math.Exp(-i * i / (2 * sigma * sigma));
            sum += k[i + r];
        }

        for (int i = 0; i < k.Length; i++)
        {
            k[i] /= sum;
        }

        int w = src.Width;
        int h = src.Height;
        var tmp = new double[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double v = 0;
                for (int i = -r; i <= r; i++)
                {
                    v += k[i + r] * src.GetClamped(x + i, y);
                }

                tmp[y * w + x] = v;
            }
        }

        var dst = new GrayImage(w, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double v = 0;
                for (int i = -r; i <= r; i++)
                {
                    v += k[i + r] * tmp[Math.Clamp(y + i, 0, h - 1) * w + x];
                }

                dst[x, y] = (byte)Math.Clamp(Math.Round(v), 0, 255);
            }
        }

        return dst;
    }

    public static void Noise(GrayImage img, double sigma, int seed)
    {
        var rnd = new Random(seed);
        for (int i = 0; i < img.Pixels.Length; i++)
        {
            double u1 = 1 - rnd.NextDouble();
            double u2 = rnd.NextDouble();
            double n = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2) * sigma;
            img.Pixels[i] = (byte)Math.Clamp(img.Pixels[i] + n, 0, 255);
        }
    }

    /// <summary>线性光照梯度：左侧亮度 ×1，右侧 ×<paramref name="right"/>（侧光、光源老化）。</summary>
    public static void Ramp(GrayImage img, double right)
    {
        for (int y = 0; y < img.Height; y++)
        {
            for (int x = 0; x < img.Width; x++)
            {
                double g = 1 + (right - 1) * x / (img.Width - 1.0);
                img[x, y] = (byte)Math.Clamp(img[x, y] * g, 0, 255);
            }
        }
    }

    /// <summary>暗角：边角亮度 ×<paramref name="corner"/>。</summary>
    public static void Vignette(GrayImage img, double corner)
    {
        double cx = img.Width / 2.0;
        double cy = img.Height / 2.0;
        double rmax = Math.Sqrt(cx * cx + cy * cy);
        for (int y = 0; y < img.Height; y++)
        {
            for (int x = 0; x < img.Width; x++)
            {
                double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / rmax;
                double g = 1 - (1 - corner) * d * d;
                img[x, y] = (byte)Math.Clamp(img[x, y] * g, 0, 255);
            }
        }
    }

    /// <summary>整体增益（曝光）：&lt;1 偏暗，&gt;1 过曝（纸面饱和、墨迹变浅）。</summary>
    public static void Gain(GrayImage img, double gain, double offset = 0)
    {
        for (int i = 0; i < img.Pixels.Length; i++)
        {
            img.Pixels[i] = (byte)Math.Clamp(img.Pixels[i] * gain + offset, 0, 255);
        }
    }

    /// <summary>镜面反光：椭圆区域内向 255 混合（中心饱和）。</summary>
    public static void Glare(GrayImage img, int cx, int cy, int rx, int ry)
    {
        for (int y = Math.Max(0, cy - ry); y < Math.Min(img.Height, cy + ry); y++)
        {
            for (int x = Math.Max(0, cx - rx); x < Math.Min(img.Width, cx + rx); x++)
            {
                double d = Math.Pow((x - cx) / (double)rx, 2) + Math.Pow((y - cy) / (double)ry, 2);
                if (d < 1)
                {
                    double a = Math.Min(1, 1.4 * (1 - d));
                    img[x, y] = (byte)Math.Clamp(img[x, y] * (1 - a) + 255 * a, 0, 255);
                }
            }
        }
    }

    /// <summary>绕图像中心旋转（双线性），图外取边缘值。</summary>
    public static GrayImage Rotate(GrayImage src, double degrees)
    {
        if (Math.Abs(degrees) < 1e-9)
        {
            return src;
        }

        double a = degrees * Math.PI / 180;
        double c = Math.Cos(a);
        double s = Math.Sin(a);
        double cx = src.Width / 2.0;
        double cy = src.Height / 2.0;
        var dst = new GrayImage(src.Width, src.Height);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                double sx = c * (x - cx) + s * (y - cy) + cx;
                double sy = -s * (x - cx) + c * (y - cy) + cy;
                int x0 = (int)Math.Floor(sx);
                int y0 = (int)Math.Floor(sy);
                double fx = sx - x0;
                double fy = sy - y0;
                double v = src.GetClamped(x0, y0) * (1 - fx) * (1 - fy) + src.GetClamped(x0 + 1, y0) * fx * (1 - fy)
                    + src.GetClamped(x0, y0 + 1) * (1 - fx) * fy + src.GetClamped(x0 + 1, y0 + 1) * fx * fy;
                dst[x, y] = (byte)Math.Round(v);
            }
        }

        return dst;
    }

    /// <summary>降低印刷反差：墨迹向纸面方向提亮（碳带浓度低、热敏纸发灰）。</summary>
    public static void InkLevel(GrayImage img, byte paper, byte ink)
    {
        for (int i = 0; i < img.Pixels.Length; i++)
        {
            double t = (paper - img.Pixels[i]) / (double)(paper - 20);
            if (t > 0)
            {
                img.Pixels[i] = (byte)Math.Clamp(paper - t * (paper - ink), 0, 255);
            }
        }
    }

    /// <summary>横向运动模糊（传送带速度快、曝光时间长）：长度 <paramref name="len"/> 像素的水平均值。</summary>
    public static GrayImage MotionBlur(GrayImage src, int len)
    {
        var dst = new GrayImage(src.Width, src.Height);
        int h = len / 2;
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                int sum = 0;
                for (int k = -h; k < len - h; k++)
                {
                    sum += src.GetClamped(x + k, y);
                }

                dst[x, y] = (byte)(sum / len);
            }
        }

        return dst;
    }

    /// <summary>JPEG 压缩后再解码（相机/传输压缩）。</summary>
    public static GrayImage Jpeg(GrayImage src, int quality)
    {
        var info = new SkiaSharp.SKImageInfo(src.Width, src.Height, SkiaSharp.SKColorType.Gray8, SkiaSharp.SKAlphaType.Opaque);
        using var bmp = new SkiaSharp.SKBitmap(info);
        System.Runtime.InteropServices.Marshal.Copy(src.Pixels, 0, bmp.GetPixels(), src.Pixels.Length);
        using SkiaSharp.SKData data = bmp.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, quality);
        using var back = SkiaSharp.SKBitmap.Decode(data);
        var dst = new GrayImage(src.Width, src.Height);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                dst[x, y] = back.GetPixel(x, y).Red;
            }
        }

        return dst;
    }

    /// <summary>
    /// 梯形透视：上边宽度 ×(1-k)、下边 ×(1+k)（相机绕水平轴没有正对标签）。
    /// 用真实的单应变换（行距也随远近变化），不是逐行线性缩放：后者不是相机能拍出来的几何，
    /// 会让按四角求单应采样的读码器（如 QR）中部错位约一个模块。
    /// </summary>
    public static GrayImage Keystone(GrayImage src, double k)
    {
        var dst = new GrayImage(src.Width, src.Height);
        double cx = src.Width / 2.0;
        double h = src.Height;
        // 源行 v∈[0,1] → 目标行 y = H(1+a)v/(1+av)，该行宽度比例 (1-k)/(1+av)，a 使底边比例为 1+k。
        double a = -2 * k / (1 + k);
        for (int y = 0; y < src.Height; y++)
        {
            double v = y / (h * (1 + a) - a * y);
            double scale = (1 - k) / (1 + a * v);
            double sy = v * h;
            int y0 = (int)Math.Floor(sy);
            double fy = sy - y0;
            for (int x = 0; x < src.Width; x++)
            {
                double sx = cx + (x - cx) / scale;
                int x0 = (int)Math.Floor(sx);
                double fx = sx - x0;
                double top = src.GetClamped(x0, y0) * (1 - fx) + src.GetClamped(x0 + 1, y0) * fx;
                double bottom = src.GetClamped(x0, y0 + 1) * (1 - fx) + src.GetClamped(x0 + 1, y0 + 1) * fx;
                dst[x, y] = (byte)Math.Round(top * (1 - fy) + bottom * fy);
            }
        }

        return dst;
    }

    /// <summary>墨迹向外扩 <paramref name="r"/> 像素（洇墨/加热过高）：最小值滤波。</summary>
    public static GrayImage Bleed(GrayImage src, int r)
    {
        var dst = new GrayImage(src.Width, src.Height);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                int m = 255;
                for (int dy = -r; dy <= r; dy++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (dx * dx + dy * dy <= r * r)
                        {
                            m = Math.Min(m, src.GetClamped(x + dx, y + dy));
                        }
                    }
                }

                dst[x, y] = (byte)m;
            }
        }

        return dst;
    }

    /// <summary>墨迹向内收 <paramref name="r"/> 像素（墨淡/加热不足）：最大值滤波。</summary>
    public static GrayImage Thin(GrayImage src, int r)
    {
        var dst = new GrayImage(src.Width, src.Height);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                int m = 0;
                for (int dy = -r; dy <= r; dy++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (dx * dx + dy * dy <= r * r)
                        {
                            m = Math.Max(m, src.GetClamped(x + dx, y + dy));
                        }
                    }
                }

                dst[x, y] = (byte)m;
            }
        }

        return dst;
    }

    /// <summary>背景麻点（纸纤维、底材斑点、灰尘）：每万像素 <paramref name="perTenThousand"/> 个 1–2px 的暗点。</summary>
    public static void Speckle(GrayImage img, double perTenThousand, byte level, int seed)
    {
        var rnd = new Random(seed);
        int n = (int)(img.Width * img.Height * perTenThousand / 10000);
        for (int i = 0; i < n; i++)
        {
            int x = rnd.Next(img.Width - 2);
            int y = rnd.Next(img.Height - 2);
            int sz = 1 + rnd.Next(2);
            for (int dy = 0; dy < sz; dy++)
            {
                for (int dx = 0; dx < sz; dx++)
                {
                    img[x + dx, y + dy] = (byte)Math.Min(img[x + dx, y + dy], level);
                }
            }
        }
    }
}
