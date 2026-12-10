using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.LabelInspection.V2.Anomaly;
using DP.LabelInspection.V2.Content;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Glyphs;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Zones;
using DP.LabelInspection.V2.Zoning;

namespace DP.LabelInspection.V2.Inspection;

/// <summary>
/// 单区域处理：类型判别 → 识别 → 内容约束 → 质量评分 → 区域判定。
/// 识别与质量独立：读不出的码仍会给出 F 级质量；识别正确不代表质量合格。
/// </summary>
internal sealed class ZoneProcessor
{
    private readonly InspectionEngines _engines;
    private readonly InspectionPolicy _policy;
    private readonly GradingProfile _grading;

    public ZoneProcessor(InspectionEngines engines, InspectionPolicy policy, GradingProfile? grading = null)
    {
        _engines = engines;
        _policy = policy;
        _grading = grading ?? GradingProfile.Default;
    }

    /// <summary>彩色图（颜色区用，可空）。</summary>
    public ColorImage? Color { get; init; }

    /// <summary>纸面白（颜色区白平衡用，可空）。</summary>
    public (double R, double G, double B)? PaperWhite { get; init; }

    public ZoneResult Process(GrayImage image, Zone zone, BarcodeReading? cached, CancellationToken ct, IReadOnlyList<ImageRect>? neighbors = null)
    {
        var result = new ZoneResult
        {
            ZoneId = zone.Id,
            Name = zone.DisplayName,
            Kind = zone.Kind,
            Origin = zone.Origin,
            Tasks = zone.Tasks,
            Rect = zone.Rect,
        };
        ImageRect rect = zone.Rect.ClampTo(image.Width, image.Height);
        if (rect.Width < 4 || rect.Height < 4)
        {
            result.Add(new Finding("zone_out_of_image", EVerdict.Error, $"区域 {zone.Rect} 超出图像或过小", zone.Rect));
            result.ComputeVerdict();
            return result;
        }

        if (rect != zone.Rect)
        {
            result.Add(new Finding("zone_clipped", EVerdict.Review, "区域部分超出图像（定位偏移过大？），已截断", zone.Rect));
            result.Rect = rect;
        }

        EZoneKind kind = zone.Kind;
        if (kind == EZoneKind.Auto)
        {
            (kind, BarcodeReading? r) = ZoneClassifier.Classify(image, rect, _engines.BarcodeReader, ct);
            cached ??= r?.Offset(rect.X, rect.Y);
            result.Kind = kind;
        }

        EZoneTasks tasks = zone.Tasks;
        if (!kind.CanRecognize())
        {
            tasks &= ~EZoneTasks.Recognize;
        }

        if (kind is EZoneKind.Blank)
        {
            tasks |= EZoneTasks.Grade;
        }

        result.Tasks = tasks;
        ct.ThrowIfCancellationRequested();
        switch (kind)
        {
            case EZoneKind.Text:
                ProcessText(image, zone, rect, tasks, result, ct);
                break;
            case EZoneKind.Barcode1D:
            case EZoneKind.QrCode:
            case EZoneKind.DataMatrix:
                ProcessCode(image, zone, kind, rect, tasks, cached, result, neighbors ?? Array.Empty<ImageRect>(), ct);
                break;
            case EZoneKind.Blank:
                result.Quality = new BlankAreaGrader(_grading).Grade(image, rect, zone.Options.MaxSpotArea, result.Findings);
                break;
            case EZoneKind.Color:
                result.Quality = new ColorChecker(_grading).Grade(Color, rect, zone.Options.Color, PaperWhite, result.Findings);
                result.ComputeVerdict();
                return result;
            case EZoneKind.Graphic:
                if ((tasks & EZoneTasks.Grade) != 0)
                {
                    result.Quality = new GraphicGrader(_grading).Grade(image, rect, zone.Options.ReferenceImage, zone.Options.ReferenceSearchRadius, zone.Options.MaxDefectArea, result.Findings);
                }

                break;
        }

        if (zone.Options.AnomalyModel != null && (tasks & EZoneTasks.Grade) != 0)
        {
            ct.ThrowIfCancellationRequested();
            QualityMetric anomaly = new AnomalyDetector(_grading).Detect(image, rect, zone.Options.AnomalyModel, result.Findings);
            result.Quality ??= new QualityResult { Method = "良品统计异常检测" };
            result.Quality.AddAndRecompute(anomaly);
        }

        ApplyGradeRequirement(zone, result);
        result.ComputeVerdict();
        return result;
    }

