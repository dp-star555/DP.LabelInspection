using System.Linq;
using System;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>阈值与直方图统计。约定：标签为浅底深墨，墨迹 = 暗像素。</summary>
public static class Thresholding
{
    public static int[] Histogram(GrayImage image, ImageRect? rect = null)
    {
        ImageRect r = (rect ?? image.Bounds).ClampTo(image.Width, image.Height);
        var hist = new int[256];
        for (int y = r.Y; y < r.Bottom; y++)
        {
            int row = y * image.Width;
            for (int x = r.X; x < r.Right; x++)
            {
                hist[image.Pixels[row + x]]++;
            }
        }

        return hist;
    }

    /// <summary>直方图百分位（0..1）。</summary>
    public static int Percentile(int[] hist, double p)
    {
        long total = 0;
        foreach (int h in hist)
        {
            total += h;
        }

        if (total == 0)
        {
            return 0;
        }

        long target = (long)Math.Ceiling(Math.Clamp(p, 0, 1) * total);
        long acc = 0;
        for (int i = 0; i < 256; i++)
        {
            acc += hist[i];
            if (acc >= target && acc > 0)
            {
                return i;
            }
        }

        return 255;
    }

    /// <summary>Otsu 全局阈值。返回 t：灰度 &lt;= t 视为墨迹。</summary>
    public static int Otsu(int[] hist)
    {
        long total = 0;
        double sum = 0;
        for (int i = 0; i < 256; i++)
        {
            total += hist[i];
            sum += (double)i * hist[i];
        }

        if (total == 0)
        {
            return 127;
        }

        double sumB = 0;
        long wB = 0;
        double best = -1;
        int threshold = 127;
        for (int t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0)
            {
                continue;
            }

            long wF = total - wB;
            if (wF == 0)
            {
                break;
            }

            sumB += (double)t * hist[t];
            double mB = sumB / wB;
            double mF = (sum - sumB) / wF;
            double between = (double)wB * wF * (mB - mF) * (mB - mF);
            if (between > best)
            {
                best = between;
                threshold = t;
            }
        }

        return threshold;
    }

    /// <summary>
    /// 文字行二值化：行内背景（按列取亮端再横向取包络）基本一致时与全局 Otsu 完全相同；
    /// 背景沿行明显变化（光照梯度/阴影，亮暗比 &gt; 1.15）时先按列把背景拉平再 Otsu，
    /// 否则偏暗一端的字会变粗粘连、偏亮一端的细笔画会断。
    /// </summary>
    public static BinaryMask TextLine(GrayImage crop)
    {
        int w = crop.Width;
        int h = crop.Height;
        if (w < 8 || h < 4)
        {
            return Global(crop, Otsu(Histogram(crop)));
        }

        var col = new double[w];
        var buf = new byte[h];
        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++)
            {
                buf[y] = crop[x, y];
            }

            Array.Sort(buf);
            col[x] = buf[Math.Min(h - 1, (int)(0.9 * h))];
        }

        int win = Math.Max(4, h);
        var env = new double[w];
        for (int x = 0; x < w; x++)
        {
            double m = 0;
            for (int k = Math.Max(0, x - win); k <= Math.Min(w - 1, x + win); k++)
            {
                m = Math.Max(m, col[k]);
            }

            env[x] = Math.Max(1, m);
        }

        double lo = env.Min();
        double hi = env.Max();
        if (hi / lo <= 1.15)
        {
            return Global(crop, Otsu(Histogram(crop)));
        }

        double target = env.Average();
        var flat = new GrayImage(w, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                flat[x, y] = (byte)Math.Clamp(Math.Round(crop[x, y] * target / env[x]), 0, 255);
            }
        }

        return Global(flat, Otsu(Histogram(flat)));
    }

    public static BinaryMask Global(GrayImage image, int threshold)
    {
        var mask = new BinaryMask(image.Width, image.Height);
        for (int i = 0; i < image.Pixels.Length; i++)
        {
            mask.Data[i] = image.Pixels[i] <= threshold;
        }

        return mask;
    }

    /// <summary>
    /// Sauvola 局部阈值（积分图实现），对光照不均更稳健。
    /// minContrast：局部窗口标准差低于该值且灰度接近背景时判为背景，避免纯白区噪声被放大。
    /// dynamicRange：标准差的归一化尺度 R（经典取 128，假设纸/墨反差接近满量程）。
    /// 淡墨、低反差打印时应取实际反差的一半左右，否则密集墨迹处（二维码、粗字）阈值偏低、墨迹被打碎。
    /// </summary>
    public static BinaryMask Sauvola(GrayImage image, int window, double k = 0.25, double minContrast = 12, double dynamicRange = 128)
    {
        int w = image.Width;
        int h = image.Height;
        window = Math.Max(3, window | 1);
        int half = window / 2;
        var sum = new double[(w + 1) * (h + 1)];
        var sq = new double[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            double rowSum = 0;
            double rowSq = 0;
            for (int x = 0; x < w; x++)
            {
                double v = image.Pixels[y * w + x];
                rowSum += v;
                rowSq += v * v;
                sum[(y + 1) * (w + 1) + x + 1] = sum[y * (w + 1) + x + 1] + rowSum;
                sq[(y + 1) * (w + 1) + x + 1] = sq[y * (w + 1) + x + 1] + rowSq;
            }
        }

        int globalT = Otsu(Histogram(image));
        var mask = new BinaryMask(w, h);
        System.Threading.Tasks.Parallel.For(0, h, y =>
        {
            int y0 = Math.Max(0, y - half);
            int y1 = Math.Min(h, y + half + 1);
            for (int x = 0; x < w; x++)
            {
                int x0 = Math.Max(0, x - half);
                int x1 = Math.Min(w, x + half + 1);
                double n = (double)(x1 - x0) * (y1 - y0);
                double s = sum[y1 * (w + 1) + x1] - sum[y0 * (w + 1) + x1] - sum[y1 * (w + 1) + x0] + sum[y0 * (w + 1) + x0];
                double s2 = sq[y1 * (w + 1) + x1] - sq[y0 * (w + 1) + x1] - sq[y1 * (w + 1) + x0] + sq[y0 * (w + 1) + x0];
                double mean = s / n;
                double std = Math.Sqrt(Math.Max(0, s2 / n - mean * mean));
                byte v = image.Pixels[y * w + x];
                bool ink;
                if (std < minContrast)
                {
                    // 平坦窗口：整块墨迹（大面积实心）或纯背景，用全局阈值裁决；
                    // 大片空白里孤立的小墨点几乎不改变窗口方差，但它本身比全局阈值暗、且远暗于周围，同样是墨迹。
                    ink = v <= globalT && (mean <= globalT + minContrast || mean - v >= 4 * minContrast);
                }
                else
                {
                    // 阈值不超过局部均值：墨迹总比周围暗。R 取小值时，窗口跨到暗背景（纸边外）会让 std > R、阈值高过均值，把纸面误判成墨。
                    double t = Math.Min(mean, mean * (1 + k * (std / dynamicRange - 1)));
                    ink = v <= t;
                }

                mask.Data[y * w + x] = ink;
            }
        });

        return mask;
    }
}
