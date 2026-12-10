using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Quality;

namespace DP.LabelInspection.V2.Glyphs;

/// <summary>
/// 把文字行切成字符块并与字符身份按顺序配对。字符块拥有自己的像素（邻字墨迹被清除），
/// 块数与字符数不一致时不强行切割，返回失败原因（调用方判“比对未完成”）。
/// </summary>
public static class GlyphSegmenter
{
    public static List<string> TextElements(string text)
    {
        var list = new List<string>();
        TextElementEnumerator e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            string s = e.GetTextElement();
            if (!string.IsNullOrWhiteSpace(s))
            {
                list.Add(s);
            }
        }

        return list;
    }

    /// <summary>切出一行的字符块（原图坐标外接框 + 仅含本字墨迹的灰度块，背景填为行背景灰度）。</summary>
    public static List<(ImageRect Rect, GrayImage Patch)> Segment(GrayImage image, ImageRect line)
    {
        return Segment(image, line, out _);
    }

    /// <summary>同上；<paramref name="dotKernel"/> &gt; 1 表示这一行是点阵字，按该尺寸连点后切字。</summary>
    public static List<(ImageRect Rect, GrayImage Patch)> Segment(GrayImage image, ImageRect line, out int dotKernel)
    {
        return Segment(image, line, out dotKernel, out _);
    }

    /// <summary>同上；<paramref name="small"/> 是被当作噪点略过的小墨块（原图坐标），供配对时认领小标点。</summary>
    public static List<(ImageRect Rect, GrayImage Patch)> Segment(GrayImage image, ImageRect line, out int dotKernel, out List<ImageRect> small)
    {
        small = new List<ImageRect>();
        ImageRect r = line.ClampTo(image.Width, image.Height);
        GrayImage crop = image.Crop(r);
        // 点阵字先把同一个字的点连起来再切字。
        BinaryMask ink = DotMatrix.Join(Thresholding.TextLine(crop), out dotKernel);
        List<Blob> blobs = ConnectedComponents.Find(ink, 1, out int[] labels);
        if (blobs.Count == 0)
        {
            return new List<(ImageRect, GrayImage)>();
        }

        List<CharGroup> groups = TextPrintGrader.GroupCharacters(blobs, r.Height);
        double median = ImageOps.Median(TextPrintGrader.MainGroups(groups, blobs).Select(g => (double)g.Area).ToArray());
        int bg = Thresholding.Percentile(Thresholding.Histogram(crop), 0.9);
        var result = new List<(ImageRect, GrayImage)>();
        foreach (CharGroup g in groups.OrderBy(g => g.Bounds.X))
        {
            if (g.Area < median * 0.08)
            {
                small.Add(g.Bounds.Offset(r.X, r.Y));
                continue; // 噪点
            }

            var own = new HashSet<int>(g.Blobs.Select(b => b.Label));
            var patch = new GrayImage(g.Bounds.Width, g.Bounds.Height);
            for (int y = 0; y < g.Bounds.Height; y++)
            {
                for (int x = 0; x < g.Bounds.Width; x++)
                {
                    int cx = g.Bounds.X + x;
                    int cy = g.Bounds.Y + y;
                    int lab = labels[cy * crop.Width + cx];
                    bool foreign = lab != 0 && !own.Contains(lab);
                    patch[x, y] = foreign ? (byte)bg : crop[cx, cy];
                }
            }

            result.Add((g.Bounds.Offset(r.X, r.Y), patch));
        }

        return result;
    }
}