    private void ProcessText(GrayImage image, Zone zone, ImageRect rect, EZoneTasks tasks, ZoneResult result, CancellationToken ct)
    {
        List<ImageRect> lines = TextLineSplitter.Split(image, rect, zone.Options.MultiLine);
        List<double>? charConf = null;
        if ((tasks & EZoneTasks.Recognize) != 0)
        {
            if (_engines.TextRecognizer == null)
            {
                result.Add(new Finding("ocr_unavailable", EVerdict.Error, "未加载字符识别模型，无法识别", rect));
            }
            else
            {
                var rec = new Recognition { Engine = _engines.TextRecognizer.Name };
                charConf = new List<double>();
                foreach (ImageRect line in lines)
                {
                    ct.ThrowIfCancellationRequested();
                    TextRecognition tr = _engines.TextRecognizer.Recognize(image.Crop(line), ct);
                    rec.Lines.Add(new TextLineReading { Text = tr.Text, Confidence = tr.Confidence, Rect = line, CharConfidences = tr.CharConfidences });
                    charConf.AddRange(tr.CharConfidences);
                }

                rec.Text = string.Join("\n", rec.Lines.Select(l => l.Text));
                rec.Confidence = rec.Lines.Count == 0 ? 0 : rec.Lines.Min(l => l.Confidence);
                rec.Reliable = rec.Text.Trim().Length > 0 && rec.Confidence >= zone.Options.MinConfidence;
                result.Recognition = rec;
                if (rec.Text.Trim().Length == 0)
                {
                    result.Add(new Finding("text_unreadable", EVerdict.Fail, "未识别出字符", rect));
                }
                else
                {
                    if (!rec.Reliable)
                    {
                        result.Add(new Finding("text_low_confidence", _policy.LowConfidence, $"识别置信度 {rec.Confidence:F2} 低于 {zone.Options.MinConfidence:F2}", rect));
                    }

                    ContentVerifier.Verify(zone, rec, result);
                    if (_policy.MeasureRecognitionMargin && rec.Reliable)
                    {
                        ProbeTextMargin(image, zone, rect, lines, rec, result, ct);
                    }
                }
            }
        }

        if ((tasks & EZoneTasks.Grade) != 0)
        {
            ct.ThrowIfCancellationRequested();
            string? known = result.Recognition is { Reliable: true } rec2 ? rec2.Text : zone.Content.Expected;
            result.Quality = new TextPrintGrader(_grading) { KnownText = known }.Grade(image, lines, charConf, result.Findings, result.Characters);
            AnalyzeCharacters(image, zone, rect, lines, charConf, result);
        }
    }

