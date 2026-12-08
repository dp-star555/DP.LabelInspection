using System;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>
/// 彩色图像（RGB 交织，每像素 3 字节）。只用于颜色检查；其余算法都在灰度上做，灰度由 <see cref="ToGray"/> 得到，
/// 与宿主直接传灰度时的结果一致（ITU-R BT.601 加权）。
/// </summary>
public sealed class ColorImage
{
    public ColorImage(int width, int height, byte[] rgb)
    {
        if (width <= 0 || height <= 0 || width > GrayImage.MaxSide || height > GrayImage.MaxSide)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"图像尺寸无效: {width}x{height}");
        }

        ArgumentNullException.ThrowIfNull(rgb);
        if (rgb.Length != width * height * 3)
        {
            throw new ArgumentException($"像素长度 {rgb.Length} 与尺寸 {width}x{height}x3 不符", nameof(rgb));
        }

        Width = width;
        Height = height;
        Pixels = rgb;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>R,G,B,R,G,B,…</summary>
    public byte[] Pixels { get; }

    public ImageRect Bounds
    {
        get { return new ImageRect(0, 0, Width, Height); }
    }

    public (byte R, byte G, byte B) this[int x, int y]
    {
        get
        {
            int i = (y * Width + x) * 3;
            return (Pixels[i], Pixels[i + 1], Pixels[i + 2]);
        }
    }

    /// <summary>由 BGR/BGRA/RGB/RGBA 交织像素构造。</summary>
    public static ColorImage FromInterleaved(int width, int height, int stride, byte[] data, int channels, bool bgrOrder)
    {
        if (channels != 3 && channels != 4)
        {
            throw new ArgumentOutOfRangeException(nameof(channels), "彩色图像需要 3 或 4 通道");
        }

        var dst = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            int o = y * width * 3;
            for (int x = 0; x < width; x++)
            {
                int i = row + x * channels;
                dst[o++] = bgrOrder ? data[i + 2] : data[i];
                dst[o++] = data[i + 1];
                dst[o++] = bgrOrder ? data[i] : data[i + 2];
            }
        }

        return new ColorImage(width, height, dst);
    }

    public GrayImage ToGray()
    {
        var dst = new byte[Width * Height];
        for (int i = 0, j = 0; i < dst.Length; i++, j += 3)
        {
            dst[i] = (byte)((Pixels[j] * 299 + Pixels[j + 1] * 587 + Pixels[j + 2] * 114 + 500) / 1000);
        }

        return new GrayImage(Width, Height, dst);
    }

    public ColorImage Crop(ImageRect rect)
    {
        ImageRect r = rect.ClampTo(Width, Height);
        var dst = new byte[Math.Max(1, r.Width) * Math.Max(1, r.Height) * 3];
        for (int y = 0; y < r.Height; y++)
        {
            Buffer.BlockCopy(Pixels, ((r.Y + y) * Width + r.X) * 3, dst, y * r.Width * 3, r.Width * 3);
        }

        return new ColorImage(Math.Max(1, r.Width), Math.Max(1, r.Height), dst);
    }

    /// <summary>双线性采样一个通道，越界取边缘。</summary>
    public double Sample(double x, double y, int channel)
    {
        int x0 = (int)Math.Floor(x);
        int y0 = (int)Math.Floor(y);
        double fx = x - x0;
        double fy = y - y0;
        double a = Get(x0, y0, channel);
        double b = Get(x0 + 1, y0, channel);
        double c = Get(x0, y0 + 1, channel);
        double d = Get(x0 + 1, y0 + 1, channel);
        return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;
    }

    private byte Get(int x, int y, int channel)
    {
        x = Math.Clamp(x, 0, Width - 1);
        y = Math.Clamp(y, 0, Height - 1);
        return Pixels[(y * Width + x) * 3 + channel];
    }
}
