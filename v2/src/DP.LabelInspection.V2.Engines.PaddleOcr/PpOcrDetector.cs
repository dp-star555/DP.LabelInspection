using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace DP.LabelInspection.V2.Engines.PaddleOcr;

/// <summary>
/// 飞桨 PP-OCR 文字检测模型（DB，ONNX）。输出水平外接框（标签文字通常水平；旋转文字请先做整图纠偏）。
/// 参数与 PaddleOCR 默认一致：limit_side_len=960、thresh=0.3、box_thresh=0.6、unclip_ratio=1.5。
/// </summary>
public sealed class PpOcrDetector : ITextDetector, IDisposable
{
    private readonly InferenceSession _session;
    private readonly string _inputName;

    public PpOcrDetector(string modelPath)
    {
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("检测模型不存在", modelPath);
        }

        _session = new InferenceSession(modelPath, new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL });
        _inputName = _session.InputMetadata.Keys.First();
        ModelPath = modelPath;
    }

    public string ModelPath { get; }

    public int LimitSideLength { get; set; } = 960;

    public float Threshold { get; set; } = 0.3f;

    public float BoxThreshold { get; set; } = 0.6f;

    public double UnclipRatio { get; set; } = 1.5;

    public int MinSize { get; set; } = 3;

    public string Name
    {
        get { return "PP-OCR-det(" + Path.GetFileName(ModelPath) + ")"; }
    }

    public IReadOnlyList<DetectedText> Detect(GrayImage image, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        double scale = Math.Min(1.0, (double)LimitSideLength / Math.Max(image.Width, image.Height));
        int w = Math.Max(32, (int)Math.Round(image.Width * scale / 32) * 32);
        int h = Math.Max(32, (int)Math.Round(image.Height * scale / 32) * 32);
        GrayImage resized = image.Resize(w, h);
        float[] mean = { 0.485f, 0.456f, 0.406f };
        float[] std = { 0.229f, 0.224f, 0.225f };
        var input = new DenseTensor<float>(new[] { 1, 3, h, w });
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float v = resized[x, y] / 255f;
                for (int c = 0; c < 3; c++)
                {
                    input[0, c, y, x] = (v - mean[c]) / std[c];
                }
            }
        }

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> outputs = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_inputName, input) });
        Tensor<float> map = outputs.First().AsTensor<float>();
        int mh = map.Dimensions[2];
        int mw = map.Dimensions[3];
        var mask = new BinaryMask(mw, mh);
        var probs = new float[mw * mh];
        for (int y = 0; y < mh; y++)
        {
            for (int x = 0; x < mw; x++)
            {
                float p = map[0, 0, y, x];
                probs[y * mw + x] = p;
                mask[x, y] = p > Threshold;
            }
        }

        List<Blob> blobs = ConnectedComponents.Find(mask, 4, out int[] labels);
        var result = new List<DetectedText>();
        double sx = (double)image.Width / mw;
        double sy = (double)image.Height / mh;
        foreach (Blob b in blobs)
        {
            if (Math.Min(b.Bounds.Width, b.Bounds.Height) < MinSize)
            {
                continue;
            }

            double sum = 0;
            for (int y = b.Bounds.Y; y < b.Bounds.Bottom; y++)
            {
                for (int x = b.Bounds.X; x < b.Bounds.Right; x++)
                {
                    if (labels[y * mw + x] == b.Label)
                    {
                        sum += probs[y * mw + x];
                    }
                }
            }

            double score = sum / b.Area;
            if (score < BoxThreshold)
            {
                continue;
            }

            // DB unclip：按 面积×比例/周长 外扩。
            double d = b.Bounds.Area * UnclipRatio / (2.0 * (b.Bounds.Width + b.Bounds.Height));
            ImageRect r = ImageRect.FromBounds(
                (int)Math.Floor((b.Bounds.X - d) * sx),
                (int)Math.Floor((b.Bounds.Y - d) * sy),
                (int)Math.Ceiling((b.Bounds.Right + d) * sx),
                (int)Math.Ceiling((b.Bounds.Bottom + d) * sy)
            ).ClampTo(image.Width, image.Height);
            if (!r.IsEmpty)
            {
                result.Add(new DetectedText(r, score));
            }
        }

        return result.OrderBy(t => t.Rect.Y).ThenBy(t => t.Rect.X).ToList();
    }

    public void Dispose()
    {
        _session.Dispose();
    }
}
