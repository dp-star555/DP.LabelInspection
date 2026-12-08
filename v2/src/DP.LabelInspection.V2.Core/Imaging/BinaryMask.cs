using System;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>二值掩码，true 表示前景（墨迹）。</summary>
public sealed class BinaryMask
{
    public BinaryMask(int width, int height)
    {
        Width = width;
        Height = height;
        Data = new bool[width * height];
    }

    public int Width { get; }

    public int Height { get; }

    public bool[] Data { get; }

    public bool this[int x, int y]
    {
        get { return Data[y * Width + x]; }
        set { Data[y * Width + x] = value; }
    }

    public int Count()
    {
        int n = 0;
        foreach (bool b in Data)
        {
            if (b)
            {
                n++;
            }
        }

        return n;
    }

    public int Count(ImageRect rect)
    {
        ImageRect r = rect.ClampTo(Width, Height);
        int n = 0;
        for (int y = r.Y; y < r.Bottom; y++)
        {
            for (int x = r.X; x < r.Right; x++)
            {
                if (Data[y * Width + x])
                {
                    n++;
                }
            }
        }

        return n;
    }

    public BinaryMask Clone()
    {
        var m = new BinaryMask(Width, Height);
        Array.Copy(Data, m.Data, Data.Length);
        return m;
    }

    public void Clear(ImageRect rect)
    {
        ImageRect r = rect.ClampTo(Width, Height);
        for (int y = r.Y; y < r.Bottom; y++)
        {
            Array.Clear(Data, y * Width + r.X, r.Width);
        }
    }

    public BinaryMask Crop(ImageRect rect)
    {
        ImageRect r = rect.ClampTo(Width, Height);
        var m = new BinaryMask(Math.Max(1, r.Width), Math.Max(1, r.Height));
        for (int y = 0; y < r.Height; y++)
        {
            Array.Copy(Data, (r.Y + y) * Width + r.X, m.Data, y * m.Width, r.Width);
        }

        return m;
    }
}
