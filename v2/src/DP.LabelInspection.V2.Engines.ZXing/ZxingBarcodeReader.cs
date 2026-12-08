using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Zones;
using ZXing;
using ZXing.Common;

namespace DP.LabelInspection.V2.Engines.ZXing;

/// <summary>
/// ZXing.Net 读码适配。每次调用新建读码器（ZXing 读码器非线程安全，创建开销很小）。
/// 先用 HybridBinarizer（局部阈值），失败再用 GlobalHistogramBinarizer，提升低对比/不均匀光照下的读出率；都失败再试反色。
/// </summary>
public sealed class ZxingBarcodeReader : IBarcodeReader
{
    public string Name
    {
        get { return "ZXing.Net"; }
    }

    public IReadOnlyList<BarcodeReading> Read(GrayImage image, EZoneKind kindHint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = new RGBLuminanceSource(image.Pixels, image.Width, image.Height, RGBLuminanceSource.BitmapFormat.Gray8);
        List<BarcodeFormat> formats = Formats(kindHint);
        // 反色（浅码深底）很少见，且 TryInverted 会让整图多码读取耗时翻倍：先按正常极性读，都读不到再试反色。
        Result[]? results = Decode(source, formats, hybrid: true, inverted: false);
        if (results == null || results.Length == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results = Decode(source, formats, hybrid: false, inverted: false);
        }

        if (results == null || results.Length == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results = Decode(source, formats, hybrid: true, inverted: true);
        }

        if ((results == null || results.Length == 0) && (kindHint == EZoneKind.DataMatrix || kindHint == EZoneKind.Auto))
        {
            results = DecodeDataMatrixFallback(image);
        }

        return ToReadings(results, image);
    }

    /// <summary>
    /// 整图快速找码：一维码只做常规扫描（不 TryHarder，约快 10 倍），二维码照常精读，两者并行；
    /// 都没读到时退回完整的 <see cref="Read"/>。漏掉的一维码由自动分区的条簇候选精读补回。
    /// </summary>
    public IReadOnlyList<BarcodeReading> ReadOverview(GrayImage image, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Result[]? linear = null;
        Result[]? matrix = null;
        System.Threading.Tasks.Parallel.Invoke(
            () => linear = Decode(Source(image), LinearFormats(), hybrid: true, inverted: false, tryHarder: false),
            () => matrix = Decode(Source(image), MatrixFormats(), hybrid: true, inverted: false, tryHarder: true));
        Result[] results = (linear ?? Array.Empty<Result>()).Concat(matrix ?? Array.Empty<Result>()).ToArray();
        if (results.Length == 0)
        {
            return Read(image, EZoneKind.Auto, cancellationToken);
        }

        return ToReadings(results, image);
    }

    private static RGBLuminanceSource Source(GrayImage image)
    {
        return new RGBLuminanceSource(image.Pixels, image.Width, image.Height, RGBLuminanceSource.BitmapFormat.Gray8);
    }

    private static IReadOnlyList<BarcodeReading> ToReadings(Result[]? results, GrayImage image)
    {
        if (results == null)
        {
            return Array.Empty<BarcodeReading>();
        }

        var list = new List<BarcodeReading>();
        foreach (Result r in results)
        {
            BarcodeReading reading = Convert(r, image.Width, image.Height);
            // 去重：同一个码可能被两个二值化路径或多码读取重复报告。
            if (list.Any(x => x.Text == reading.Text && x.Bounds.IoU(reading.Bounds) > 0.3))
            {
                continue;
            }

            list.Add(reading);
        }

        return RemoveGhosts(list, image);
    }

    /// <summary>
    /// ZXing 多码读取在子区域递归时偶尔把同一个二维码报在错误位置（“幻影”）。
    /// 同内容的二维码出现多次时，逐个在其外框内重新解码核实，只保留在原位能读出来的（都核实不了则保留第一个）。
    /// </summary>
    private static List<BarcodeReading> RemoveGhosts(List<BarcodeReading> list, GrayImage image)
    {
        var duplicated = list.Where(r => !r.Symbology.IsLinear())
            .GroupBy(r => (r.Text, r.Symbology))
            .Where(g => g.Count() > 1)
            .ToList();
        foreach (var group in duplicated)
        {
            var verified = group.Where(r => VerifyInPlace(r, image)).ToList();
            foreach (BarcodeReading r in group)
            {
                if (verified.Count > 0 ? !verified.Contains(r) : r != group.First())
                {
                    list.Remove(r);
                }
            }
        }

        return list;
    }