    /// <summary>
    /// 逐字分析：确定字符身份后做块-字配对（粘连/断笔/漏印/多印），有字库时逐字比对，最后给每个字定等级。
    /// 身份优先用可靠的识别结果，否则用固定期望值；两者都没有时只输出逐字测量值。
    /// </summary>
    private void AnalyzeCharacters(GrayImage image, Zone zone, ImageRect rect, List<ImageRect> lines, List<double>? charConf, ZoneResult result)
    {
        var analyzer = new CharacterAnalyzer(_grading);
        bool useLibrary = !string.IsNullOrWhiteSpace(zone.Options.GlyphLibraryId);
        GlyphLibrary? library = null;
        if (useLibrary)
        {
            library = _engines.GlyphLibraries?.Get(zone.Options.GlyphLibraryId!, zone.Options.GlyphLibraryRevision);
            if (library == null)
            {
                result.Add(new Finding("glyph_library_missing", EVerdict.Error, $"字库 {zone.Options.GlyphLibraryId} r{zone.Options.GlyphLibraryRevision} 不存在或未加载", rect));
            }
        }

        List<string>? texts = null;
        bool fromExpected = false;
        if (result.Recognition != null && result.Recognition.Reliable && result.Recognition.Lines.Count == lines.Count)
        {
            texts = result.Recognition.Lines.Select(l => l.Text).ToList();
        }
        else if (!string.IsNullOrEmpty(zone.Content.Expected))
        {
            texts = zone.Content.Expected.Replace("\r", "").Split('\n').ToList();
            fromExpected = true;
        }

        if (texts == null)
        {
            if (library != null)
            {
                result.Add(new Finding("glyph_identity_unknown", EVerdict.Review, "无可靠识别结果也无固定期望值，无法确定字符身份，跳过单字比对", rect));
            }

            result.Quality!.Metrics.Add(new QualityMetric("char_structure", "粘连/断笔/漏印", 0, 0, "处", applicable: false) { Note = "没有字符身份（识别结果或固定期望值），未检查" });
            analyzer.Grade(result.Characters);
            AnalyzeDimensions(image, result, identityKnown: false, hasLibrary: false);
            return;
        }

        if (texts.Count != lines.Count)
        {
            string msg = $"期望文字 {texts.Count} 行，检测到 {lines.Count} 行";
            result.Add(new Finding(library != null ? "glyph_segmentation_mismatch" : "text_line_mismatch", library != null ? EVerdict.Fail : EVerdict.Review, msg + "，逐字检查未完成", rect));
            result.Quality!.Metrics.Add(new QualityMetric("char_structure", "粘连/断笔/漏印", 0, 0, "处", applicable: false) { Note = msg });
            analyzer.Grade(result.Characters);
            AnalyzeDimensions(image, result, identityKnown: false, hasLibrary: false);
            return;
        }

        List<LineLayout> layout = CharacterAligner.Build(image, lines, texts, library);
        int total = texts.Sum(t => GlyphSegmenter.TextElements(t).Count);
        IReadOnlyList<double>? conf = charConf != null && charConf.Count == total && !fromExpected ? charConf : null;
        EVerdict structure = fromExpected ? _policy.CharacterStructure : _policy.CharacterStructureFromOcr;
        EVerdict extra = fromExpected ? EVerdict.Review : (EVerdict)Math.Min((int)EVerdict.Review, (int)_policy.CharacterStructureFromOcr);
        int defects = analyzer.ApplyLayout(layout, result.Characters, conf, structure, result.Findings, extra);
        // 按识别结果配对时只作参考（识别可能读错、成像差也会让笔画断开），不拉低区域等级。
        result.Quality!.AddAndRecompute(new QualityMetric("char_structure", "粘连/断笔/漏印", defects, defects == 0 ? 4 : 0, "处")
        {
            Informational = !fromExpected,
            Note = fromExpected ? "按固定期望值配对" : "按识别结果配对，仅供参考",
        });

        if (library != null)
        {
            var map = result.Characters.ToLookup(c => c.Rect);
            QualityMetric metric = new GlyphComparer(_grading).Compare(layout, library, result.Findings, r => map[r].FirstOrDefault());
            result.Quality!.AddAndRecompute(metric);

            // 第二识别方法：字库模板逐字分类。识别引擎给出身份时用来交叉验证；开启识别余量时也算每个字的易混余量。
            if ((!fromExpected || _policy.MeasureRecognitionMargin) && result.Recognition != null)
            {
                var disagreements = GlyphComparer.CrossCheck(layout, library, r => map[r].FirstOrDefault());
                string source = fromExpected ? "期望值" : "识别结果";
                result.Recognition.CrossCheck = disagreements.Count == 0
                    ? $"字库模板逐字分类与{source}一致"
                    : $"字库模板与{source}不一致：" + string.Join("，", disagreements.Select(d => $"第 {d.Position} 字 {d.Assigned}→{d.Template}"));
                if (!fromExpected)
                {
                    foreach (var d in disagreements)
                    {
                        result.Add(new Finding("recognition_disagreement", _policy.RecognitionDisagreement, $"第 {d.Position} 字识别为“{d.Assigned}”，字库模板更像“{d.Template}”：两种识别方法结论不同，请人工确认", d.Rect));
                    }
                }
            }
        }

        analyzer.Grade(result.Characters);
        AnalyzeDimensions(image, result, identityKnown: true, hasLibrary: library != null);
    }

