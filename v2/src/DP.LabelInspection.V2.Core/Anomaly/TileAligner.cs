using System;
using System.Collections.Generic;
using System.Linq;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Anomaly;

/// <summary>
/// 大区域分块局部配准（训练与检测共用同一规则）。
/// 容忍打印/拍摄造成的轻微旋转、拉伸：每块在全局位置附近单独搜索。
/// 不做相邻块位移的一致性约束：真实标签常是“预印底版 + 热转印可变内容”，两者之间本来就有几个像素的独立偏移，
/// 相邻块位移不连续是正常的（真实样本验证过，加约束反而在良品上产生大量边缘误报）。
/// </summary>
internal static class TileAligner
{
    /// <summary>按模板尺寸决定块边长；小模型不分块（返回模板长边）。</summary>
    public static int TileSize(int w, int h) => Math.Max(w, h) > 512 ? Math.Clamp(Math.Min(w, h) / 12, 64, 160) : Math.Max(w, h);

    /// <summary>
    /// 返回 (块在模板中的矩形, 块到图像的位移 dx, dy)，按行优先排列；块数 = 列数 × 行数。
    /// </summary>
    public static List<(ImageRect Rect, int Dx, int Dy)> Align(GrayImage image, GrayImage template, int gx, int gy, out int columns)
    {
        int w = template.Width;
        int h = template.Height;
        int tile = TileSize(w, h);
        int local = tile < Math.Max(w, h) ? Math.Max(4, tile / 16) : 0;
        columns = (w + tile - 1) / tile;
        int rows = (h + tile - 1) / tile;
        var rects = new ImageRect[columns * rows];
        var dx = new int[rects.Length];
        var dy = new int[rects.Length];
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                int k = r * columns + c;
                int tx = c * tile;
                int ty = r * tile;
                rects[k] = new ImageRect(tx, ty, Math.Min(tile, w - tx), Math.Min(tile, h - ty));
                dx[k] = gx;
                dy[k] = gy;
                if (local > 0 && rects[k].Width >= 16 && rects[k].Height >= 16)
                {
                    GrayImage tp = template.Crop(rects[k]);
                    if (ImageOps.StdDev(tp.Pixels.Select(b => (double)b).ToArray()) >= 6)
                    {
                        MatchResult lm = TemplateMatcher.Search(image, tp, gx + tx, gy + ty, local);
                        if (lm.Score > 0.5)
                        {
                            dx[k] = lm.X - tx;
                            dy[k] = lm.Y - ty;
                        }
                    }
                }
            }
        }

        var result = new List<(ImageRect, int, int)>(rects.Length);
        for (int k = 0; k < rects.Length; k++)
        {
            result.Add((rects[k], dx[k], dy[k]));
        }

        return result;
    }
}
