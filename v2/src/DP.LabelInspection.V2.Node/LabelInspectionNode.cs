using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Persistence;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Review;

namespace DP.LabelInspection.V2.Node;

/// <summary>由已核验的资源创建识别引擎（具体引擎在宿主侧实现，节点本身不依赖 ZXing/ONNX）。</summary>
public interface INodeEngineFactory
{
    /// <param name="resolved">资源 → 本机路径，只含已核验通过的资源。</param>
    InspectionEngines Create(LabelNodeConfig config, IReadOnlyDictionary<NodeResource, string> resolved);
}

/// <summary>节点准备结果（给配置页“资源”页签与日志用）。</summary>
public sealed record NodeResourceStatus(NodeResource Resource, string? Path, bool Verified, string Message);

/// <summary>
/// 标签检测节点的无界面运行时：Prepare（校验配置、核对资源摘要、创建引擎）→ 多次 ExecuteAsync → Dispose。
/// 同一实例复用检测器，现场方向等自适应状态会保留。
/// </summary>
public sealed class LabelInspectionNode : IDisposable
{
    private readonly INodeEngineFactory _engines;
    private readonly IResourceResolver _resolver;
    private LabelInspector? _inspector;
    private InspectionRecipe? _recipe;
    private string _digest = "";
    private ReviewCaptureSettings? _review;
    private Trends.QualityTrendMonitor? _trend;
    private bool _disposed;

    public LabelInspectionNode(INodeEngineFactory engines, IResourceResolver resolver)
    {
        _engines = engines ?? throw new ArgumentNullException(nameof(engines));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
    }

    public bool IsPrepared
    {
        get { return _inspector != null; }
    }

    public string ConfigDigest
    {
        get { return _digest; }
    }

    /// <summary>逐项核对资源（不创建引擎），配置页“资源”页签用。</summary>
    public static IReadOnlyList<NodeResourceStatus> CheckResources(LabelNodeConfig config, IResourceResolver resolver)
    {
        var list = new List<NodeResourceStatus>();
        foreach (NodeResource r in config.Resources)
        {
            string? path = resolver.Resolve(r);
            if (path == null)
            {
                list.Add(new NodeResourceStatus(r, null, false, r.Optional ? "缺失（可选）" : "缺失"));
                continue;
            }

            string actual = ResourceDigest.OfFile(path);
            bool ok = string.Equals(actual, r.Sha256, StringComparison.OrdinalIgnoreCase);
            list.Add(new NodeResourceStatus(r, path, ok, ok ? "已核验" : $"内容不一致（实际 {ResourceDigest.Short(actual)}）"));
        }

        return list;
    }

    /// <summary>准备节点。任何问题都抛 <see cref="NodeFaultException"/>，不会进入运行。</summary>
    public IReadOnlyList<NodeResourceStatus> Prepare(LabelNodeConfig config)
    {
        ThrowIfDisposed();
        IReadOnlyList<string> errors = config.Validate();
        if (errors.Count > 0)
        {
            throw new NodeFaultException("config_invalid", "节点配置无效：" + string.Join("；", errors));
        }

        IReadOnlyList<NodeResourceStatus> status = CheckResources(config, _resolver);
        List<NodeResourceStatus> bad = status.Where(s => !s.Verified && !s.Resource.Optional && s.Resource.UsedAtRuntime).ToList();
        if (bad.Count > 0)
        {
            throw new NodeFaultException("resource_missing", "资源缺失或不一致：" + string.Join("；", bad.Select(b => $"{b.Resource}（{b.Message}）")));
        }

        var resolved = status.Where(s => s.Verified && s.Path != null && s.Resource.UsedAtRuntime).ToDictionary(s => s.Resource, s => s.Path!);
        InspectionEngines engines;
        try
        {
            engines = _engines.Create(config, resolved);
        }
        catch (Exception ex)
        {
            throw new NodeFaultException("engine_failed", "识别引擎创建失败：" + ex.Message, ex);
        }

        ReleaseEngines();
        _inspector = new LabelInspector(engines);
        // 运行期使用配方快照，配置页之后的修改不影响已准备好的节点。
        _recipe = RecipeStore.Deserialize(RecipeStore.Serialize(config.Recipe));
        _digest = config.ComputeDigest();
        _review = config.ReviewCapture;
        _trend?.Flush();
        _trend = new Trends.QualityTrendMonitor(config.TrendDirectory);
        return status;
    }

    public async Task<LabelNodeOutputs> ExecuteAsync(LabelNodeInputs inputs, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (_inspector == null || _recipe == null)
        {
            throw new NodeFaultException("not_prepared", "节点尚未准备（Prepare 未成功）");
        }

        InspectionReport report = await _inspector.InspectAsync(new InspectionRequest(inputs.Image, _recipe, inputs.JobData) { Color = inputs.Color }, cancellationToken).ConfigureAwait(false);
        if (inputs.CycleId != null && report.JobId == null)
        {
            report.JobId = inputs.CycleId;
        }

        try
        {
            _trend?.Observe(report, _recipe);
        }
        catch (Exception ex)
        {
            // 趋势只是提醒，出任何问题都不能影响本张判定。
            LastTrendError = ex.Message;
        }

        CaptureForReview(inputs, report);
        return LabelNodeOutputs.From(report, _digest, inputs.CycleId);
    }

    /// <summary>
    /// 复核项收集：尽力而为，写失败（磁盘满、无权限）不影响本次判定，只记在 <see cref="LastCaptureError"/>。
    /// </summary>
    private void CaptureForReview(LabelNodeInputs inputs, InspectionReport report)
    {
        ReviewCaptureSettings rc = _review ?? new ReviewCaptureSettings();
        if (!rc.Enabled || !(report.Verdict == EVerdict.Review || (rc.IncludeFail && report.Verdict == EVerdict.Fail)))
        {
            return;
        }

        try
        {
            var store = new ReviewStore(rc.Directory) { MaxPending = rc.MaxPending };
            store.Add(report, inputs.Image, inputs.Color, null, "节点" + (inputs.CycleId != null ? " · " + inputs.CycleId : ""), _digest);
            LastCaptureError = null;
        }
        catch (Exception ex)
        {
            LastCaptureError = ex.Message;
        }
    }

    /// <summary>最近一次趋势记录失败的原因。</summary>
    public string? LastTrendError { get; private set; }

    /// <summary>重新建立当前配方的质量趋势基线（换打印机、换色带型号后）。</summary>
    public void ResetTrend()
    {
        if (_trend != null && _recipe != null)
        {
            _trend.Reset(_recipe.Name);
        }
    }

    /// <summary>最近一次复核项写入失败的原因（成功为 null）。</summary>
    public string? LastCaptureError { get; private set; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _trend?.Flush();
        ReleaseEngines();
    }

    private void ReleaseEngines()
    {
        if (_inspector == null)
        {
            return;
        }

        InspectionEngines e = _inspector.Engines;
        foreach (object? o in new object?[] { e.TextRecognizer, e.TextDetector, e.BarcodeReader, e.GlyphLibraries }.Distinct())
        {
            (o as IDisposable)?.Dispose();
        }

        _inspector = null;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