    /// <summary>多维度分析（只做分析、不改区域等级）：逐字九个维度 + 区域汇总。</summary>
    private void AnalyzeDimensions(GrayImage image, ZoneResult result, bool identityKnown, bool hasLibrary)
    {
        if (result.Quality == null || result.Characters.Count == 0)
        {
            return;
        }

        result.Quality.Dimensions = new CharacterDimensions(_grading).Analyze(image, result.Characters, identityKnown, hasLibrary);
    }

    private void ProcessCode(GrayImage image, Zone zone, EZoneKind kind, ImageRect rect, EZoneTasks tasks, BarcodeReading? cached, ZoneResult result, IReadOnlyList<ImageRect> neighbors, CancellationToken ct)
    {
        List<BarcodeReading> readings;
        if (cached != null)
        {
            readings = new List<BarcodeReading> { cached };
        }
        else if (_engines.BarcodeReader == null)
        {
            result.Add(new Finding("barcode_reader_unavailable", EVerdict.Error, "未配置读码引擎", rect));
            return;
        }
        else
        {
            // 外扩一圈再读：用户划区常贴着码边，读码器需要静区。
            ImageRect readRect = rect.Inflate(Math.Max(8, rect.Width / 10), Math.Max(8, rect.Height / 10)).ClampTo(image.Width, image.Height);
            GrayImage crop = image.Crop(readRect);
            IReadOnlyList<BarcodeReading> raw = _engines.BarcodeReader.Read(crop, kind, ct);
            if (raw.Count == 0)
            {
                // 强噪声（高增益/暗光）会让读码器的二值化把条/模块打碎：轻度、中度平滑后各再试一次。只在读不出时才做，不影响正常耗时。
                foreach (double sigma in new[] { 1.0, 1.8 })
                {
                    raw = _engines.BarcodeReader.Read(ImageOps.GaussianBlur(crop, sigma), kind, ct);
                    if (raw.Count > 0)
                    {
                        break;
                    }
                }

                // 光照不均（梯度、暗角、局部阴影）会让读码器的全局阈值失效：拉平照明后再试一次。印刷没问题却读不出时最常见的成像原因之一。
                if (raw.Count == 0)
                {
                    raw = _engines.BarcodeReader.Read(ImageOps.FlattenIllumination(crop, Math.Max(31, Math.Min(crop.Width, crop.Height) / 6) | 1, 230), kind, ct);
                }
            }

            readings = raw
                .Select(r => r.Offset(readRect.X, readRect.Y))
                .Where(r => r.Bounds.CoveredBy(rect) > 0.3 || rect.Contains((int)r.Bounds.CenterX, (int)r.Bounds.CenterY))
                .ToList();
        }

        EBarcodeSymbology wanted = zone.Options.Symbology;
        List<BarcodeReading> matching = readings
            .Where(r => wanted != EBarcodeSymbology.Unknown ? r.Symbology == wanted : r.Symbology.MatchesKind(kind))
            .ToList();
        bool decoded = matching.Count > 0;
        if (readings.Count > 0 && matching.Count == 0)
        {
            result.Add(new Finding("code_symbology", EVerdict.Fail, $"码制不符：读到 {string.Join(",", readings.Select(r => r.Symbology))}，期望 {(wanted != EBarcodeSymbology.Unknown ? wanted.ToString() : kind.ToDisplay())}", rect));
        }
        else if (matching.Count == 0)
        {
            result.Add(new Finding("code_unreadable", EVerdict.Fail, "码无法译码", rect));
            if (kind == EZoneKind.Barcode1D && Zoning.StripeRegionFinder.EstimateElementWidth(image, rect) is double element && element < 3.5)
            {
                // 平均条空宽 < 3.5px 时窄条通常 < 2px，已接近成像极限：多半是视野/分辨率问题而不是印刷问题，提示人工确认。
                result.Add(new Finding("code_low_resolution", EVerdict.Review, $"条空平均宽约 {element:F1}px，窄条可能不足 2px，读不出可能是图像分辨率不足（请提高分辨率或缩小视野）", rect));
            }
        }
        else if (matching.Count != Math.Max(1, zone.Options.ExpectedCount))
        {
            result.Add(new Finding("code_count", EVerdict.Fail, $"读到 {matching.Count} 个码，期望 {zone.Options.ExpectedCount} 个", rect));
        }

        BarcodeReading? primary = matching.FirstOrDefault();
        if ((tasks & EZoneTasks.Recognize) != 0 && primary != null)
        {
            var rec = new Recognition
            {
                Text = string.Join("\n", matching.Select(m => m.Text)),
                Confidence = 1,
                Symbology = primary.Symbology,
                SymbolCount = matching.Count,
                Engine = _engines.BarcodeReader?.Name ?? "cache",
                Reliable = matching.Count == Math.Max(1, zone.Options.ExpectedCount),
            };
            result.Recognition = rec;
            ContentVerifier.Verify(zone, rec, result);
            if (_policy.MeasureRecognitionMargin && _engines.BarcodeReader != null)
            {
                ImageRect readRect = rect.Inflate(Math.Max(8, rect.Width / 10), Math.Max(8, rect.Height / 10)).ClampTo(image.Width, image.Height);
                IBarcodeReader reader = _engines.BarcodeReader;
                string expectedText = primary.Text;
                MarginResult margin = RecognitionMargin.Probe(image.Crop(readRect), img =>
                {
                    ct.ThrowIfCancellationRequested();
                    // 与正式读码一致：直接读不出时也用拉平照明后的图再试（平滑重试不做，省时）。
                    return reader.Read(img, kind, ct).Any(r => r.Text == expectedText)
                        || reader.Read(ImageOps.FlattenIllumination(img, Math.Max(31, Math.Min(img.Width, img.Height) / 6) | 1, 230), kind, ct).Any(r => r.Text == expectedText);
                });
                ApplyMargin(rec, margin, rect, result);
            }
        }

        if ((tasks & EZoneTasks.Grade) != 0)
        {
            ct.ThrowIfCancellationRequested();
            GrayImage gradeImage = EvenOutIllumination(image, rect, result);
            if (kind == EZoneKind.Barcode1D)
            {
                result.Quality = new LinearBarcodeGrader(_grading) { ReferenceAspect = zone.Options.BarcodeReferenceAspect }
                    .Grade(gradeImage, rect, decoded, primary?.Symbology ?? wanted, zone.Options.CheckQuietZone, result.Findings);
                if (!decoded)
                {
                    ExplainUnreadableBarcode(result, StepSharpness(gradeImage, rect));
                }
            }
            else
            {
                result.Quality = new MatrixCodeGrader(_grading) { LayoutObstacles = neighbors }.Grade(gradeImage, rect, primary, decoded, zone.Options.CheckQuietZone, result.Findings, kind == EZoneKind.DataMatrix);
            }
        }
    }

