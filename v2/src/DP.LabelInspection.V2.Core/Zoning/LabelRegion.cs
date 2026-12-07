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
        for (int y = 0; y < mask.Height; y++)
        {
            for (int x = 0; x < mask.Width; x++)
            {
                if (!Contains(x, y))
                {
                    mask.Data[y * mask.Width + x] = false;
                }
            }
        }
    }
}
