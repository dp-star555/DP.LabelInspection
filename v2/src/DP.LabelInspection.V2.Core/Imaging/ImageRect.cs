using System;
using System.Text.Json.Serialization;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>原图像素坐标下的整数矩形（左上角 + 宽高，半开区间）。</summary>
public readonly record struct ImageRect(int X, int Y, int Width, int Height)
{
    [JsonIgnore]
    public int Right
    {
        get { return X + Width; }
    }

    [JsonIgnore]
    public int Bottom
    {
        get { return Y + Height; }
    }

    [JsonIgnore]
    public long Area
    {
        get { return (long)Math.Max(0, Width) * Math.Max(0, Height); }
    }

    [JsonIgnore]
    public bool IsEmpty
    {
        get { return Width <= 0 || Height <= 0; }
    }

    [JsonIgnore]
    public double CenterX
    {
        get { return X + Width / 2.0; }
    }

    [JsonIgnore]
    public double CenterY
    {
        get { return Y + Height / 2.0; }
    }

    public static ImageRect FromBounds(int left, int top, int right, int bottom)
    {
        return new ImageRect(left, top, right - left, bottom - top);
    }

    public ImageRect Intersect(ImageRect other)
    {
        int left = Math.Max(X, other.X);
        int top = Math.Max(Y, other.Y);
        int right = Math.Min(Right, other.Right);
        int bottom = Math.Min(Bottom, other.Bottom);
        if (right <= left || bottom <= top)
        {
            return default;
        }

        return FromBounds(left, top, right, bottom);
    }

    public ImageRect Union(ImageRect other)
    {
        if (IsEmpty)
        {
            return other;
        }

        if (other.IsEmpty)
        {
            return this;
        }

        return FromBounds(
            Math.Min(X, other.X),
            Math.Min(Y, other.Y),
            Math.Max(Right, other.Right),
            Math.Max(Bottom, other.Bottom)
        );
    }

    public ImageRect Inflate(int dx, int dy)
    {
        return new ImageRect(X - dx, Y - dy, Width + 2 * dx, Height + 2 * dy);
    }

    public ImageRect Offset(int dx, int dy)
    {
        return new ImageRect(X + dx, Y + dy, Width, Height);
    }

    public ImageRect ClampTo(int imageWidth, int imageHeight)
    {
        return Intersect(new ImageRect(0, 0, imageWidth, imageHeight));
    }

    public bool Contains(int x, int y)
    {
        return x >= X && x < Right && y >= Y && y < Bottom;
    }

    public bool Contains(ImageRect other)
    {
        return other.X >= X && other.Y >= Y && other.Right <= Right && other.Bottom <= Bottom;
    }

    /// <summary>交并比。</summary>
    public double IoU(ImageRect other)
    {
        long inter = Intersect(other).Area;
        long union = Area + other.Area - inter;
        return union <= 0 ? 0 : (double)inter / union;
    }

    /// <summary>与 other 的交集占自身面积的比例。</summary>
    public double CoveredBy(ImageRect other)
    {
        long area = Area;
        return area <= 0 ? 0 : (double)Intersect(other).Area / area;
    }

    public override string ToString()
    {
        return $"[{X},{Y} {Width}x{Height}]";
    }
}
