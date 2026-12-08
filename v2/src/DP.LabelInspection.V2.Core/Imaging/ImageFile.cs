using System;
using System.IO;

namespace DP.LabelInspection.V2.Imaging;

/// <summary>
/// 无依赖的 BMP 读写（8 位灰度 / 24 位彩色），供节点在没有图像库的宿主里保存复核图像。
/// 读取只支持本类写出的格式与常见的 8/24/32 位无压缩 BMP。
/// </summary>
public static class ImageFile
{
    public static void SaveBmp(GrayImage image, string path)
    {
        Write(path, image.Width, image.Height, 8, (row, y) =>
        {
            Buffer.BlockCopy(image.Pixels, y * image.Width, row, 0, image.Width);
        });
    }

    public static void SaveBmp(ColorImage image, string path)
    {
        Write(path, image.Width, image.Height, 24, (row, y) =>
        {
            int o = y * image.Width * 3;
            for (int x = 0; x < image.Width; x++)
            {
                row[x * 3] = image.Pixels[o + x * 3 + 2];
                row[x * 3 + 1] = image.Pixels[o + x * 3 + 1];
                row[x * 3 + 2] = image.Pixels[o + x * 3];
            }
        });
    }

    private static void Write(string path, int w, int h, int bits, Action<byte[], int> fillRow)
    {
        int bytesPerPixel = bits / 8;
        int stride = (w * bytesPerPixel + 3) & ~3;
        int palette = bits == 8 ? 256 * 4 : 0;
        int offset = 14 + 40 + palette;
        int size = offset + stride * h;
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((byte)'B');
            bw.Write((byte)'M');
            bw.Write(size);
            bw.Write(0);
            bw.Write(offset);
            bw.Write(40);
            bw.Write(w);
            bw.Write(h);
            bw.Write((short)1);
            bw.Write((short)bits);
            bw.Write(0);
            bw.Write(stride * h);
            bw.Write(2835);
            bw.Write(2835);
            bw.Write(bits == 8 ? 256 : 0);
            bw.Write(0);
            if (bits == 8)
            {
                for (int i = 0; i < 256; i++)
                {
                    bw.Write((byte)i);
                    bw.Write((byte)i);
                    bw.Write((byte)i);
                    bw.Write((byte)0);
                }
            }

            var row = new byte[stride];
            for (int y = h - 1; y >= 0; y--)
            {
                Array.Clear(row);
                fillRow(row, y);
                bw.Write(row);
            }
        }

        File.Move(tmp, path, true);
    }

    /// <summary>读 BMP：返回灰度与（24/32 位时）彩色图。</summary>
    public static (GrayImage Gray, ColorImage? Color) LoadBmp(string path)
    {
        byte[] d = File.ReadAllBytes(path);
        if (d.Length < 54 || d[0] != 'B' || d[1] != 'M')
        {
            throw new InvalidDataException("不是 BMP 文件");
        }

        int offset = BitConverter.ToInt32(d, 10);
        int w = BitConverter.ToInt32(d, 18);
        int hRaw = BitConverter.ToInt32(d, 22);
        int bits = BitConverter.ToInt16(d, 28);
        int compression = BitConverter.ToInt32(d, 30);
        if (compression != 0 || (bits != 8 && bits != 24 && bits != 32))
        {
            throw new InvalidDataException($"不支持的 BMP 格式（{bits} 位，压缩 {compression}）");
        }

        bool bottomUp = hRaw > 0;
        int h = Math.Abs(hRaw);
        int bpp = bits / 8;
        int stride = (w * bpp + 3) & ~3;
        var gray = new byte[w * h];
        byte[]? rgb = bits == 8 ? null : new byte[w * h * 3];
        byte[] pal = new byte[256];
        if (bits == 8)
        {
            int palStart = 14 + BitConverter.ToInt32(d, 14);
            for (int i = 0; i < 256 && palStart + i * 4 + 2 < offset; i++)
            {
                pal[i] = (byte)((d[palStart + i * 4 + 2] * 299 + d[palStart + i * 4 + 1] * 587 + d[palStart + i * 4] * 114 + 500) / 1000);
            }
        }

        for (int y = 0; y < h; y++)
        {
            int src = offset + (bottomUp ? h - 1 - y : y) * stride;
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (bits == 8)
                {
                    gray[i] = pal[d[src + x]];
                    continue;
                }

                int p = src + x * bpp;
                byte b = d[p];
                byte g = d[p + 1];
                byte r = d[p + 2];
                rgb![i * 3] = r;
                rgb[i * 3 + 1] = g;
                rgb[i * 3 + 2] = b;
                gray[i] = (byte)((r * 299 + g * 587 + b * 114 + 500) / 1000);
            }
        }

        return (new GrayImage(w, h, gray), rgb == null ? null : new ColorImage(w, h, rgb));
    }
}