    /// <summary>码区照明不均达到这个程度（最暗纸面比最亮暗 20%）就按拉平后的图评级。</summary>
    internal const double UnevenLightCorrect = 0.20;

    /// <summary>达到这个程度另外报成像复核。</summary>
    internal const double UnevenLightReport = 0.30;

    /// <summary>
    /// 码区照明不均（光照梯度、暗角、局部阴影）会让符号反差、调制比、甚至扫描轮廓的译码被低估——那是成像问题，不是印刷。
    /// 不均明显时，码区（含静区）按拉平照明后的图评级（最亮纸面灰度不变，标定仍有效）；严重时另报成像复核。
    /// </summary>
    private GrayImage EvenOutIllumination(GrayImage image, ImageRect rect, ZoneResult result)
    {
        ImageRect area = rect.Inflate(Math.Max(16, rect.Width / 6), Math.Max(16, rect.Height / 6)).ClampTo(image.Width, image.Height);
        GrayImage crop = image.Crop(area);
        int k = Math.Max(31, Math.Min(crop.Width, crop.Height) / 6) | 1;
        // 只在码框（稍外扩）里量，避免把标签外的背景算进来；拉平则覆盖到静区。
        ImageRect inner = rect.Inflate(8, 8).ClampTo(image.Width, image.Height);
        double u = ImageOps.IlluminationUnevenness(image.Crop(inner), k);
        if (u < UnevenLightCorrect)
        {
            return image;
        }

        GrayImage flat = ImageOps.FlattenIllumination(crop, k);
        GrayImage copy = image.Clone();
        for (int y = 0; y < area.Height; y++)
        {
            Array.Copy(flat.Pixels, y * area.Width, copy.Pixels, (area.Y + y) * image.Width + area.X, area.Width);
        }

        string msg = $"码区照明不均：最暗处纸面比最亮处暗约 {u:P0}，已按拉平照明后的图评级（照明不均会让反差、调制比被低估）";
        if (u >= UnevenLightReport)
        {
            result.Add(new Finding("image_uneven_light", _policy.PoorImage, msg + "。请检查光源均匀性、遮挡或阴影", rect));
        }

        return copy;
    }

