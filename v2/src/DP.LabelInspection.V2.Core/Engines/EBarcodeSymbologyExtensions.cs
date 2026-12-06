using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Engines;

public static class EBarcodeSymbologyExtensions
{
    public static bool IsLinear(this EBarcodeSymbology s)
    {
        return s is EBarcodeSymbology.Code128
            or EBarcodeSymbology.Code39
            or EBarcodeSymbology.Code93
            or EBarcodeSymbology.Ean13
            or EBarcodeSymbology.Ean8
            or EBarcodeSymbology.UpcA
            or EBarcodeSymbology.UpcE
            or EBarcodeSymbology.Itf
            or EBarcodeSymbology.Codabar;
    }

    /// <summary>码制对应的区域类型（PDF417/Aztec 按二维码处理质量的部分参数）。</summary>
    public static EZoneKind ToZoneKind(this EBarcodeSymbology s)
    {
        if (s.IsLinear())
        {
            return EZoneKind.Barcode1D;
        }

        return s switch
        {
            EBarcodeSymbology.QrCode => EZoneKind.QrCode,
            EBarcodeSymbology.DataMatrix => EZoneKind.DataMatrix,
            EBarcodeSymbology.Pdf417 => EZoneKind.Barcode1D,
            EBarcodeSymbology.Aztec => EZoneKind.DataMatrix,
            _ => EZoneKind.Auto,
        };
    }

    /// <summary>读到的码制是否符合区域类型。</summary>
    public static bool MatchesKind(this EBarcodeSymbology s, EZoneKind kind)
    {
        return kind == EZoneKind.Auto || s.ToZoneKind() == kind;
    }
}