    private static bool VerifyInPlace(BarcodeReading reading, GrayImage image)
    {
        int pad = Math.Max(4, Math.Max(reading.Bounds.Width, reading.Bounds.Height) / 8);
        ImageRect area = reading.Bounds.Inflate(pad, pad).ClampTo(image.Width, image.Height);
        if (area.Width < 8 || area.Height < 8)
        {
            return false;
        }

        GrayImage crop = image.Crop(area);
        var reader = new BarcodeReaderGeneric
        {
            Options = new DecodingOptions { TryHarder = true, PossibleFormats = Formats(reading.Symbology.ToZoneKind()) },
        };
        Result? r = reader.Decode(Source(crop));
        return r != null && r.Text == reading.Text;
    }

    private static Result[]? Decode(LuminanceSource source, List<BarcodeFormat> formats, bool hybrid, bool inverted, bool tryHarder = true)
    {
        var reader = hybrid
            ? new BarcodeReaderGeneric()
            : new BarcodeReaderGeneric(null, ls => new GlobalHistogramBinarizer(ls), null);
        // 不用 ZXing.Net 的 AutoRotate：多码读取时它把旋转后读到的二维码定位点换算错位置（实测报出“幻影”码）。
        // 二维码检测本身与方向无关；竖放一维码由 TryHarder 内部旋转处理（定位点换算正确），快速模式漏掉的由条纹候选补读。
        reader.AutoRotate = false;
        reader.Options = new DecodingOptions
        {
            TryHarder = tryHarder,
            TryInverted = inverted,
            PossibleFormats = formats,
            ReturnCodabarStartEnd = false,
        };
        return reader.DecodeMultiple(source);
    }

    /// <summary>
    /// ZXing 的 DataMatrix 检测器对清晰、规则的打印码反而经常失败；此时用 Core 的 L 形边定位裁出纯符号，
    /// 以 PureBarcode 模式再译一次。坐标换回输入图像。
    /// </summary>
    private static Result[]? DecodeDataMatrixFallback(GrayImage image)
    {
        if (!DP.LabelInspection.V2.Quality.DataMatrixGrid.TryLocate(image, image.Bounds, out ImageRect bounds, out double module))
        {
            return null;
        }

        int margin = Math.Max(2, (int)Math.Ceiling(module * 2));
        ImageRect crop = bounds.Inflate(margin, margin).ClampTo(image.Width, image.Height);
        GrayImage sub = image.Crop(crop);
        var reader = new BarcodeReaderGeneric
        {
            Options = new DecodingOptions { PureBarcode = true, PossibleFormats = new List<BarcodeFormat> { BarcodeFormat.DATA_MATRIX } },
        };
        // 纯符号模式只认正向摆放：依次尝试 0/90/180/270°。
        Result? r = null;
        GrayImage turned = sub;
        for (int k = 0; k < 4 && r == null; k++)
        {
            r = reader.Decode(new RGBLuminanceSource(turned.Pixels, turned.Width, turned.Height, RGBLuminanceSource.BitmapFormat.Gray8));
            turned = Rotate90(turned);
        }

        if (r == null)
        {
            return null;
        }

        // 纯符号模式不给可靠定位点：用定位得到的外接框四角代替。
        var pts = new[]
        {
            new ResultPoint(bounds.X, bounds.Y),
            new ResultPoint(bounds.Right, bounds.Y),
            new ResultPoint(bounds.X, bounds.Bottom),
            new ResultPoint(bounds.Right, bounds.Bottom),
        };
        return new[] { new Result(r.Text, r.RawBytes, pts, r.BarcodeFormat) };
    }

    private static GrayImage Rotate90(GrayImage src)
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

    private static List<BarcodeFormat> LinearFormats()
    {
        return new List<BarcodeFormat>
        {
            BarcodeFormat.CODE_128, BarcodeFormat.CODE_39, BarcodeFormat.CODE_93, BarcodeFormat.EAN_13, BarcodeFormat.EAN_8,
            BarcodeFormat.UPC_A, BarcodeFormat.UPC_E, BarcodeFormat.ITF, BarcodeFormat.CODABAR,
        };
    }

    private static List<BarcodeFormat> MatrixFormats()
    {
        return new List<BarcodeFormat> { BarcodeFormat.QR_CODE, BarcodeFormat.DATA_MATRIX, BarcodeFormat.PDF_417, BarcodeFormat.AZTEC };
    }

    private static List<BarcodeFormat> Formats(EZoneKind kind)
    {
        List<BarcodeFormat> linear = LinearFormats();
        return kind switch
        {
            EZoneKind.Barcode1D => linear.Append(BarcodeFormat.PDF_417).ToList(),
            EZoneKind.QrCode => new List<BarcodeFormat> { BarcodeFormat.QR_CODE },
            EZoneKind.DataMatrix => new List<BarcodeFormat> { BarcodeFormat.DATA_MATRIX, BarcodeFormat.AZTEC },
            _ => linear.Concat(MatrixFormats()).ToList(),
        };
    }

