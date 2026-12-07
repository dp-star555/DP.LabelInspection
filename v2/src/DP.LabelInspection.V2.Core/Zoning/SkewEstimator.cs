using System;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Zoning;

/// <summary>
/// 小角度倾斜估计（贴标歪斜、相机安装角度）：在纸面内的墨迹上做投影剖面分析，
/// 文字行、条码上下沿、框线在正确角度下投影最“尖锐”（相邻行墨迹数之差的平方和最大）。
/// 0.1° 步长搜索；在缩小到约 800 像素的图上计算，耗时与原图尺寸基本无关。
/// </summary>
public static class SkewEstimator
{
    /// <summary>
    /// 返回文字行相对水平方向的角度（度，图像坐标 y 向下，正值表示行向右下倾斜）。
    /// 墨迹太少或没有明显方向时返回 0。
    /// </summary>
    public static double Estimate(GrayImage image, LabelRegion? paper = null, double maxDegrees = 15)
    {
        int factor = Math.Max(1, Math.Min(image.Width, image.Height) / 800);
        GrayImage small = factor > 1 ? ImageOps.Shrink(image, factor) : image;
        int window = Math.Clamp(Math.Min(small.Width, small.Height) / 12, 15, 151);
        BinaryMask ink = Thresholding.Sauvola(small, window);
        if (paper != null)
        {
            // 只用纸面掩码内（已内缩，不含纸边与背景纹理）的墨迹：背景里轴向排列的纹理/设备边缘会把角度拉回 0°。
            for (int y = 0; y < ink.Height; y++)
            {
                for (int x = 0; x < ink.Width; x++)
                {
                    if (ink[x, y] && !paper.Contains(x * factor + factor / 2, y * factor + factor / 2))
                    {
                        ink[x, y] = false;
                    }
                }
            }
        }

        // 墨迹点坐标（相对中心），抽样上限 60000 点。
        int count = ink.Count();
        if (count < 200)
        {
            return 0;
        }

        int step = Math.Max(1, count / 60000);
        var xs = new float[count / step + 1];
        var ys = new float[xs.Length];
        int n = 0;
        int k = 0;
        double cx = ink.Width / 2.0;
        double cy = ink.Height / 2.0;
        for (int y = 0; y < ink.Height; y++)
        {
            for (int x = 0; x < ink.Width; x++)
            {
                if (ink[x, y] && k++ % step == 0 && n < xs.Length)
                {
                    xs[n] = (float)(x - cx);
                    ys[n] = (float)(y - cy);
                    n++;
                }
            }
        }

        int bins = (int)Math.Ceiling(Math.Sqrt(ink.Width * ink.Width + ink.Height * ink.Height)) + 2;
        double Energy(double deg, int[] hist)
        {
            double a = deg * Math.PI / 180;
            double s = Math.Sin(a);
            double c = Math.Cos(a);
            Array.Clear(hist);
            int off = bins / 2;
            for (int i = 0; i < n; i++)
            {
                int r = (int)Math.Round(ys[i] * c - xs[i] * s) + off;
                if ((uint)r < (uint)bins)
                {
                    hist[r]++;
                }
            }

            // 用相邻行差的平方和（剖面的“尖锐度”）而不是行计数的平方和：后者会被纸面/裁切区域本身的轴向外形拉向 0°。
            double e = 0;
            for (int i = 1; i < bins; i++)
            {
                double d = hist[i] - hist[i - 1];
                e += d * d;
            }

            return e;
        }

        // 0.1° 步长全范围搜索（峰很窄，粗搜容易跳过）；最多 6 万点 × 301 个角度，各角度并行。
        int steps = (int)Math.Round(2 * maxDegrees / 0.1) + 1;
        var energies = new double[steps];
        System.Threading.Tasks.Parallel.For(0, steps, () => new int[bins], (i, _, hist) =>
        {
            energies[i] = Energy(-maxDegrees + 0.1 * i, hist);
            return hist;
        }, _ => { });
        double zeroE = Energy(0, new int[bins]);
        double best = 0;
        double bestE = zeroE;
        for (int i = 0; i < steps; i++)
        {
            if (energies[i] > bestE)
            {
                bestE = energies[i];
                best = -maxDegrees + 0.1 * i;
            }
        }

        // 没有明显更好的方向（无规律的墨迹、纯图形）：不纠偏。
        return bestE > zeroE * 1.02 ? Math.Round(best, 2) : 0;
    }
}
