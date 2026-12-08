using System;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Zoning;

/// <summary>标签纸面：外接矩形 + 降采样的纸面掩码（已填充内部内容、向内收缩避开纸边）。</summary>
public sealed class LabelRegion
{
    private readonly BinaryMask _blocks;
    private readonly int _scale;

    internal LabelRegion(ImageRect bounds, BinaryMask blocks, int scale)
    {
        Bounds = bounds;
        _blocks = blocks;
        _scale = scale;
    }

    public ImageRect Bounds { get; }

    /// <summary>
    /// 图像做了几何变换（旋正/纠偏）后，复用已找到的纸面而不是重新定位：
    /// <paramref name="toSource"/> 把新图（<paramref name="width"/>×<paramref name="height"/>）坐标换回本区域所在图的坐标，
    /// <paramref name="bounds"/> 为新图中的外接框。按块中心重新栅格化，之后的查询与原生区域一样快。
    /// </summary>
    public LabelRegion Transformed(int width, int height, ImageRect bounds, Func<int, int, (int X, int Y)> toSource)
    {
        int bw = Math.Max(1, (width + _scale - 1) / _scale);
        int bh = Math.Max(1, (height + _scale - 1) / _scale);
        var blocks = new BinaryMask(bw, bh);
        for (int by = 0; by < bh; by++)
        {
            for (int bx = 0; bx < bw; bx++)
            {
                (int sx, int sy) = toSource(bx * _scale + _scale / 2, by * _scale + _scale / 2);
                blocks.Data[by * bw + bx] = Contains(sx, sy);
            }
        }

        return new LabelRegion(bounds, blocks, _scale);
    }

    public bool Contains(int x, int y)
    {
        int bx = x / _scale;
        int by = y / _scale;
        return bx >= 0 && by >= 0 && bx < _blocks.Width && by < _blocks.Height && _blocks[bx, by];
    }

    /// <summary>矩形有多大比例落在纸面内（按 4×4 采样估计）。</summary>
    public double Coverage(ImageRect r)
    {
        int inside = 0;
        for (int i = 0; i < 4; i++)
        {
            for (int j = 0; j < 4; j++)
            {
                if (Contains(r.X + (2 * i + 1) * r.Width / 8, r.Y + (2 * j + 1) * r.Height / 8))
                {
                    inside++;
                }
            }
        }

        return inside / 16.0;
    }

    public void ClearOutside(BinaryMask mask)
    {
        int w = mask.Width;
        System.Threading.Tasks.Parallel.For(0, mask.Height, y =>
        {
            int by = y / _scale;
            int row = y * w;
            if (by >= _blocks.Height)
            {
                Array.Clear(mask.Data, row, w);
                return;
            }

            for (int x = 0; x < w; x++)
            {
                int bx = x / _scale;
                if (bx >= _blocks.Width || !_blocks[bx, by])
                {
                    mask.Data[row + x] = false;
                }
            }
        });
    }
}