    internal static BarcodeReading Convert(Result r, int width, int height)
    {
        var reading = new BarcodeReading { Text = r.Text ?? "", Symbology = Map(r.BarcodeFormat) };
        ResultPoint[] pts = (r.ResultPoints ?? Array.Empty<ResultPoint>()).Where(p => p != null).ToArray();
        if (reading.Symbology == EBarcodeSymbology.QrCode && pts.Length >= 3)
        {
            // ZXing 顺序：左下、左上、右上[、校正] → 统一为 左上、右上、左下[、校正]
            reading.Points.Add((pts[1].X, pts[1].Y));
            reading.Points.Add((pts[2].X, pts[2].Y));
            reading.Points.Add((pts[0].X, pts[0].Y));
            if (pts.Length >= 4)
            {
                reading.Points.Add((pts[3].X, pts[3].Y));
            }
        }
        else
        {
            foreach (ResultPoint p in pts)
            {
                reading.Points.Add((p.X, p.Y));
            }
        }

        if (r.ResultMetadata != null && r.ResultMetadata.TryGetValue(ResultMetadataType.ERROR_CORRECTION_LEVEL, out object? ec))
        {
            reading.ErrorCorrectionLevel = ec?.ToString();
        }

        reading.Bounds = EstimateBounds(reading, width, height);
        return reading;
    }

    private static ImageRect EstimateBounds(BarcodeReading reading, int width, int height)
    {
        if (reading.Points.Count == 0)
        {
            return new ImageRect(0, 0, width, height);
        }

        double minX = reading.Points.Min(p => p.X);
        double maxX = reading.Points.Max(p => p.X);
        double minY = reading.Points.Min(p => p.Y);
        double maxY = reading.Points.Max(p => p.Y);
        if (reading.Symbology == EBarcodeSymbology.QrCode && reading.Points.Count >= 3)
        {
            (double X, double Y) tl = reading.Points[0];
            (double X, double Y) tr = reading.Points[1];
            (double X, double Y) bl = reading.Points[2];
            double brX = tr.X + bl.X - tl.X;
            double brY = tr.Y + bl.Y - tl.Y;
            minX = Math.Min(minX, brX);
            maxX = Math.Max(maxX, brX);
            minY = Math.Min(minY, brY);
            maxY = Math.Max(maxY, brY);
            double d = Math.Sqrt((tr.X - tl.X) * (tr.X - tl.X) + (tr.Y - tl.Y) * (tr.Y - tl.Y));
            int e = (int)Math.Ceiling(d * 0.25) + 1;
            return ImageRect.FromBounds((int)minX - e, (int)minY - e, (int)maxX + e + 1, (int)maxY + e + 1).ClampTo(width, height);
        }

        if (reading.Symbology.IsLinear())
        {
            // 一维码定位点只是一条扫描线：返回细框，由调用方按墨迹扩展到整个条高。
            return ImageRect.FromBounds((int)minX - 1, (int)minY - 2, (int)maxX + 2, (int)maxY + 3).ClampTo(width, height);
        }

        int pad = (int)Math.Max(2, (maxX - minX) * 0.08);
        return ImageRect.FromBounds((int)minX - pad, (int)minY - pad, (int)maxX + pad + 1, (int)maxY + pad + 1).ClampTo(width, height);
    }

    private static EBarcodeSymbology Map(BarcodeFormat f)
    {
        return f switch
        {
            BarcodeFormat.CODE_128 => EBarcodeSymbology.Code128,
            BarcodeFormat.CODE_39 => EBarcodeSymbology.Code39,
            BarcodeFormat.CODE_93 => EBarcodeSymbology.Code93,
            BarcodeFormat.EAN_13 => EBarcodeSymbology.Ean13,
            BarcodeFormat.EAN_8 => EBarcodeSymbology.Ean8,
            BarcodeFormat.UPC_A => EBarcodeSymbology.UpcA,
            BarcodeFormat.UPC_E => EBarcodeSymbology.UpcE,
            BarcodeFormat.ITF => EBarcodeSymbology.Itf,
            BarcodeFormat.CODABAR => EBarcodeSymbology.Codabar,
            BarcodeFormat.QR_CODE => EBarcodeSymbology.QrCode,
            BarcodeFormat.DATA_MATRIX => EBarcodeSymbology.DataMatrix,
            BarcodeFormat.PDF_417 => EBarcodeSymbology.Pdf417,
            BarcodeFormat.AZTEC => EBarcodeSymbology.Aztec,
            _ => EBarcodeSymbology.Unknown,
        };
    }
}