    /// <summary>文字识别余量：整个区域一起变差，逐行重新识别，每行内容不变且置信度仍达标才算“还能读”。</summary>
    private void ProbeTextMargin(GrayImage image, Zone zone, ImageRect rect, List<ImageRect> lines, Recognition rec, ZoneResult result, CancellationToken ct)
    {
        ITextRecognizer ocr = _engines.TextRecognizer!;
        ImageRect area = lines.Aggregate(rect, (a, l) => a.Union(l)).ClampTo(image.Width, image.Height);
        MarginResult margin = RecognitionMargin.Probe(image.Crop(area), img =>
        {
            for (int i = 0; i < lines.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                ImageRect l = lines[i].Offset(-area.X, -area.Y).ClampTo(img.Width, img.Height);
                TextRecognition tr = ocr.Recognize(img.Crop(l), ct);
                if (tr.Text != rec.Lines[i].Text || tr.Confidence < zone.Options.MinConfidence)
                {
                    return false;
                }
            }

            return true;
        });
        ApplyMargin(rec, margin, rect, result);
    }

    private void ApplyMargin(Recognition rec, MarginResult margin, ImageRect rect, ZoneResult result)
    {
        rec.Margin = margin.Margin;
        rec.MarginLevels = new Dictionary<string, int>(margin.Levels);
        rec.MarginNote = margin.Note;
        if (margin.Margin <= 1)
        {
            result.Add(new Finding("recognition_margin_low", _policy.LowRecognitionMargin, $"识别余量 {RecognitionMargin.Letter(margin.Margin)}（{margin.Note}）。现在读得出，但现场稍有变化就可能读不出", rect));
        }
    }

    /// <summary>读不出的一维码：按条码的几何测量补充可能原因（横向压缩、最窄条空过窄、条空比例失真）。</summary>
    /// <summary>边缘陡度低于此值（最陡处每像素只变化纸墨差的 30%）视为图像模糊：此时条宽测量不可靠，不据此归咎印刷。</summary>
    internal const double BlurredStep = 0.30;

