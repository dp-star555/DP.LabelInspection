using System;
using System.Linq;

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

    /// <summary>顺时针旋转 <paramref name="turns"/>×90°（0–3）。180° 直接倒序像素，不经过两次转置。</summary>
    public static GrayImage RotateQuarter(GrayImage src, int turns)
    {
        turns = ((turns % 4) + 4) % 4;
        switch (turns)
        {
            case 0:
                return src;
            case 1:
                return Rotate90(src);
            case 2:
                var dst = new byte[src.Pixels.Length];
                for (int i = 0, j = dst.Length - 1; i < dst.Length; i++, j--)
                {
                    dst[j] = src.Pixels[i];
                }

                return new GrayImage(src.Width, src.Height, dst);
            default:
                return RotateQuarter(Rotate90(src), 2);
        }
    }

    /// <summary>
    /// <see cref="RotateQuarter"/> 后图像中的点换算回原图（原图尺寸 <paramref name="originalWidth"/>×<paramref name="originalHeight"/>）。
    /// 按像素中心计，返回的是对应原图像素。
    /// </summary>
    public static (int X, int Y) UnrotatePoint(int x, int y, int turns, int originalWidth, int originalHeight)
    {
        turns = ((turns % 4) + 4) % 4;
        return turns switch
        {
            1 => (y, originalHeight - 1 - x),
            2 => (originalWidth - 1 - x, originalHeight - 1 - y),
            3 => (originalWidth - 1 - y, x),
            _ => (x, y),
        };
    }

    /// <summary><see cref="RotateQuarter"/> 后图像中的矩形换算回原图。</summary>
    public static ImageRect UnrotateRect(ImageRect r, int turns, int originalWidth, int originalHeight)
    {
        (int x0, int y0) = UnrotatePoint(r.X, r.Y, turns, originalWidth, originalHeight);
        (int x1, int y1) = UnrotatePoint(r.Right - 1, r.Bottom - 1, turns, originalWidth, originalHeight);
        return ImageRect.FromBounds(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1) + 1, Math.Max(y0, y1) + 1);
    }

    /// <summary>原图中的矩形换算到 <see cref="RotateQuarter"/> 后的图像。</summary>
    public static ImageRect RotateRect(ImageRect r, int turns, int originalWidth, int originalHeight)
    {
        turns = ((turns % 4) + 4) % 4;
        // 正向 = 在旋转后图像尺寸上做 (4 - turns) 次反向换算。
        bool swap = turns % 2 == 1;
        return UnrotateRect(r, 4 - turns, swap ? originalHeight : originalWidth, swap ? originalWidth : originalHeight);
    }

    /// <summary>
    /// 小角度纠偏：输出图中的水平线对应原图中角度为 <paramref name="degrees"/> 的线（绕图像中心，双线性，图外取边缘值）。
    /// </summary>
    public static GrayImage Deskew(GrayImage src, double degrees)
    {
        double a = degrees * Math.PI / 180;
        double c = Math.Cos(a);
        double s = Math.Sin(a);
        int w = src.Width;
        int h = src.Height;
        double cx = w / 2.0;
        double cy = h / 2.0;
        var dst = new byte[w * h];
        System.Threading.Tasks.Parallel.For(0, h, y =>
        {
            double dy = y - cy;
            for (int x = 0; x < w; x++)
            {
                double dx = x - cx;
                double sx = c * dx - s * dy + cx;
                double sy = s * dx + c * dy + cy;
                int x0 = (int)Math.Floor(sx);
                int y0 = (int)Math.Floor(sy);
                double fx = sx - x0;
                double fy = sy - y0;
                // Catmull-Rom 三次插值：比双线性少丢边缘反差（细条/细笔画重采样后 ECmin、调制度不被压低）。
                Span<double> wx = stackalloc double[4];
                Span<double> wy = stackalloc double[4];
                CubicWeights(fx, wx);
                CubicWeights(fy, wy);
                double v = 0;
                bool inside = x0 >= 1 && y0 >= 1 && x0 + 2 < w && y0 + 2 < h;
                for (int j = 0; j < 4; j++)
                {
                    double row = 0;
                    int yy = y0 - 1 + j;
                    for (int i = 0; i < 4; i++)
                    {
                        int xx = x0 - 1 + i;
                        row += wx[i] * (inside ? src.Pixels[yy * w + xx] : src.GetClamped(xx, yy));
                    }

                    v += wy[j] * row;
                }

                v = Math.Clamp(v, 0, 255);
                dst[y * w + x] = (byte)(v + 0.5);
            }
        });
        return new GrayImage(w, h, dst);
    }

    private static void CubicWeights(double t, Span<double> w)
    {
        double t2 = t * t;
        double t3 = t2 * t;
        w[0] = 0.5 * (-t3 + 2 * t2 - t);
        w[1] = 0.5 * (3 * t3 - 5 * t2 + 2);
        w[2] = 0.5 * (-3 * t3 + 4 * t2 + t);
        w[3] = 0.5 * (t3 - t2);
    }

    /// <summary><see cref="Deskew"/> 输出图中的矩形换算回原图（四角变换后取外接框）。</summary>
    public static ImageRect UndeskewRect(ImageRect r, double degrees, int width, int height)
    {
        double a = degrees * Math.PI / 180;
        double c = Math.Cos(a);
        double s = Math.Sin(a);
        double cx = width / 2.0;
        double cy = height / 2.0;
        double minX = double.MaxValue;
        double minY = double.MaxValue;
        double maxX = double.MinValue;
        double maxY = double.MinValue;
        foreach ((double px, double py) in new[] { ((double)r.X, (double)r.Y), (r.Right, r.Y), (r.X, r.Bottom), (r.Right, r.Bottom) })
        {
            double dx = px - cx;
            double dy = py - cy;
            double sx = c * dx - s * dy + cx;
            double sy = s * dx + c * dy + cy;
            minX = Math.Min(minX, sx);
            minY = Math.Min(minY, sy);
            maxX = Math.Max(maxX, sx);
            maxY = Math.Max(maxY, sy);
        }

        return ImageRect.FromBounds((int)Math.Floor(minX), (int)Math.Floor(minY), (int)Math.Ceiling(maxX), (int)Math.Ceiling(maxY)).ClampTo(width, height);
    }

    /// <summary>
    /// 估计图像的随机噪声标准差（灰度级）：取 3×3 拉普拉斯残差的中位绝对偏差（MAD），
    /// 文字/条码边缘只占少数像素，不影响中位数。按网格抽样，耗时与图像尺寸基本无关。
    /// </summary>
    public static double EstimateNoise(GrayImage img, ImageRect? area = null)
    {
        ImageRect a = (area ?? img.Bounds).ClampTo(img.Width, img.Height);
        if (a.Width < 8 || a.Height < 8)
        {
            return 0;
        }

        int step = Math.Max(1, (int)Math.Sqrt((double)a.Width * a.Height / 200000));
        var hist = new int[1024];
        int n = 0;
        int w = img.Width;
        byte[] p = img.Pixels;
        for (int y = a.Y + 1; y < a.Bottom - 1; y += step)
        {
            for (int x = a.X + 1; x < a.Right - 1; x += step)
            {
                int i = y * w + x;
                // 残差 = 4·中心 − 上下左右；高斯噪声下方差 = 20σ²。
                int r = 4 * p[i] - p[i - 1] - p[i + 1] - p[i - w] - p[i + w];
                hist[Math.Min(1023, Math.Abs(r))]++;
                n++;
            }
        }

        if (n == 0)
        {
            return 0;
        }

        int half = (n + 1) / 2;
        int acc = 0;
        int med = 0;
        for (int i = 0; i < hist.Length; i++)
        {
            acc += hist[i];
            if (acc >= half)
            {
                med = i;
                break;
            }
        }

        // |r| 的中位数 = 0.6745·σr，σr = √20·σ。
        return med / 0.6745 / Math.Sqrt(20);
    }

    /// <summary>可分离高斯平滑（并行）。sigma ≤ 0 时原样返回。</summary>
    public static GrayImage GaussianBlur(GrayImage src, double sigma)
    {
        if (sigma <= 0)
        {
            return src;
        }

        int r = Math.Max(1, (int)Math.Ceiling(sigma * 2.5));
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
        var tmp = new float[w * h];
        System.Threading.Tasks.Parallel.For(0, h, y =>
        {
            int o = y * w;
            for (int x = 0; x < w; x++)
            {
                double v = 0;
                for (int i = -r; i <= r; i++)
                {
                    int xx = Math.Clamp(x + i, 0, w - 1);
                    v += k[i + r] * src.Pixels[o + xx];
                }

                tmp[o + x] = (float)v;
            }
        });
        var dst = new byte[w * h];
        System.Threading.Tasks.Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                double v = 0;
                for (int i = -r; i <= r; i++)
                {
                    int yy = Math.Clamp(y + i, 0, h - 1);
                    v += k[i + r] * tmp[yy * w + x];
                }

                dst[y * w + x] = (byte)Math.Clamp(v + 0.5, 0, 255);
            }
        });
        return new GrayImage(w, h, dst);
    }

    /// <summary>整数倍块平均缩小（用于只需要粗尺度信息的分析，如方向/倾斜判断）。</summary>
    /// <summary>
    /// 照明不均程度 0–1：在缩小 4 倍的图上用最大值滤波估计纸面亮度，只取较亮的 60%（纸面）拟合一个平面，
    /// 1 − 平面在四角的最小值 / 最大值。0 = 纸面各处一样亮；0.5 = 一侧只有另一侧一半亮。
    /// 用平面而不是直接取最暗处：区域里混进标签外的深色背景、粗边框、大色块时不会被当成照明不均。
    /// k 同 <see cref="FlattenIllumination"/>（原图像素）。
    /// </summary>
    public static double IlluminationUnevenness(GrayImage src, int k)
    {
        int f = src.Width >= 64 && src.Height >= 64 ? 4 : 1;
        GrayImage small = Shrink(src, f);
        int w = small.Width;
        int h = small.Height;
        if (w < 4 || h < 4)
        {
            return 0;
        }

        byte[] bg = MaxFilter(small, Math.Max(3, k / f) | 1);
        byte[] sorted = (byte[])bg.Clone();
        Array.Sort(sorted);
        int cut = sorted[(int)(0.40 * (sorted.Length - 1))];
        double n = 0, sx = 0, sy = 0, sv = 0, sxx = 0, syy = 0, sxy = 0, sxv = 0, syv = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int v = bg[y * w + x];
                if (v < cut)
                {
                    continue;
                }

                n++;
                sx += x;
                sy += y;
                sv += v;
                sxx += x * (double)x;
                syy += y * (double)y;
                sxy += x * (double)y;
                sxv += x * (double)v;
                syv += y * (double)v;
            }
        }

        if (n < 10)
        {
            return 0;
        }

        // 最小二乘平面 v = a + b·x + c·y（中心化求解 2×2）。
        double mx = sx / n, my = sy / n, mv = sv / n;
        double cxx = sxx / n - mx * mx, cyy = syy / n - my * my, cxy = sxy / n - mx * my;
        double cxv = sxv / n - mx * mv, cyv = syv / n - my * mv;
        double det = cxx * cyy - cxy * cxy;
        double b = 0, c = 0;
        if (Math.Abs(det) > 1e-9)
        {
            b = (cxv * cyy - cyv * cxy) / det;
            c = (cyv * cxx - cxv * cxy) / det;
        }
        else if (cxx > 1e-9)
        {
            b = cxv / cxx;
        }
        else if (cyy > 1e-9)
        {
            c = cyv / cyy;
        }

        double a = mv - b * mx - c * my;
        double[] corners = { a, a + b * (w - 1), a + c * (h - 1), a + b * (w - 1) + c * (h - 1) };
        double lo = corners.Min();
        double hi = corners.Max();
        return hi <= 1 ? 0 : Math.Clamp(1 - Math.Max(0, lo) / hi, 0, 1);
    }

    /// <summary>
    /// 照明拉平：用 k×k 灰度最大值滤波（再平滑）估计纸面亮度，逐像素按它提亮到最亮纸面（第 95 百分位）的水平。
    /// 最亮处的灰度不变，所以反射率标定仍然有效。用于光照梯度、暗角下读码器全局阈值失效、反差被低估的情况。
    /// k 要大于最宽的深色块（条、模块团）。
    /// </summary>
    /// <param name="target">拉平后的纸面灰度；null = 保持最亮纸面（第 95 百分位）不变，用于评级。读码时可给固定值。</param>
    public static GrayImage FlattenIllumination(GrayImage src, int k, double? target = null)
    {
        int w = src.Width;
        int h = src.Height;
        byte[] bg = MaxFilter(src, k);
        GrayImage smooth = GaussianBlur(new GrayImage(w, h, bg), Math.Max(1, k / 4.0));
        byte[] sorted = (byte[])smooth.Pixels.Clone();
        Array.Sort(sorted);
        double level = target ?? Math.Max(16, (int)sorted[(int)(0.95 * (sorted.Length - 1))]);
        var dst = new GrayImage(w, h);
        for (int i = 0; i < dst.Pixels.Length; i++)
        {
            double b = Math.Max(16, (int)smooth.Pixels[i]);
            dst.Pixels[i] = (byte)Math.Clamp(Math.Round(level * src.Pixels[i] / b), 0, 255);
        }

        return dst;
    }

    /// <summary>k×k 灰度最大值滤波（可分离）。</summary>
    private static byte[] MaxFilter(GrayImage src, int k)
    {
        int w = src.Width;
        int h = src.Height;
        int r = Math.Max(1, k / 2);
        var tmp = new byte[w * h];
        var bg = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int m = 0;
                for (int xx = Math.Max(0, x - r); xx <= Math.Min(w - 1, x + r); xx++)
                {
                    m = Math.Max(m, src.Pixels[y * w + xx]);
                }

                tmp[y * w + x] = (byte)m;
            }
        }

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int m = 0;
                for (int yy = Math.Max(0, y - r); yy <= Math.Min(h - 1, y + r); yy++)
                {
                    m = Math.Max(m, tmp[yy * w + x]);
                }

                bg[y * w + x] = (byte)m;
            }
        }

        return bg;
    }

    public static GrayImage Shrink(GrayImage src, int f)
    {
        if (f <= 1)
        {
            return src;
        }

        int w = src.Width / f;
        int h = src.Height / f;
        var dst = new byte[w * h];
        int area = f * f;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int s = 0;
                for (int yy = 0; yy < f; yy++)
                {
                    int o = (y * f + yy) * src.Width + x * f;
                    for (int xx = 0; xx < f; xx++)
                    {
                        s += src.Pixels[o + xx];
                    }
                }

                dst[y * w + x] = (byte)(s / area);
            }
        }

        return new GrayImage(w, h, dst);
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
