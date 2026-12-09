using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Node;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Wpf.Controls;
using DP.LabelInspection.V2.Wpf.Controls.Mvvm;
using DP.LabelInspection.V2.Wpf.Workbench.Hosting;
using DP.LabelInspection.V2.Wpf.Workbench.Imaging;

namespace DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

/// <summary>端口一行（试运行后带上本次的值）。</summary>
public sealed class PortRow : ObservableObject
{
    private string _value = "";
    private Tone _tone;

    public PortRow(NodePort port)
    {
        Port = port;
    }

    public NodePort Port { get; }

    public string Key
    {
        get { return Port.Key; }
    }

    public string Name
    {
        get { return Port.Name; }
    }

    public string TypeName
    {
        get { return Port.TypeName; }
    }

    public string Description
    {
        get { return Port.Description; }
    }

    public string Value
    {
        get { return _value; }
        set { Set(ref _value, value); }
    }

    public Tone Tone
    {
        get { return _tone; }
        set { Set(ref _tone, value); }
    }
}

/// <summary>资源一行。</summary>
public sealed record ResourceRow(string Kind, string Name, string Location, string Revision, string Digest, string Status, Tone Tone, bool Optional, bool Runtime);

/// <summary>
/// 节点配置页：把一份检测配方连同它依赖的识别模型、字库修订、样张打成“节点配置包”（.json）。
/// 配置包固定引用每个资源的修订与 SHA-256，节点 Prepare 时逐一核对，资源被改过就拒绝启动，保证线上结果可追溯。
/// “配置”页签用的是与工作台同一个检测编辑器，但编辑的是节点自己的配方副本，不会影响工作台。
/// </summary>
public sealed class NodeEditorViewModel : ObservableObject
{
    private readonly IWorkbenchHost _host;
    private readonly EditorSession _workbench;
    private readonly List<string> _samples = new();
    private string? _path;
    private string _savedDigest = "";
    private string _digest = "";
    private bool _expectJobData;
    private string _note = "";
    private int _tab;
    private string _validationText = "";
    private Tone _validationTone;
    private string _trialText = "选择一张图（或用工作台当前图）按节点方式完整执行一次：Prepare（核对资源）→ Execute。";
    private Tone _trialTone;
    private string _cycleId = "";
    private bool _reviewEnabled;
    private string _reviewDirectory = "";
    private string _trendDirectory = "";
    private bool _reviewIncludeFail;

    public NodeEditorViewModel(IWorkbenchHost host, EditorSession workbench)
    {
        _host = host;
        _workbench = workbench;
        Session = new EditorSession(host, EEditorMode.Node);
        Inputs = NodePorts.All.Where(p => p.Direction == EPortDirection.Input).Select(p => new PortRow(p)).ToList();
        Outputs = NodePorts.All.Where(p => p.Direction == EPortDirection.Output).Select(p => new PortRow(p)).ToList();

        ImportFromWorkbenchCommand = new RelayCommand(ImportFromWorkbench);
        OpenCommand = new RelayCommand(Open);
        SaveCommand = new RelayCommand(() => Save(false));
        SaveAsCommand = new RelayCommand(() => Save(true));
        RevertCommand = new RelayCommand(Revert, () => _path != null);
        RefreshCommand = new RelayCommand(Refresh);
        AddSampleCommand = new RelayCommand(AddSample);
        RemoveSampleCommand = new RelayCommand(RemoveSample, () => SelectedSample != null);
        TrialFileCommand = new AsyncRelayCommand(() => TrialAsync(pick: true), Session.ShowError);
        TrialCurrentCommand = new AsyncRelayCommand(() => TrialAsync(pick: false), Session.ShowError, () => Session.Gray != null || _workbench.Gray != null);
        ExportToWorkbenchCommand = new RelayCommand(() => ExportToWorkbench());
        BrowseReviewDirectoryCommand = new RelayCommand(() =>
        {
            string? dir = _host.Dialogs.PickFolder("选择复核采集目录（产线上判“复核”的图与报告存到这里）");
            if (dir != null)
            {
                ReviewDirectory = dir;
            }
        });

        BrowseTrendDirectoryCommand = new RelayCommand(() =>
        {
            string? dir = _host.Dialogs.PickFolder("选择质量趋势状态目录（基线与最近样本存到这里，节点重启后接着用）");
            if (dir != null)
            {
                TrendDirectory = dir;
            }
        });

        Session.RecipeReplaced += (_, _) => Refresh();
    }

