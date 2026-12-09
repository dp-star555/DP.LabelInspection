using System;
using System.Collections.Generic;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Inspection;

/// <summary>多行文字区按水平投影切行（无需检测模型）。切不出行时返回整个区域。</summary>
public static class TextLineSplitter
{
    public static List<ImageRect> Split(GrayImage image, ImageRect zone, bool multiLine)
    {
        ImageRect r = zone.ClampTo(image.Width, image.Height);
        GrayImage crop = image.Crop(r);
        int t = Thresholding.Otsu(Thresholding.Histogram(crop));
        // 细小墨点（底材麻点、灰尘）不参与切行和定范围，否则行高会被撑到整个区域。
        BinaryMask ink = Specks.Remove(Thresholding.Global(crop, t));
        var rows = new int[crop.Height];
        for (int y = 0; y < crop.Height; y++)
        {
            for (int x = 0; x < crop.Width; x++)
            {
                if (ink[x, y])
                {
                    rows[y]++;
                }
            }
        }

        int minInk = Math.Max(1, crop.Width / 200);
        var bands = new List<(int top, int bottom)>();
        int start = -1;
        for (int y = 0; y <= crop.Height; y++)
        {
            bool on = y < crop.Height && rows[y] >= minInk;
            if (on && start < 0)
            {
                start = y;
            }
            else if (!on && start >= 0)
            {
                bands.Add((start, y));
                start = -1;
            }
        }

        // 合并过近的行带（例如 i 的点、中文上下结构的小间隙）。
        var merged = new List<(int top, int bottom)>();
        foreach (var b in bands)
        {
            if (merged.Count > 0)
            {
                var last = merged[^1];
                int gap = b.top - last.bottom;
                int h = Math.Max(last.bottom - last.top, b.bottom - b.top);
                if (gap <= Math.Max(2, h / 4) || (b.bottom - b.top) < 4 || (last.bottom - last.top) < 4)
                {
                    merged[^1] = (last.top, b.bottom);
                    continue;
                }
            }

            merged.Add(b);
        }

        if (!multiLine && merged.Count > 0)
        {
            merged = new List<(int top, int bottom)> { (merged[0].top, merged[^1].bottom) };
        }

        var result = new List<ImageRect>();
        foreach (var b in merged)
        {
            if (b.bottom - b.top < 4)
            {
                continue;
            }

            int left = crop.Width;
            int right = -1;
            for (int y = b.top; y < b.bottom; y++)
            {
                for (int x = 0; x < crop.Width; x++)
                {
                    if (ink[x, y])
                    {
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                    }
                }
            }

            if (right < left)
            {
                continue;
            }

            int h = b.bottom - b.top;
            int pad = Math.Max(2, h / 6);
            var line = ImageRect.FromBounds(r.X + left - pad, r.Y + b.top - pad, r.X + right + 1 + pad, r.Y + b.bottom + pad);
            result.Add(line.ClampTo(image.Width, image.Height));
        }

        if (result.Count == 0)
        {
            result.Add(r);
        }

        return result;
    }
}
