using System.Threading;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Engines;

/// <summary>单行文字识别（例如飞桨 PP-OCR rec）。实现必须线程安全。</summary>
public interface ITextRecognizer
{
    string Name { get; }

    TextRecognition Recognize(GrayImage lineImage, CancellationToken cancellationToken);
}
