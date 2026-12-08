using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Wpf.Workbench.Imaging;

/// <summary>WPF 位图与 GrayImage 互转、缩略图、彩色差异图。</summary>
public static class BitmapIO
{
    public static readonly string[] ImageExtensions = { ".png", ".bmp", ".jpg", ".jpeg", ".tif", ".tiff" };

    public const string ImageFilter = "图像|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff|所有文件|*.*";

    public static BitmapSource Load(string path)
    {
        using FileStream fs = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames[0];
        if (frame.PixelWidth > GrayImage.MaxSide || frame.PixelHeight > GrayImage.MaxSide)
        {
            throw new InvalidDataException($"图像过大: {frame.PixelWidth}x{frame.PixelHeight}");
        }

        frame.Freeze();
        return frame;
    }

    public static GrayImage ToGray(BitmapSource source)
    {
        BitmapSource gray = source.Format == PixelFormats.Gray8 ? source : new FormatConvertedBitmap(source, PixelFormats.Gray8, null, 0);
        int w = gray.PixelWidth;
        int h = gray.PixelHeight;
        var pixels = new byte[w * h];
        gray.CopyPixels(pixels, w, 0);
        return new GrayImage(w, h, pixels);
    }

    public static GrayImage LoadGray(string path)
    {
        return ToGray(Load(path));
    }

    /// <summary>
    /// 彩色图：灰度格式（Gray8/16/32、黑白、灰度调色板）返回 null，其余转成 RGB。
    /// 只有配方里有颜色区时才需要；黑白相机的图不会凭空生成彩色。
    /// </summary>
    public static ColorImage? ToColor(BitmapSource source)
    {
        PixelFormat f = source.Format;
        if (f == PixelFormats.Gray8 || f == PixelFormats.Gray16 || f == PixelFormats.Gray32Float || f == PixelFormats.Gray2 || f == PixelFormats.Gray4 || f == PixelFormats.BlackWhite)
        {
            return null;
        }

        if (source.Palette != null && source.Palette.Colors.All(c => c.R == c.G && c.G == c.B))
        {
            return null;
        }

        BitmapSource rgb = f == PixelFormats.Rgb24 ? source : new FormatConvertedBitmap(source, PixelFormats.Rgb24, null, 0);
        int w = rgb.PixelWidth;
        int h = rgb.PixelHeight;
        int stride = w * 3;
        var pixels = new byte[stride * h];
        rgb.CopyPixels(pixels, stride, 0);
        return new ColorImage(w, h, pixels);
    }

    /// <summary>读一张图：显示用位图 + 灰度 + 彩色（灰度图时为 null）。后台线程可调用。</summary>
    public static (BitmapSource Bitmap, GrayImage Gray, ColorImage? Color) LoadImage(string path)
    {
        BitmapSource b = Load(path);
        return (b, ToGray(b), ToColor(b));
    }

    public static BitmapSource ToBitmap(ColorImage image)
    {
        var bmp = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Rgb24, null, image.Pixels, image.Width * 3);
        bmp.Freeze();
        return bmp;
    }

    public static BitmapSource ToBitmap(GrayImage image)
    {
        var bmp = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Gray8, null, image.Pixels, image.Width);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>长边不超过 maxSide 的缩略图（后台线程可调用）。</summary>
    public static BitmapSource Thumbnail(GrayImage image, int maxSide = 160)
    {
        int f = Math.Max(1, (int)Math.Ceiling(Math.Max(image.Width, image.Height) / (double)maxSide));
        GrayImage small = f > 1 ? ImageOps.Shrink(image, f) : image;
        return ToBitmap(small);
    }

    public static BitmapSource Crop(GrayImage image, ImageRect rect)
    {
        return ToBitmap(image.Crop(rect.ClampTo(image.Width, image.Height)));
    }

    /// <summary>
    /// 参考与实际的差异图：两者都缩放到参考尺寸、按参考阈值二值化。
    /// 两者都有墨 = 深灰，只有参考有（缺墨）= 蓝，只有实际有（多墨）= 红。
    /// </summary>
    public static BitmapSource Difference(GrayImage reference, GrayImage actual)
    {
        GrayImage a = actual.Width == reference.Width && actual.Height == reference.Height ? actual : actual.Resize(reference.Width, reference.Height);
        int t = Thresholding.Otsu(Thresholding.Histogram(reference));
        int w = reference.Width;
        int h = reference.Height;
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                bool r = reference[x, y] <= t;
                bool c = a[x, y] <= t;
                (byte b, byte g, byte rr) = (r, c) switch
                {
                    (true, true) => ((byte)60, (byte)56, (byte)52),
                    (true, false) => ((byte)216, (byte)78, (byte)29),
                    (false, true) => ((byte)40, (byte)40, (byte)198),
                    _ => ((byte)234, (byte)237, (byte)236),
                };
                int o = ((y * w) + x) * 4;
                px[o] = b;
                px[o + 1] = g;
                px[o + 2] = rr;
                px[o + 3] = 255;
            }
        }

        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        bmp.Freeze();
        return bmp;
    }
}
