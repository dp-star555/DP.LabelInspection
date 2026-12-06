using System.Collections.Generic;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Engines;

/// <summary>一个解码成功的码。坐标均为输入图像坐标系。</summary>
public sealed class BarcodeReading
{
    public string Text { get; set; } = "";

    public EBarcodeSymbology Symbology { get; set; }

    /// <summary>定位点。QR 约定顺序：左上、右上、左下寻像图形中心 [, 右下校正图形中心]；一维码为扫描线两端。</summary>
    public List<(double X, double Y)> Points { get; set; } = new();

    /// <summary>纠错等级（QR: L/M/Q/H），读码器不提供时为空。</summary>
    public string? ErrorCorrectionLevel { get; set; }

    /// <summary>码的外接框（由定位点估计并外扩）。</summary>
    public ImageRect Bounds { get; set; }

    /// <summary>返回平移后的副本（区域裁剪坐标 → 原图坐标）。</summary>
    public BarcodeReading Offset(int dx, int dy)
    {
        var copy = new BarcodeReading
        {
            Text = Text,
            Symbology = Symbology,
            ErrorCorrectionLevel = ErrorCorrectionLevel,
            Bounds = Bounds.Offset(dx, dy),
        };
        foreach ((double x, double y) in Points)
        {
            copy.Points.Add((x + dx, y + dy));
        }

        return copy;
    }
}
