using System;
using System.IO;
using System.Linq;

namespace DP.LabelInspection.V2.Engines.PaddleOcr;

/// <summary>
/// 模型文件查找：环境变量 DP_LABEL_REC_MODEL / DP_LABEL_DET_MODEL / DP_LABEL_REC_DICT 优先，
/// 否则在程序目录 models/ 下按常见文件名查找。找不到返回 null（由宿主决定是否提示），不静默替换。
/// </summary>
public static class PaddleOcrModelLocator
{
    public static (string? rec, string? det, string? dict) Locate(string? baseDirectory = null)
    {
        string dir = Path.Combine(baseDirectory ?? AppContext.BaseDirectory, "models");
        string? rec = Env("DP_LABEL_REC_MODEL") ?? First(dir, "rec.onnx", "*rec*.onnx");
        string? det = Env("DP_LABEL_DET_MODEL") ?? First(dir, "det.onnx", "*det*.onnx");
        string? dict = Env("DP_LABEL_REC_DICT") ?? First(dir, "dict.txt", "*keys*.txt", "*dict*.txt");
        return (rec, det, dict);
    }

    private static string? Env(string name)
    {
        string? v = Environment.GetEnvironmentVariable(name);
        return !string.IsNullOrWhiteSpace(v) && File.Exists(v) ? v : null;
    }

    private static string? First(string dir, params string[] patterns)
    {
        if (!Directory.Exists(dir))
        {
            return null;
        }

        foreach (string p in patterns)
        {
            string? f = Directory.EnumerateFiles(dir, p).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (f != null)
            {
                return f;
            }
        }

        return null;
    }
}
