namespace DP.LabelInspection.V2.Zones;

/// <summary>区域目标类型。</summary>
public enum EZoneKind
{
    /// <summary>由系统自动判别（划了区但未指定类型）。</summary>
    Auto = 0,

    /// <summary>字符（单行或多行）。</summary>
    Text = 1,

    /// <summary>一维条码。</summary>
    Barcode1D = 2,

    /// <summary>QR 二维码。</summary>
    QrCode = 3,

    /// <summary>DataMatrix 二维码。</summary>
    DataMatrix = 4,

    /// <summary>图形/Logo/固定图案，与参考图比对。</summary>
    Graphic = 5,

    /// <summary>空白区，不允许有墨迹。</summary>
    Blank = 6,

    /// <summary>忽略区，不检测，也不参与自动分区与杂墨检查。</summary>
    Ignore = 7,

    /// <summary>颜色检查：区域内的油墨（或整块）颜色与参考色比较，需要彩色图像。可与其他区域重叠。</summary>
    Color = 8,
}
