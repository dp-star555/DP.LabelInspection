namespace DP.LabelInspection.V2.Zones;

public static class EZoneKindExtensions
{
    public static bool IsCode(this EZoneKind kind)
    {
        return kind is EZoneKind.Barcode1D or EZoneKind.QrCode or EZoneKind.DataMatrix;
    }

    public static bool IsMatrixCode(this EZoneKind kind)
    {
        return kind is EZoneKind.QrCode or EZoneKind.DataMatrix;
    }

    /// <summary>该类型能否读出数据（识别）。</summary>
    public static bool CanRecognize(this EZoneKind kind)
    {
        return kind is EZoneKind.Text || kind.IsCode() || kind == EZoneKind.Auto;
    }

    /// <summary>该类型能否做质量评分。</summary>
    public static bool CanGrade(this EZoneKind kind)
    {
        return kind != EZoneKind.Ignore;
    }

    public static string ToDisplay(this EZoneKind kind)
    {
        return kind switch
        {
            EZoneKind.Auto => "自动",
            EZoneKind.Text => "字符",
            EZoneKind.Barcode1D => "一维码",
            EZoneKind.QrCode => "QR码",
            EZoneKind.DataMatrix => "DM码",
            EZoneKind.Graphic => "图形",
            EZoneKind.Blank => "空白",
            EZoneKind.Ignore => "忽略",
            EZoneKind.Color => "颜色",
            _ => kind.ToString(),
        };
    }
}
