using System;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Zoning;

/// <summary>
/// 一维码结构校验：条码的每一列（条垂直时）要么几乎全黑（条）要么几乎全白（空），
/// 文字行的列则大量处于“部分有墨”的中间状态。用于剔除读码器在文字行上的误读（例如 UPC-E 在数字行上的偶然命中）。
/// </summary>
public static class BarStructure
{
    public static bool LooksLinear(GrayImage image, ImageRect rect)
    {
        ImageRect r = rect.ClampTo(image.Width, image.Height);
        if (r.Width < 8 || r.Height < 8)
        {
            return false;
        }

        GrayImage crop = image.Crop(r);
        int[] hist = Thresholding.Histogram(crop);
        int t = Thresholding.Otsu(hist);
        return Check(crop, t, vertical: true) || Check(crop, t, vertical: false);
    }

    private static bool Check(GrayImage crop, int t, bool vertical)
    {
        int lines = vertical ? crop.Width : crop.Height;
        int len = vertical ? crop.Height : crop.Width;
        int active = 0;
        int partial = 0;
        double fillSum = 0;
        for (int i = 0; i < lines; i++)
        {
            int ink = 0;
            for (int j = 0; j < len; j++)
            {
                byte v = vertical ? crop[i, j] : crop[j, i];
                if (v <= t)
                {
                    ink++;
                }
            }

            double f = (double)ink / len;
            if (f > 0.15)
            {
                active++;
                fillSum += f;
                if (f < 0.6)
                {
                    partial++;
                }
            }
        }

        if (active < 6)
        {
            return false;
        }

        return (double)partial / active <= 0.3 && fillSum / active >= 0.7;
    }
}
