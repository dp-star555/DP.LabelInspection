using System;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>
/// 8 位灰度图（行连续，无填充）。所有检测算法只消费该类型，
/// 宿主（WPF/相机 SDK）负责把彩色帧转换为灰度。实例不可变约定：算法不修改输入像素。
/// </summary>
public sealed class GrayImage
{
    public const int MaxSide = 20000;

    public GrayImage(int width, int height, byte[] pixels)
    {
        if (width <= 0 || height <= 0 || width > MaxSide || height > MaxSide)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"图像尺寸无效: {width}x{height}");
        }

        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length != width * height)
        {
            throw new ArgumentException($"像素长度 {pixels.Length} 与尺寸 {width}x{height} 不符", nameof(pixels));
        }

        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public GrayImage(int width, int height)
        : this(width, height, new byte[checked(width * height)]) { }

    public int Width { get; }

    public int Height { get; }

    public byte[] Pixels { get; }

    public ImageRect Bounds
    {
        get { return new ImageRect(0, 0, Width, Height); }
    }

    public byte this[int x, int y]
    {
        get { return Pixels[y * Width + x]; }
        set { Pixels[y * Width + x] = value; }
    }

    /// <summary>越界坐标取最近边缘像素。</summary>
    public byte GetClamped(int x, int y)
    {
        x = Math.Clamp(x, 0, Width - 1);
        y = Math.Clamp(y, 0, Height - 1);
        return Pixels[y * Width + x];
    }

    /// <summary>双线性采样，越界取边缘。</summary>
    public double Sample(double x, double y)
    {
        int x0 = (int)Math.Floor(x);
        int y0 = (int)Math.Floor(y);
        double fx = x - x0;
        double fy = y - y0;
        double a = GetClamped(x0, y0);
        double b = GetClamped(x0 + 1, y0);
        double c = GetClamped(x0, y0 + 1);
        double d = GetClamped(x0 + 1, y0 + 1);
        return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;
    }

    public GrayImage Clone()
    {
        return new GrayImage(Width, Height, (byte[])Pixels.Clone());
    }

    /// <summary>裁剪（自动夹到图像范围内）。空交集抛出异常。</summary>
    public GrayImage Crop(ImageRect rect)
    {
        ImageRect r = rect.ClampTo(Width, Height);
        if (r.IsEmpty)
        {
            throw new ArgumentException($"裁剪区域 {rect} 与图像 {Width}x{Height} 无交集", nameof(rect));
        }

        var dst = new byte[r.Width * r.Height];
        for (int y = 0; y < r.Height; y++)
        {
            Buffer.BlockCopy(Pixels, (r.Y + y) * Width + r.X, dst, y * r.Width, r.Width);
        }

        return new GrayImage(r.Width, r.Height, dst);
    }

    /// <summary>由 BGR/BGRA/RGB/RGBA 交织像素构造（按 ITU-R BT.601 加权）。</summary>
    public static GrayImage FromInterleaved(int width, int height, int stride, byte[] data, int channels, bool bgrOrder)
    {
        if (channels != 1 && channels != 3 && channels != 4)
        {
            throw new ArgumentOutOfRangeException(nameof(channels));
        }

        var dst = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                int i = row + x * channels;
                if (channels == 1)
                {
                    dst[y * width + x] = data[i];
                    continue;
                }

                int r = bgrOrder ? data[i + 2] : data[i];
                int g = data[i + 1];
                int b = bgrOrder ? data[i] : data[i + 2];
                dst[y * width + x] = (byte)((r * 299 + g * 587 + b * 114 + 500) / 1000);
            }
        }

        return new GrayImage(width, height, dst);
    }

    /// <summary>双线性缩放到指定尺寸。</summary>
    public GrayImage Resize(int width, int height)
    {
        var dst = new byte[width * height];
        double sx = (double)Width / width;
        double sy = (double)Height / height;
        for (int y = 0; y < height; y++)
        {
            double srcY = (y + 0.5) * sy - 0.5;
            for (int x = 0; x < width; x++)
            {
                double srcX = (x + 0.5) * sx - 0.5;
                dst[y * width + x] = (byte)Math.Clamp((int)Math.Round(Sample(srcX, srcY)), 0, 255);
            }
        }

        return new GrayImage(width, height, dst);
    }
}
