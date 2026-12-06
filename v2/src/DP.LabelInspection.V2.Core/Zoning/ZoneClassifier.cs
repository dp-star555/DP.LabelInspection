using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Zoning;

/// <summary>人工划区但类型为“自动”时，判别区域内容的类型。</summary>
public static class ZoneClassifier
{
    public static (EZoneKind kind, BarcodeReading? reading) Classify(GrayImage image, ImageRect rect, IBarcodeReader? reader, CancellationToken ct)
    {
        GrayImage crop = image.Crop(rect);
        if (reader != null)
        {
            IReadOnlyList<BarcodeReading> readings = reader.Read(crop, EZoneKind.Auto, ct);
            if (readings.Count > 0)
            {
                BarcodeReading r = readings[0];
                EZoneKind k = r.Symbology.ToZoneKind();
                return (k == EZoneKind.Auto ? EZoneKind.DataMatrix : k, r);
            }
        }

        int window = System.Math.Clamp(System.Math.Min(crop.Width, crop.Height) / 2, 15, 151);
        BinaryMask ink = Thresholding.Sauvola(crop, window);
        List<Blob> blobs = ConnectedComponents.Find(ink, 3);
        if (blobs.Sum(b => b.Area) < 0.002 * crop.Width * crop.Height || blobs.Count == 0)
        {
            return (EZoneKind.Blank, null);
        }

        if (BarClusterFinder.Find(blobs).Count > 0)
        {
            return (EZoneKind.Barcode1D, null);
        }

        return (EZoneKind.Text, null);
    }
}