    /// <summary>节点自己的编辑会话（“配置”页签的检测编辑器绑定它）。</summary>
    public EditorSession Session { get; }

    public IReadOnlyList<PortRow> Inputs { get; }

    public IReadOnlyList<PortRow> Outputs { get; }

    public BulkObservableCollection<ResourceRow> Resources { get; } = new();

    public ObservableCollection<string> Samples { get; } = new();

    public BulkObservableCollection<string> ValidationErrors { get; } = new();

    public ICommand ImportFromWorkbenchCommand { get; }

    public ICommand OpenCommand { get; }

    public ICommand SaveCommand { get; }

    public ICommand SaveAsCommand { get; }

    public ICommand RevertCommand { get; }

    public ICommand RefreshCommand { get; }

    public ICommand AddSampleCommand { get; }

    public ICommand RemoveSampleCommand { get; }

    public ICommand TrialFileCommand { get; }

    public ICommand TrialCurrentCommand { get; }

    public ICommand ExportToWorkbenchCommand { get; }

    public string? SelectedSample { get; set; }

    public int Tab
    {
        get { return _tab; }
        set
        {
            if (Set(ref _tab, value) && value != 0)
            {
                Refresh();
            }
        }
    }

    public string Title
    {
        get { return _path == null ? "未保存的节点配置" : Path.GetFileName(_path); }
    }

    public string PathText
    {
        get { return _path ?? "（尚未保存）"; }
    }

    public bool ExpectJobData
    {
        get { return _expectJobData; }
        set
        {
            if (Set(ref _expectJobData, value))
            {
                Refresh();
            }
        }
    }

    public string Note
    {
        get { return _note; }
        set { Set(ref _note, value); }
    }

    /// <summary>节点在线运行时把判“复核”的图与报告存进复核目录（Studio 的复核页可直接打开）。</summary>
    public bool ReviewEnabled
    {
        get { return _reviewEnabled; }
        set
        {
            if (Set(ref _reviewEnabled, value))
            {
                Refresh();
            }
        }
    }

    public string ReviewDirectory
    {
        get { return _reviewDirectory; }
        set
        {
            if (Set(ref _reviewDirectory, value ?? ""))
            {
                Refresh();
            }
        }
    }

    public bool ReviewIncludeFail
    {
        get { return _reviewIncludeFail; }
        set
        {
            if (Set(ref _reviewIncludeFail, value))
            {
                Refresh();
            }
        }
    }

    public ICommand BrowseReviewDirectoryCommand { get; }

    /// <summary>质量趋势状态目录；空表示只在内存中记录（节点重启后重新建立基线）。</summary>
    public string TrendDirectory
    {
        get { return _trendDirectory; }
        set
        {
            if (Set(ref _trendDirectory, value ?? ""))
            {
                Refresh();
            }
        }
    }

    public ICommand BrowseTrendDirectoryCommand { get; }

    public string CycleId
    {
        get { return _cycleId; }
        set { Set(ref _cycleId, value); }
    }

    public string Digest
    {
        get { return _digest; }
        private set { Set(ref _digest, value); }
    }

    public string DigestText
    {
        get
        {
            if (_digest.Length == 0)
            {
                return "";
            }

            string state = _savedDigest.Length == 0 ? "未保存" : _savedDigest == _digest ? "与已保存的一致" : "有未保存的改动";
            return $"配置摘要 {ResourceDigest.Short(_digest)} · {state}";
        }
    }

    public string ValidationText
    {
        get { return _validationText; }
        private set { Set(ref _validationText, value); }
    }

    public Tone ValidationTone
    {
        get { return _validationTone; }
        private set { Set(ref _validationTone, value); }
    }

    public string TrialText
    {
        get { return _trialText; }
        private set { Set(ref _trialText, value); }
    }

    public Tone TrialTone
    {
        get { return _trialTone; }
        private set { Set(ref _trialTone, value); }
    }

    /// <summary>进入页面时调用：节点还没有配方时，先从工作台复制一份。</summary>
    public void Activate()
    {
        if (Session.Zones.Count == 0 && _path == null && _workbench.Recipe.Zones.Count > 0)
        {
            ImportFromWorkbench();
        }
        else
        {
            Refresh();
        }
    }

