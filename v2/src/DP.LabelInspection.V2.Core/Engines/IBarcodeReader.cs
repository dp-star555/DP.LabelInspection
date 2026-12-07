using System.Collections.Generic;
using System.Threading;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Engines;

/// <summary>读码引擎。实现必须线程安全（流水线会并行处理多个区域）。</summary>
public interface IBarcodeReader
{
    string Name { get; }

    /// <summary>
    /// 在 image 中解码。kindHint 为 Auto 时尝试所有码制。返回所有解码成功的码（坐标为 image 坐标）。
    /// </summary>
    IReadOnlyList<BarcodeReading> Read(GrayImage image, Zones.EZoneKind kindHint, CancellationToken cancellationToken);

    /// <summary>
    /// 自动分区用的整图快速找码：允许漏掉个别难读的一维码以换取速度——自动分区会对条簇/条纹候选逐个精读补回。
    /// 默认等同于 <see cref="Read"/>（Auto）。
    /// </summary>
    IReadOnlyList<BarcodeReading> ReadOverview(GrayImage image, CancellationToken cancellationToken)
    {
        return Read(image, Zones.EZoneKind.Auto, cancellationToken);
    }
}
