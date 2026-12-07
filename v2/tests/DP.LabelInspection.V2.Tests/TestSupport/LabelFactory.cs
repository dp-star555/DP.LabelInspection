using System;
using DP.LabelInspection.V2.Imaging;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace DP.LabelInspection.V2.Tests.TestSupport;

/// <summary>合成测试标签。</summary>
internal static class LabelFactory
{
    public static GrayImage Blank(int w = 900, int h = 600, byte bg = 235)
    {
        var img = new GrayImage(w, h);
        Array.Fill(img.Pixels, bg);
        return img;
    }

    /// <summary>画 Code128，返回符号外接框（不含静区）。</summary>
    public static ImageRect DrawCode128(GrayImage img, string text, int x, int y, int module = 2, int height = 90, byte ink = 25)
    {
        BitMatrix m = new MultiFormatWriter().encode(text, BarcodeFormat.CODE_128, 0, 1, new System.Collections.Generic.Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0 });
        int left = int.MaxValue;
        int right = -1;
        for (int c = 0; c < m.Width; c++)
        {
            if (!m[c, 0])
            {
                continue;
            }

            left = Math.Min(left, c);
            right = Math.Max(right, c);
            for (int dy = 0; dy < height; dy++)
            {
                for (int dx = 0; dx < module; dx++)
                {
                    img[x + c * module + dx, y + dy] = ink;
                }
            }
        }

        return ImageRect.FromBounds(x + left * module, y, x + (right + 1) * module, y + height);
    }

    public static ImageRect DrawQr(GrayImage img, string text, int x, int y, int module = 6, byte ink = 25)
    {
        var hints = new System.Collections.Generic.Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0, [EncodeHintType.ERROR_CORRECTION] = ZXing.QrCode.Internal.ErrorCorrectionLevel.M };
        BitMatrix m = new QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, 0, 0, hints);
        for (int r = 0; r < m.Height; r++)
        {
            for (int c = 0; c < m.Width; c++)
            {
                if (!m[c, r])
                {
                    continue;
                }

                for (int dy = 0; dy < module; dy++)
                {
                    for (int dx = 0; dx < module; dx++)
                    {
                        img[x + c * module + dx, y + r * module + dy] = ink;
                    }
                }
            }
        }

        return new ImageRect(x, y, m.Width * module, m.Height * module);
    }

    public static ImageRect DrawDataMatrix(GrayImage img, string text, int x, int y, int module = 6, byte ink = 25)
    {
        BitMatrix m = new ZXing.Datamatrix.DataMatrixWriter().encode(text, BarcodeFormat.DATA_MATRIX, 0, 0, new System.Collections.Generic.Dictionary<EncodeHintType, object> { [EncodeHintType.DATA_MATRIX_SHAPE] = ZXing.Datamatrix.Encoder.SymbolShapeHint.FORCE_SQUARE });
        for (int r = 0; r < m.Height; r++)
        {
            for (int c = 0; c < m.Width; c++)
            {
                if (!m[c, r])
                {
                    continue;
                }

                for (int dy = 0; dy < module; dy++)
                {
                    for (int dx = 0; dx < module; dx++)
                    {
                        img[x + c * module + dx, y + r * module + dy] = ink;
                    }
                }
            }
        }

        return new ImageRect(x, y, m.Width * module, m.Height * module);
    }

    /// <summary>顺时针旋转 90°。</summary>
    public static GrayImage Rotate90(GrayImage src)
    {
        var dst = new GrayImage(src.Height, src.Width);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                dst[src.Height - 1 - y, x] = src[x, y];
            }
        }

        return dst;
    }

    public static void FillRect(GrayImage img, ImageRect r, byte v)
    {
        for (int y = r.Y; y < r.Bottom; y++)
        {
            for (int x = r.X; x < r.Right; x++)
            {
                img[x, y] = v;
            }
        }
    }

    /// <summary>加高斯近似噪声（确定性）。</summary>
    public static void AddNoise(GrayImage img, int amplitude, int seed = 7)
    {
        var rnd = new Random(seed);
        for (int i = 0; i < img.Pixels.Length; i++)
        {
            int n = (rnd.Next(-amplitude, amplitude + 1) + rnd.Next(-amplitude, amplitude + 1)) / 2;
            img.Pixels[i] = (byte)Math.Clamp(img.Pixels[i] + n, 0, 255);
        }
    }

    /// <summary>把墨迹(暗)像素整体提亮到 v（模拟墨淡/低反差）。</summary>
    public static void LightenInk(GrayImage img, ImageRect r, byte v)
    {
        for (int y = r.Y; y < r.Bottom; y++)
        {
            for (int x = r.X; x < r.Right; x++)
            {
                if (img[x, y] < 128)
                {
                    img[x, y] = v;
                }
            }
        }
    }

    /// <summary>标准测试标签：Code128 + 其下人读文字、QR、两行文字。</summary>
    public static (GrayImage img, StandardLayout layout) Standard(string partNo = "AB12345", string lot = "LOT-2024", string qr = "SN-0001", string hri = null!)
    {
        GrayImage img = Blank();
        var layout = new StandardLayout
        {
            Barcode = DrawCode128(img, partNo, 60, 60),
        };
        layout.Hri = BitmapFont.Draw(img, hri ?? partNo, 80, 160, 3);
        layout.Qr = DrawQr(img, qr, 600, 50);
        layout.Line1 = BitmapFont.Draw(img, "PN " + partNo, 60, 300, 4);
        layout.Line2 = BitmapFont.Draw(img, lot, 60, 380, 4);
        return (img, layout);
    }
}