    /// <summary>按当前编辑状态生成配置包（每次重新计算资源摘要）。</summary>
    public LabelNodeConfig BuildConfig()
    {
        OcrModelPaths m = _host.ModelPaths;
        LabelNodeConfig config = LabelNodeConfigBuilder.Build(Session.SnapshotRecipe(), _host.Glyphs, NullIfEmpty(m.Recognizer), NullIfEmpty(m.Dictionary), NullIfEmpty(m.Detector), _samples);
        config.ExpectJobData = _expectJobData;
        config.Note = string.IsNullOrWhiteSpace(_note) ? null : _note.Trim();
        config.ReviewCapture = new ReviewCaptureSettings
        {
            Enabled = _reviewEnabled,
            Directory = _reviewDirectory.Trim(),
            IncludeFail = _reviewIncludeFail,
        };
        config.TrendDirectory = string.IsNullOrWhiteSpace(_trendDirectory) ? null : _trendDirectory.Trim();
        return config;
    }

    private static string? NullIfEmpty(string? s)
    {
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    private void ImportFromWorkbench()
    {
        Session.ApplyRecipe(_workbench.SnapshotRecipe(), null);
        if (_workbench.Gray != null && _workbench.ImagePath != null)
        {
            _ = LoadSessionImageAsync(_workbench.ImagePath);
        }

        Session.Status = "已从工作台复制配方到节点（之后两边各自独立）";
        Refresh();
    }

    private async Task LoadSessionImageAsync(string path)
    {
        try
        {
            await Session.LoadImageAsync(path);
        }
        catch (Exception ex)
        {
            Session.ShowError(ex);
        }
    }

    /// <summary>把节点的配方复制回工作台（例如在节点里调好后，想用工作台的字库制作、良品训练继续调整）。</summary>
    public bool ExportToWorkbench()
    {
        if (_workbench.IsDirty && !_workbench.Dialogs.Confirm("工作台的配方有未保存的改动，用节点的配方覆盖它？", "复制到工作台"))
        {
            return false;
        }

        _workbench.ApplyRecipe(Session.SnapshotRecipe(), null);
        _workbench.MarkDirty();
        _workbench.Status = "已把节点配方复制到工作台";
        return true;
    }

    private void Open()
    {
        string? path = _host.Dialogs.PickOpen("节点配置|*.node.json;*.json|所有文件|*.*", "打开节点配置包");
        if (path == null)
        {
            return;
        }

        LabelNodeConfig config = LabelNodeConfig.Deserialize(File.ReadAllText(path));
        Load(config, path);
    }

    private void Load(LabelNodeConfig config, string path)
    {
        _path = path;
        _samples.Clear();
        _samples.AddRange(config.OfKind(ENodeResourceKind.SampleImage).Select(r => r.Location));
        Samples.Clear();
        foreach (string s in _samples)
        {
            Samples.Add(s);
        }

        _expectJobData = config.ExpectJobData;
        _note = config.Note ?? "";
        _reviewEnabled = config.ReviewCapture.Enabled;
        _reviewDirectory = config.ReviewCapture.Directory;
        _reviewIncludeFail = config.ReviewCapture.IncludeFail;
        _trendDirectory = config.TrendDirectory ?? "";
        Session.ApplyRecipe(config.Recipe, null);
        _savedDigest = config.ComputeDigest();
        RaiseMany(nameof(Title), nameof(PathText), nameof(ExpectJobData), nameof(Note), nameof(ReviewEnabled), nameof(ReviewDirectory), nameof(ReviewIncludeFail), nameof(TrendDirectory));
        string? sample = _samples.FirstOrDefault(File.Exists);
        if (sample != null)
        {
            _ = LoadSessionImageAsync(sample);
        }

        Refresh();
        Session.Status = "已打开节点配置 " + path;
    }

    private void Revert()
    {
        if (_path != null && File.Exists(_path) && _host.Dialogs.Confirm("放弃改动，重新载入已保存的配置包？", "还原"))
        {
            Load(LabelNodeConfig.Deserialize(File.ReadAllText(_path)), _path);
        }
    }

    private void Save(bool saveAs)
    {
        LabelNodeConfig config = BuildConfig();
        IReadOnlyList<string> errors = config.Validate();
        if (errors.Count > 0 && !_host.Dialogs.Confirm("配置包有问题，节点 Prepare 时会拒绝启动：\n\n" + string.Join("\n", errors.Take(8)) + "\n\n仍然保存？", "保存节点配置"))
        {
            return;
        }

        string? path = _path;
        if (saveAs || path == null)
        {
            string name = string.IsNullOrWhiteSpace(config.Recipe.Name) ? "label-node" : config.Recipe.Name;
            path = _host.Dialogs.PickSave("节点配置|*.node.json;*.json", name + ".node.json");
            if (path == null)
            {
                return;
            }
        }

        File.WriteAllText(path, config.Serialize());
        _path = path;
        _savedDigest = config.ComputeDigest();
        RaiseMany(nameof(Title), nameof(PathText));
        Refresh(config);
        Session.Status = $"节点配置已保存 {path}（摘要 {ResourceDigest.Short(_savedDigest)}）";
    }

    private void AddSample()
    {
        foreach (string f in _host.Dialogs.PickImages("选择作者样张（随配置包登记，供现场复现；运行时不使用）"))
        {
            if (!_samples.Contains(f, StringComparer.OrdinalIgnoreCase))
            {
                _samples.Add(f);
                Samples.Add(f);
            }
        }

        Refresh();
    }

    private void RemoveSample()
    {
        if (SelectedSample != null)
        {
            _samples.Remove(SelectedSample);
            Samples.Remove(SelectedSample);
            Refresh();
        }
    }

    /// <summary>重新生成配置包，校验并核对资源。</summary>
    private void Refresh()
    {
        try
        {
            Refresh(BuildConfig());
        }
        catch (Exception ex)
        {
            ValidationText = "生成配置包失败：" + ex.Message;
            ValidationTone = Tone.Error;
        }
    }

    private void Refresh(LabelNodeConfig config)
    {
        IReadOnlyList<string> errors = config.Validate();
        ValidationErrors.ReplaceAll(errors.ToList());
        IReadOnlyList<NodeResourceStatus> status = LabelInspectionNode.CheckResources(config, new FileResourceResolver(_host.Glyphs));
        Resources.ReplaceAll(status.Select(s => new ResourceRow(
            KindText(s.Resource.Kind),
            s.Resource.Name,
            s.Resource.Location,
            s.Resource.Revision > 0 ? "r" + s.Resource.Revision : "",
            s.Resource.Sha256.Length > 0 ? ResourceDigest.Short(s.Resource.Sha256) : "—",
            s.Message,
            s.Verified ? Tone.Ok : s.Resource.Optional ? Tone.Review : Tone.Ng,
            s.Resource.Optional,
            s.Resource.UsedAtRuntime)).ToList());
        int missing = status.Count(s => !s.Verified && !s.Resource.Optional);
        if (errors.Count == 0 && missing == 0)
        {
            ValidationText = $"可以发布：{status.Count} 项资源已核对";
            ValidationTone = Tone.Ok;
        }
        else
        {
            ValidationText = errors.Count > 0 ? $"{errors.Count} 个问题：{errors[0]}" : $"{missing} 项必需资源缺失或不一致";
            ValidationTone = Tone.Ng;
        }

        Digest = config.ComputeDigest();
        Raise(nameof(DigestText));
        Inputs.First(p => p.Key == NodePorts.JobData).Value = _expectJobData ? "必需（缺失时按配方策略判定）" : "可选";
    }

    private static string KindText(ENodeResourceKind kind)
    {
        return kind switch
        {
            ENodeResourceKind.OcrRecognizer => "识别模型",
            ENodeResourceKind.OcrDictionary => "识别字典",
            ENodeResourceKind.OcrDetector => "检测模型",
            ENodeResourceKind.GlyphLibrary => "字库",
            ENodeResourceKind.SampleImage => "样张",
            _ => kind.ToString(),
        };
    }

    /// <summary>
    /// 试运行：严格按线上节点的方式执行——新建节点 → Prepare（核对每个资源的修订与摘要，创建引擎）→ Execute。
    /// 结果显示在端口表里，报告同时显示在“配置”页签的编辑器上。
    /// </summary>
    private async Task TrialAsync(bool pick)
    {
        GrayImage? gray;
        ColorImage? color = null;
        string name;
        if (pick)
        {
            string? path = _host.Dialogs.PickImage("选择试运行图像");
            if (path == null)
            {
                return;
            }

            await Session.LoadImageAsync(path);
            gray = Session.RawGray;
            color = Session.RawColor;
            name = Path.GetFileName(path);
        }
        else
        {
            // 节点收到的是相机原图（矫正在节点内部做），所以试运行用原图。
            EditorSession src = Session.RawGray != null ? Session : _workbench;
            gray = src.RawGray;
            color = src.RawColor;
            name = src.ImageName;
        }

        if (gray == null)
        {
            return;
        }

        LabelNodeConfig config = BuildConfig();
        JobData? job = Session.TakeJobData();
        string cycle = string.IsNullOrWhiteSpace(_cycleId) ? DateTime.Now.ToString("HHmmss.fff") : _cycleId.Trim();
        foreach (PortRow p in Outputs)
        {
            p.Value = "";
            p.Tone = Tone.Neutral;
        }

        Inputs.First(p => p.Key == NodePorts.Image).Value = $"{name} · {gray.Width}×{gray.Height}";
        Inputs.First(p => p.Key == NodePorts.JobData).Value = job == null ? "（无）" : string.Join("，", job.Fields.Select(kv => $"{kv.Key}={kv.Value}"));
        Inputs.First(p => p.Key == NodePorts.CycleId).Value = cycle;
        Inputs.First(p => p.Key == NodePorts.ColorImage).Value = color == null ? "（无：灰度相机）" : $"{color.Width}×{color.Height} RGB";
        using (Session.BeginBusy("节点试运行…"))
        {
            using var node = new LabelInspectionNode(_host.NodeEngines, new FileResourceResolver(_host.Glyphs));
            try
            {
                await Task.Run(() => node.Prepare(config));
                LabelNodeOutputs outputs = await node.ExecuteAsync(new LabelNodeInputs(gray, job, cycle, color));
                ShowOutputs(outputs);
                Session.ShowReport(outputs.Report);
                TrialText = $"执行完成：{VerdictPresentation.ToText(outputs.Verdict)}，{outputs.Report.ElapsedMs:F0} ms" + (outputs.ChecksComplete ? "" : "（注意：有检查未完成，见“检查完整”）");
                TrialTone = VerdictPresentation.ToTone(outputs.Verdict);
            }
            catch (NodeFaultException ex)
            {
                TrialText = $"节点故障 [{ex.Code}]：{ex.Message}";
                TrialTone = Tone.Error;
            }
        }
    }

    private void ShowOutputs(LabelNodeOutputs o)
    {
        foreach (PortRow p in Outputs)
        {
            switch (p.Key)
            {
                case NodePorts.Verdict:
                    p.Value = VerdictPresentation.ToText(o.Verdict);
                    p.Tone = VerdictPresentation.ToTone(o.Verdict);
                    break;
                case NodePorts.ChecksComplete:
                    p.Value = o.ChecksComplete ? "true" : "false：" + string.Join("；", o.IncompleteChecks.Take(4));
                    p.Tone = o.ChecksComplete ? Tone.Ok : Tone.Error;
                    break;
                case NodePorts.ImagingProblems:
                    p.Value = o.ImagingProblems.Count == 0 ? "（无）" : string.Join("，", o.ImagingProblems);
                    p.Tone = o.ImagingProblems.Count == 0 ? Tone.Neutral : Tone.Imaging;
                    break;
                case NodePorts.Readings:
                    p.Value = o.Readings.Count == 0 ? "（无）" : string.Join("；", o.Readings.Select(kv => $"{kv.Key}: {string.Join(" | ", kv.Value)}"));
                    break;
                case NodePorts.Report:
                    p.Value = $"{o.Report.Zones.Count} 个区域 · {o.Report.Findings.Count + o.Report.Zones.Sum(z => z.Findings.Count)} 条发现 · 旋转 {o.Report.Rotation}° · 纠偏 {o.Report.Skew:F1}°";
                    break;
                case NodePorts.ConfigDigest:
                    p.Value = ResourceDigest.Short(o.ConfigDigest);
                    break;
                default:
                    p.Value = o.Get(p.Key)?.ToString() ?? "";
                    break;
            }
        }
    }
}
