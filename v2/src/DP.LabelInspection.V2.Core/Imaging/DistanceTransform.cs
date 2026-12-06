using System;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>3-4 倒角距离变换（前景像素到最近背景的距离，单位像素）。</summary>
public static class DistanceTransform
{
    public static float[] Compute(BinaryMask mask)
    {
        int w = mask.Width;
        int h = mask.Height;
        const int inf = int.MaxValue / 4;
        var d = new int[w * h];
        for (int i = 0; i < d.Length; i++)
        {
            d[i] = mask.Data[i] ? inf : 0;
        }

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (d[i] == 0)
                {
                    continue;
                }

                int v = d[i];
                v = Math.Min(v, x > 0 ? d[i - 1] + 3 : 3);
                v = Math.Min(v, y > 0 ? d[i - w] + 3 : 3);
                v = Math.Min(v, x > 0 && y > 0 ? d[i - w - 1] + 4 : 4);
                v = Math.Min(v, x < w - 1 && y > 0 ? d[i - w + 1] + 4 : 4);
                d[i] = v;
            }
        }

        for (int y = h - 1; y >= 0; y--)
        {
            for (int x = w - 1; x >= 0; x--)
            {
                int i = y * w + x;
                if (d[i] == 0)
                {
                    continue;
                }

                int v = d[i];
                v = Math.Min(v, x < w - 1 ? d[i + 1] + 3 : 3);
                v = Math.Min(v, y < h - 1 ? d[i + w] + 3 : 3);
                v = Math.Min(v, x < w - 1 && y < h - 1 ? d[i + w + 1] + 4 : 4);
                v = Math.Min(v, x > 0 && y < h - 1 ? d[i + w - 1] + 4 : 4);
                d[i] = v;
            }
        }

        var result = new float[w * h];
        for (int i = 0; i < d.Length; i++)
        {
            result[i] = d[i] / 3f;
        }

        return result;
    }
}
