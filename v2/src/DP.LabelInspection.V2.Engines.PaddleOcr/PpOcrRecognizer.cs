using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace DP.LabelInspection.V2.Engines.PaddleOcr;

/// <summary>
/// 飞桨 PP-OCR 识别模型（ONNX，v3/v4/v5 rec）。纯 C# 预处理 + CTC 贪心解码，无 Python、无 OpenCV。
/// InferenceSession.Run 线程安全，可被流水线并行调用。
/// 字典：优先使用传入的 txt（每行一个字符），否则读取模型元数据 "character"。
/// </summary>
public sealed class PpOcrRecognizer : ITextRecognizer, IDisposable
{
    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly string[] _tokens;
    private readonly PpOcrRecognizerOptions _options;
    private readonly int _fixedWidth;

    public PpOcrRecognizer(string modelPath, string? dictionaryPath = null, PpOcrRecognizerOptions? options = null)
    {
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("识别模型不存在", modelPath);
        }

        _options = options ?? new PpOcrRecognizerOptions();
        var so = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        if (_options.IntraOpThreads > 0)
        {
            so.IntraOpNumThreads = _options.IntraOpThreads;
        }

        _session = new InferenceSession(modelPath, so);
        try
        {
            _inputName = _session.InputMetadata.Keys.First();
            int[] dims = _session.InputMetadata[_inputName].Dimensions;
            _fixedWidth = dims.Length == 4 && dims[3] > 0 ? dims[3] : 0;
            if (dims.Length == 4 && dims[2] > 0)
            {
                _options.InputHeight = dims[2];
            }

            List<string> chars = LoadCharacters(dictionaryPath);
            int classes = OutputClasses();
            _tokens = BuildTokens(chars, classes, _options.UseSpaceChar);
            ModelPath = modelPath;
        }
        catch
        {
            _session.Dispose();
            throw;
        }
    }

    public string Name
    {
        get { return "PP-OCR(" + Path.GetFileName(ModelPath) + ")"; }
    }

    public string ModelPath { get; }

    public int ClassCount
    {
        get { return _tokens.Length; }
    }

    public TextRecognition Recognize(GrayImage lineImage, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DenseTensor<float> input = Preprocess(lineImage);
        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> outputs = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_inputName, input) });
        Tensor<float> prob = outputs.First().AsTensor<float>();
        return Decode(prob, _tokens);
    }

    internal DenseTensor<float> Preprocess(GrayImage img)
    {
        int h = _options.InputHeight;
        int w = (int)Math.Ceiling(h * (double)img.Width / img.Height);
        int targetW = _fixedWidth > 0 ? _fixedWidth : Math.Clamp(Math.Max(w, _options.MinInputWidth), 16, _options.MaxInputWidth);
        w = Math.Clamp(w, 1, targetW);
        GrayImage resized = img.Resize(w, h);
        var t = new DenseTensor<float>(new[] { 1, 3, h, targetW });
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float v = (resized[x, y] / 255f - 0.5f) / 0.5f;
                t[0, 0, y, x] = v;
                t[0, 1, y, x] = v;
                t[0, 2, y, x] = v;
            }
        }

        // 右侧填充保持 0（归一化空间中的 0，与 PaddleOCR 一致）。
        return t;
    }

    /// <summary>CTC 贪心解码：去掉空白与连续重复；行置信度取字符概率均值（与 PaddleOCR 一致）。</summary>
    internal static TextRecognition Decode(Tensor<float> prob, string[] tokens)
    {
        int steps = prob.Dimensions[1];
        int classes = prob.Dimensions[2];
        var sb = new StringBuilder();
        var confs = new List<double>();
        int prev = -1;
        for (int t = 0; t < steps; t++)
        {
            int best = 0;
            float bestP = float.MinValue;
            for (int c = 0; c < classes; c++)
            {
                float p = prob[0, t, c];
                if (p > bestP)
                {
                    bestP = p;
                    best = c;
                }
            }

            if (best != 0 && best != prev && best < tokens.Length)
            {
                sb.Append(tokens[best]);
                confs.Add(bestP);
            }

            prev = best;
        }

        return new TextRecognition
        {
            Text = sb.ToString(),
            Confidence = confs.Count == 0 ? 0 : confs.Average(),
            CharConfidences = confs,
        };
    }

    internal static string[] BuildTokens(List<string> chars, int classes, bool preferSpace)
    {
        if (classes <= 0)
        {
            // 动态类别数：按配置推断。
            classes = chars.Count + 1 + (preferSpace ? 1 : 0);
        }

        var tokens = new List<string> { "" };
        tokens.AddRange(chars);
        if (classes == chars.Count + 2)
        {
            tokens.Add(" ");
        }
        else if (classes != chars.Count + 1)
        {
            throw new InvalidDataException($"字典字符数 {chars.Count} 与模型输出类别数 {classes} 不匹配（应为字符数+1 或 +2），请确认字典与模型版本一致");
        }

        return tokens.ToArray();
    }

    private List<string> LoadCharacters(string? dictionaryPath)
    {
        if (!string.IsNullOrEmpty(dictionaryPath))
        {
            return File.ReadAllLines(dictionaryPath, Encoding.UTF8).Select(l => l.TrimEnd('\r', '\n')).Where(l => l.Length > 0).ToList();
        }

        if (_session.ModelMetadata.CustomMetadataMap.TryGetValue("character", out string? embedded) && !string.IsNullOrEmpty(embedded))
        {
            return embedded.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        }

        throw new InvalidDataException("未提供字典文件，且模型元数据中没有 character 字段");
    }

    private int OutputClasses()
    {
        int[] dims = _session.OutputMetadata.Values.First().Dimensions;
        return dims.Length == 3 ? dims[2] : -1;
    }

    public void Dispose()
    {
        _session.Dispose();
    }
}
