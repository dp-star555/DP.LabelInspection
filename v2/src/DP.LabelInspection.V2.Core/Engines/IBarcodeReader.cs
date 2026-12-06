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
}
