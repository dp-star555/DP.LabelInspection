using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Wpf.Imaging;

/// <summary>WPF 位图与 GrayImage 互转。</summary>
public static class WpfImageConverter
{
    public static BitmapSource LoadBitmap(string path)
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

    public static BitmapSource ToBitmap(GrayImage image)
    {
        var bmp = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Gray8, null, image.Pixels, image.Width);
        bmp.Freeze();
        return bmp;
    }
}
