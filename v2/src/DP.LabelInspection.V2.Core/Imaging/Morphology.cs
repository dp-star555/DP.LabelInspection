using System;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>矩形结构元的二值形态学（可分离，前缀和实现，O(N) 与核尺寸无关）。</summary>
public static class Morphology
{
    public static BinaryMask Dilate(BinaryMask src, int kx, int ky)
    {
        return Apply(src, kx, ky, dilate: true);
    }

    public static BinaryMask Erode(BinaryMask src, int kx, int ky)
    {
        return Apply(src, kx, ky, dilate: false);
    }

    public static BinaryMask Close(BinaryMask src, int kx, int ky)
    {
        return Erode(Dilate(src, kx, ky), kx, ky);
    }

    public static BinaryMask Open(BinaryMask src, int kx, int ky)
    {
        return Dilate(Erode(src, kx, ky), kx, ky);
    }

    private static BinaryMask Apply(BinaryMask src, int kx, int ky, bool dilate)
    {
        var tmp = Pass(src, Math.Max(1, kx), horizontal: true, dilate);
        return Pass(tmp, Math.Max(1, ky), horizontal: false, dilate);
    }

    private static BinaryMask Pass(BinaryMask src, int k, bool horizontal, bool dilate)
    {
        int w = src.Width;
        int h = src.Height;
        var dst = new BinaryMask(w, h);
        if (k <= 1)
        {
            Array.Copy(src.Data, dst.Data, src.Data.Length);
            return dst;
        }

        int before = k / 2;
        int after = k - 1 - before;
        int lines = horizontal ? h : w;
        int len = horizontal ? w : h;
        var prefix = new int[len + 1];
        for (int line = 0; line < lines; line++)
        {
            for (int i = 0; i < len; i++)
            {
                int idx = horizontal ? line * w + i : i * w + line;
                prefix[i + 1] = prefix[i] + (src.Data[idx] ? 1 : 0);
            }

            for (int i = 0; i < len; i++)
            {
                int a = Math.Max(0, i - before);
                int b = Math.Min(len, i + after + 1);
                int cnt = prefix[b] - prefix[a];
                bool v = dilate ? cnt > 0 : cnt == b - a;
                int idx = horizontal ? line * w + i : i * w + line;
                dst.Data[idx] = v;
            }
        }

        return dst;
    }
}
