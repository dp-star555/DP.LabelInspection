using System;
using System.Collections.Generic;
using DP.LabelInspection.V2.Engines;

namespace DP.LabelInspection.V2.Zoning;

/// <summary>
/// 用已解码的码判断标签是否上下颠倒（转了 180°）。文字行方向只能区分“横/竖”，分不出正反；
/// 而读码器给出的定位点带方向：一维码按起始符→终止符、QR 按左上→右上寻像图形。标签上的码与文字几乎总是同向印刷，
/// 所以与文字行平行的码若多数“从右往左读”，整张标签就是倒的。与码制、版式无关；垂直于文字行的码不参与投票。
/// </summary>
public static class CodeOrientation
{
    /// <summary>返回 true＝倒置（需再转 180°），false＝正向，null＝没有可用的码或票数相同。</summary>
    public static bool? IsUpsideDown(IEnumerable<BarcodeReading> readings)
    {
        int upright = 0;
        int flipped = 0;
        foreach (BarcodeReading r in readings)
        {
            if (r.Points.Count < 2)
            {
                continue;
            }

            (double dx, double dy) = r.Symbology switch
            {
                EBarcodeSymbology.QrCode when r.Points.Count >= 3 => (r.Points[1].X - r.Points[0].X, r.Points[1].Y - r.Points[0].Y),
                _ when r.Symbology.IsLinear() => (r.Points[^1].X - r.Points[0].X, r.Points[^1].Y - r.Points[0].Y),
                _ => (0, 0),
            };
            if (Math.Abs(dx) < 4 || Math.Abs(dx) < 2 * Math.Abs(dy))
            {
                continue;
            }

            if (dx > 0)
            {
                upright++;
            }
            else
            {
                flipped++;
            }
        }

        return upright == flipped ? null : flipped > upright;
    }
}