    /// <summary>
    /// 码区边缘陡度：相邻像素灰度差的第 99 百分位 / 纸墨差（第 95 与第 5 百分位之差）。
    /// 清晰的印刷边缘（即使条变细）约 0.5–1；高斯模糊 σ2 时约 0.2。
    /// </summary>
    private static double StepSharpness(GrayImage image, ImageRect rect)
    {
        ImageRect r = rect.ClampTo(image.Width, image.Height);
        if (r.Width < 4 || r.Height < 4)
        {
            return 1;
        }

        GrayImage crop = image.Crop(r);
        int[] hist = Thresholding.Histogram(crop);
        int total = crop.Pixels.Length;
        int lo = 0, hi = 255;
        long acc = 0;
        for (int v = 0; v < 256; v++)
        {
            acc += hist[v];
            if (acc > 0.05 * total)
            {
                lo = v;
                break;
            }
        }

        acc = 0;
        for (int v = 0; v < 256; v++)
        {
            acc += hist[v];
            if (acc > 0.95 * total)
            {
                hi = v;
                break;
            }
        }

        var steps = new int[256];
        int n = 0;
        for (int y = 0; y < crop.Height; y++)
        {
            for (int x = 1; x < crop.Width; x++)
            {
                steps[Math.Abs(crop[x, y] - crop[x - 1, y])]++;
                n++;
            }
        }

        for (int y = 1; y < crop.Height; y++)
        {
            for (int x = 0; x < crop.Width; x++)
            {
                steps[Math.Abs(crop[x, y] - crop[x, y - 1])]++;
                n++;
            }
        }

        acc = 0;
        int p99 = 0;
        for (int v = 0; v < 256; v++)
        {
            acc += steps[v];
            if (acc > 0.99 * n)
            {
                p99 = v;
                break;
            }
        }

        return hi - lo < 10 ? 1 : p99 / (double)(hi - lo);
    }

    private static void ExplainUnreadableBarcode(ZoneResult result, double sharpness)
    {
        bool blurred = sharpness < BlurredStep;
        Finding? unreadable = result.Findings.FirstOrDefault(f => f.Code == "code_unreadable");
        QualityResult? q = result.Quality;
        if (unreadable == null || q == null)
        {
            return;
        }

        var causes = new List<string>();
        var printCauses = new List<string>();
        if (result.Findings.Any(f => f.Code == "barcode_structure_missing" && f.Message.Contains("实心墨迹")))
        {
            causes.Add("条空已全部被填没、只剩实心墨块（压缩/密度过高/洇墨/严重模糊）");
            printCauses.Add("条空被填没");
        }

        QualityMetric? width = q.Metrics.FirstOrDefault(m => m.Key == "width_deviation");
        if (width != null && width.Applicable && width.Grade < 2.5)
        {
            causes.Add(width.Note ?? "横向尺寸偏差大");
            printCauses.Add("横向尺寸偏差大");
        }

        QualityMetric? narrow = q.Metrics.FirstOrDefault(m => m.Key == "narrow_element");
        if (narrow != null && narrow.Value < 1.5)
        {
            causes.Add($"最窄条/空只有 {narrow.Value:F1}px（条码密度太高或被压缩，窄空已被填没）");
        }

        QualityMetric? growth = q.Metrics.FirstOrDefault(m => m.Key == "print_growth");
        if (growth != null && Math.Abs(growth.Value) > 0.35)
        {
            if (blurred)
            {
                // 模糊会让窄条/窄空的阈值宽度跑偏，增益测不准：只作为可能原因列出，不归咎印刷。
                causes.Add($"测得条宽{(growth.Value > 0 ? "变宽" : "变窄")} {Math.Abs(growth.Value):F2}X，但图像模糊（边缘陡度 {sharpness:F2}），条宽测量不可靠");
            }
            else
            {
                causes.Add(growth.Value > 0 ? $"条普遍变宽 {growth.Value:F2}X（洇墨/加热过高，窄空被挤小）" : $"条普遍变窄 {-growth.Value:F2}X（墨淡/加热不足）");
                printCauses.Add(growth.Value > 0 ? $"条普遍变宽 {growth.Value:F2}X" : $"条普遍变窄 {-growth.Value:F2}X");
            }
        }

        if (blurred)
        {
            causes.Add($"图像模糊（边缘陡度 {sharpness:F2}，清晰时约 0.5 以上）：检查对焦、景深与运动");
        }

        if (printCauses.Count > 0)
        {
            result.UnreadablePrintCause = string.Join("、", printCauses);
        }

        if (causes.Count > 0)
        {
            unreadable.Message += "；可能原因：" + string.Join("；", causes);
        }
    }

