using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Tests.TestSupport;

/// <summary>测试用识别器：按 5×7 点阵模板匹配识别 BitmapFont 绘制的文字（替代真实 PP-OCR 模型）。</summary>
internal sealed class FontRecognizer : ITextRecognizer
{
    public string Name
    {
        get { return "font-test"; }
    }

    public int Calls;

    public TextRecognition Recognize(GrayImage line, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Calls);
        int t = Thresholding.Otsu(Thresholding.Histogram(line));
        BinaryMask ink = Thresholding.Global(line, t);
        var cols = new bool[line.Width];
        int top = line.Height;
        int bottom = -1;
        for (int x = 0; x < line.Width; x++)
        {
            for (int y = 0; y < line.Height; y++)
            {
                if (ink[x, y])
                {
                    cols[x] = true;
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        var result = new TextRecognition();
        if (bottom < 0)
        {
            return result;
        }

        double scale = (bottom - top + 1) / 7.0;
        var segments = new List<(int s, int e)>();
        int start = -1;
        int lastEnd = -1;
        for (int x = 0; x <= line.Width; x++)
        {
            bool on = x < line.Width && cols[x];
            if (on && start < 0)
            {
                start = x;
            }
            else if (!on && start >= 0)
            {
                segments.Add((start, x));
                start = -1;
            }
        }

        foreach ((int s, int e) in segments)
        {
            if (lastEnd >= 0 && s - lastEnd > 2.5 * scale)
            {
                result.Text += " ";
            }

            lastEnd = e;
            // 字符宽度固定 5 点：窄字符（如 1）按右对齐中心采样。
            int width = (int)Math.Round(5 * scale);
            int x0 = (e - s) >= width - scale ? s : s - (width - (e - s)) / 2;
            char best = '?';
            double bestScore = -1;
            foreach (var kv in BitmapFont.Glyphs)
            {
                int ok = 0;
                for (int r = 0; r < 7; r++)
                {
                    for (int c = 0; c < 5; c++)
                    {
                        int px = (int)(x0 + (c + 0.5) * scale);
                        int py = (int)(top + (r + 0.5) * scale);
                        bool dark = px >= 0 && px < line.Width && ink[px, py];
                        if (dark == (kv.Value[r][c] == '#'))
                        {
                            ok++;
                        }
                    }
                }

                double score = ok / 35.0;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = kv.Key;
                }
            }

            result.Text += best;
            result.CharConfidences.Add(bestScore);
        }

        result.Confidence = result.CharConfidences.Count == 0 ? 0 : result.CharConfidences.Average();
        return result;
    }
}