    /// <summary>
    /// 按要求等级给出质量结论，识别与质量分开：
    /// 综合等级只因“读不出”（译码项）而低时，质量发现归到识别方面并注明印刷测量项本身的等级；
    /// 读得出、内容也对、只是印刷质量低时，按策略 <see cref="InspectionPolicy.QualityBelowMinWhenReadable"/> 判定，并在说明里写明“可识别”。
    /// </summary>
    private void ApplyGradeRequirement(Zone zone, ZoneResult result)
    {
        QualityResult? q = result.Quality;
        if (q == null)
        {
            return;
        }

        EGrade letter = q.Letter;
        string limiting = q.LimitingMetric == null ? "" : $"（最差项：{q.Metrics.FirstOrDefault(m => m.Key == q.LimitingMetric)?.Name ?? q.LimitingMetric}）";
        bool unreadable = result.Findings.Any(f => f.Code is "code_unreadable" or "text_unreadable");
        bool readOk = !unreadable
            && (result.Recognition != null || result.Kind is EZoneKind.Barcode1D or EZoneKind.QrCode or EZoneKind.DataMatrix)
            && !result.Findings.Any(f => (f.Aspect is EFindingAspect.Recognition or EFindingAspect.Content) && f.Verdict >= EVerdict.Review);
        if (letter < zone.Options.MinGrade)
        {
            if (unreadable && q.LimitingMetric == "decode" && result.UnreadablePrintCause is string cause)
            {
                // 反差、调制比这类不依赖译码的测量项可能还好，但条空宽度已明显失真：原因在印刷。
                result.Add(new Finding("quality_below_min", EVerdict.Fail, $"读不出，综合等级 F；条空宽度已明显失真（{cause}），多半是印刷问题（洇墨/墨淡/加热/走纸）", result.Rect));
            }
            else if (unreadable && q.LimitingMetric == "decode" && q.PrintOnlyGrade is double print && GradeScale.ToLetter(print) >= zone.Options.MinGrade)
            {
                result.Add(new Finding("quality_below_min", EVerdict.Fail, $"读不出，综合等级 F；印刷测量项本身为 {GradeScale.ToLetter(print)}：多半不是整体印刷变差，检查成像/对焦、码内局部缺损或读码设置", result.Rect)
                {
                    Aspect = EFindingAspect.Recognition,
                });
            }
            else if (readOk)
            {
                result.Add(new Finding("quality_below_min", _policy.QualityBelowMinWhenReadable, $"可识别，但打印质量 {letter}（{q.Score:F0}分）低于要求 {zone.Options.MinGrade}{limiting}", result.Rect));
            }
            else
            {
                result.Add(new Finding("quality_below_min", EVerdict.Fail, $"打印质量 {letter}（{q.Score:F0}分）低于要求 {zone.Options.MinGrade}{limiting}", result.Rect));
            }
        }
        else if (zone.Options.ReviewBelowGrade.HasValue && letter < zone.Options.ReviewBelowGrade.Value)
        {
            result.Add(new Finding("quality_marginal", EVerdict.Review, $"打印质量 {letter}（{q.Score:F0}分）接近下限{limiting}", result.Rect));
        }
    }
}
