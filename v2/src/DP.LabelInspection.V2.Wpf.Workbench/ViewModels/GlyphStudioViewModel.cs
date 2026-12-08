using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DP.LabelInspection.V2.Engines;
using DP.LabelInspection.V2.Glyphs;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Wpf.Controls;
using DP.LabelInspection.V2.Wpf.Controls.Mvvm;
using DP.LabelInspection.V2.Wpf.Workbench.Imaging;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

/// <summary>字库列表一项。</summary>
public sealed record LibraryEntry(string Id, string Name, int Revision, string Meta);

/// <summary>版本历史一项。</summary>
public sealed record RevisionEntry(string Revision, string Date, string Note, Tone Tone);

/// <summary>字符身份来源。</summary>
public enum EIdentitySource
{
    Recognition,
    Expected,
    Manual,
}

/// <summary>
/// 字库制作：选字库（或新建）→ 加入多张良品 → 选文字区域与字符身份来源 → 自动切字配对 → 逐字审阅（新增 / 替换 / 保留 / 删除）
/// → 试比对 → 发布为新修订（旧修订只读保留，配方固定引用某一修订）。
/// </summary>
public sealed class GlyphStudioViewModel : ObservableObject
{
    private readonly EditorSession _session;
    private readonly List<(string Name, GrayImage Image)> _sampleImages = new();
    private LibraryEntry? _selectedLibrary;
    private GlyphLibrary? _base;
    private GlyphDraft _draft = new(null);
    private ZoneItem? _zone;
    private Option<EIdentitySource> _source;
    private string _manualText = "";
    private SampleItem? _selectedSample;
    private TileItem? _selectedChar;
    private string _analysisMessage = "加入良品样张并选择文字区域后自动切字。";
    private Tone _analysisTone = Tone.Neutral;
    private BitmapSource? _zoneImage;
    private BitmapSource? _refImage;
    private BitmapSource? _candImage;
    private BitmapSource? _diffImage;
    private string _detailTitle = "";
    private string _detailState = "";
    private Tone _detailTone;
    private string _detailText = "";
    private string _newId = "";
    private string _libraryName = "";
    private bool _bindAfterPublish = true;
    private int _tab;
    private string _testMessage = "选择一张图（可以是 NG 样张），用当前草稿逐字比对。";
    private string _pendingText = "";

    public GlyphStudioViewModel(EditorSession session)
    {
        _session = session;
        SourceOptions = new[]
        {
            new Option<EIdentitySource>(EIdentitySource.Recognition, "识别结果"),
            new Option<EIdentitySource>(EIdentitySource.Expected, "固定期望值"),
            new Option<EIdentitySource>(EIdentitySource.Manual, "手动输入"),
        };
        _source = SourceOptions[0];

        RefreshLibrariesCommand = new RelayCommand(RefreshLibraries);
        CreateLibraryCommand = new RelayCommand(CreateLibrary, () => _newId.Trim().Length > 0);
        AddSamplesCommand = new AsyncRelayCommand(AddSamplesAsync, _session.ShowError);
        UseCurrentImageCommand = new AsyncRelayCommand(UseCurrentImageAsync, _session.ShowError, () => _session.Gray != null);
        RemoveSampleCommand = new AsyncRelayCommand(RemoveSampleAsync, _session.ShowError, () => _selectedSample != null);
        ReanalyzeCommand = new AsyncRelayCommand(AnalyzeAsync, _session.ShowError);
        AcceptCommand = new RelayCommand(() => Decide(EGlyphDecision.Accept), () => SelectedCharKey != null && _draft.Candidates.ContainsKey(SelectedCharKey));
        KeepCommand = new RelayCommand(() => Decide(EGlyphDecision.Keep), () => SelectedCharKey != null);
        RemoveCharCommand = new RelayCommand(() => Decide(EGlyphDecision.Remove), () => SelectedCharKey != null && _base?.Find(SelectedCharKey) != null);
        TestCommand = new AsyncRelayCommand(TestAsync, _session.ShowError);
        PublishCommand = new RelayCommand(Publish, CanPublish);

        _session.RecipeReplaced += (_, _) => RefreshZones();
        _session.Zones.CollectionChanged += (_, _) => RefreshZones();
        RefreshZones();
        RefreshLibraries();
    }

    // ---------------- 集合 ----------------

    public ObservableCollection<LibraryEntry> Libraries { get; } = new();

    public ObservableCollection<RevisionEntry> Revisions { get; } = new();

    public ObservableCollection<ZoneItem> TextZones { get; } = new();

    public BulkObservableCollection<SampleItem> Samples { get; } = new();

    public BulkObservableCollection<TileItem> Segments { get; } = new();

    public BulkObservableCollection<OverlayItem> SegmentOverlays { get; } = new();

    public BulkObservableCollection<TileItem> Glyphs { get; } = new();

    public BulkObservableCollection<MetricItem> TestRows { get; } = new();

    public IReadOnlyList<Option<EIdentitySource>> SourceOptions { get; }

    // ---------------- 命令 ----------------

    public ICommand RefreshLibrariesCommand { get; }

    public ICommand CreateLibraryCommand { get; }

    public ICommand AddSamplesCommand { get; }

    public ICommand UseCurrentImageCommand { get; }

    public ICommand RemoveSampleCommand { get; }

    public ICommand ReanalyzeCommand { get; }

    public ICommand AcceptCommand { get; }

    public ICommand KeepCommand { get; }

    public ICommand RemoveCharCommand { get; }

    public ICommand TestCommand { get; }

    public ICommand PublishCommand { get; }

    // ---------------- 字库 ----------------

    public LibraryEntry? SelectedLibrary
    {
        get { return _selectedLibrary; }
        set
        {
            if (Set(ref _selectedLibrary, value))
            {
                LoadLibrary();
            }
        }
    }

    public string NewId
    {
        get { return _newId; }
        set { Set(ref _newId, value); }
    }

    public string LibraryName
    {
        get { return _libraryName; }
        set { Set(ref _libraryName, value); }
    }

    public string LibraryHeader
    {
        get { return _selectedLibrary == null ? "未选择字库" : $"{_selectedLibrary.Id} · r{_draft.BaseRevision}"; }
    }

    public string PublishText
    {
        get { return $"发布为 r{_draft.BaseRevision + 1}"; }
    }

    public string LibraryMeta
    {
        get
        {
            if (_selectedLibrary == null)
            {
                return "";
            }

            int refs = _session.Recipe.Zones.Count(z => z.Options.GlyphLibraryId == _selectedLibrary.Id);
            string used = refs == 0 ? "当前配方未引用" : $"当前配方 {refs} 个区域引用 " + string.Join("、", _session.Recipe.Zones.Where(z => z.Options.GlyphLibraryId == _selectedLibrary.Id).Select(z => "r" + z.Options.GlyphLibraryRevision).Distinct());
            return $"{_base?.Glyphs.Count ?? 0} 个字符 · {used}";
        }
    }

    public bool BindAfterPublish
    {
        get { return _bindAfterPublish; }
        set { Set(ref _bindAfterPublish, value); }
    }

    public string GlyphDirectory
    {
        get { return _session.Host.Glyphs.Directory; }
    }

    // ---------------- 采集 ----------------

    public int Tab
    {
        get { return _tab; }
        set { Set(ref _tab, value); }
    }

    public ZoneItem? Zone
    {
        get { return _zone; }
        set
        {
            if (Set(ref _zone, value))
            {
                _ = AnalyzeSafeAsync();
            }
        }
    }

    public Option<EIdentitySource> Source
    {
        get { return _source; }
        set
        {
            if (value != null && Set(ref _source, value))
            {
                Raise(nameof(IsManual));
                _ = AnalyzeSafeAsync();
            }
        }
    }

    public bool IsManual
    {
        get { return _source.Value == EIdentitySource.Manual; }
    }

    /// <summary>手动输入的文字（多行按行对应；空白不计）。</summary>
    public string ManualText
    {
        get { return _manualText; }
        set { Set(ref _manualText, value); }
    }

    public SampleItem? SelectedSample
    {
        get { return _selectedSample; }
        set
        {
            if (Set(ref _selectedSample, value))
            {
                ShowZoneImage();
            }
        }
    }

    public string AnalysisMessage
    {
        get { return _analysisMessage; }
        private set { Set(ref _analysisMessage, value); }
    }

    public Tone AnalysisTone
    {
        get { return _analysisTone; }
        private set { Set(ref _analysisTone, value); }
    }

    public BitmapSource? ZoneImage
    {
        get { return _zoneImage; }
        private set { Set(ref _zoneImage, value); }
    }

    public string PendingText
    {
        get { return _pendingText; }
        private set { Set(ref _pendingText, value); }
    }

    // ---------------- 字符详情 ----------------

    public TileItem? SelectedChar
    {
        get { return _selectedChar; }
        set
        {
            if (Set(ref _selectedChar, value))
            {
                ShowDetail();
            }
        }
    }

    /// <summary>点选切字结果中的一块：跳到右侧字库草稿中的同一字符。</summary>
    public TileItem? SelectedSegment
    {
        get { return null; }
        set
        {
            if (value?.Tag is string ch && Glyphs.FirstOrDefault(t => (string?)t.Tag == ch) is TileItem t)
            {
                SelectedChar = t;
            }
        }
    }

    private string? SelectedCharKey
    {
        get { return _selectedChar?.Tag as string; }
    }

    public BitmapSource? ReferenceImage
    {
        get { return _refImage; }
        private set { Set(ref _refImage, value); }
    }

    public BitmapSource? CandidateImage
    {
        get { return _candImage; }
        private set { Set(ref _candImage, value); }
    }

    public BitmapSource? DifferenceImage
    {
        get { return _diffImage; }
        private set { Set(ref _diffImage, value); }
    }

    public string DetailTitle
    {
        get { return _detailTitle; }
        private set { Set(ref _detailTitle, value); }
    }

    public string DetailState
    {
        get { return _detailState; }
        private set { Set(ref _detailState, value); }
    }

    public Tone DetailTone
    {
        get { return _detailTone; }
        private set { Set(ref _detailTone, value); }
    }

    public string DetailText
    {
        get { return _detailText; }
        private set { Set(ref _detailText, value); }
    }

    public string TestMessage
    {
        get { return _testMessage; }
        private set { Set(ref _testMessage, value); }
    }

    // ================= 实现 =================

    private GlyphLibraryStore Store
    {
        get { return _session.Host.Glyphs; }
    }

    private GradeThresholds Thresholds
    {
        get { return _session.Recipe.Grading.GlyphDifference; }
    }

    private void RefreshZones()
    {
        ZoneItem? keep = _zone;
        TextZones.Clear();
        foreach (ZoneItem z in _session.Zones.Where(z => z.Kind == EZoneKind.Text))
        {
            TextZones.Add(z);
        }

        _zone = keep != null && TextZones.Contains(keep) ? keep : _session.SelectedZone is { Kind: EZoneKind.Text } sel ? sel : TextZones.FirstOrDefault();
        Raise(nameof(Zone));
    }

    /// <summary>进入页面时调用：跟随工作台当前选中的文字区域和它绑定的字库。</summary>
    public void Activate()
    {
        RefreshZones();
        if (_session.SelectedZone is { Kind: EZoneKind.Text } z)
        {
            Zone = z;
            if (z.Model.Options.GlyphLibraryId is string id && Libraries.FirstOrDefault(l => l.Id == id) is LibraryEntry e && e != _selectedLibrary)
            {
                SelectedLibrary = e;
            }
        }

        Raise(nameof(LibraryMeta));
    }

    private void RefreshLibraries()
    {
        string? keep = _selectedLibrary?.Id;
        Libraries.Clear();
        foreach ((string id, string name, int rev) in Store.List().OrderBy(l => l.Id, StringComparer.OrdinalIgnoreCase))
        {
            int count = Store.Get(id, rev)?.Glyphs.Count ?? 0;
            Libraries.Add(new LibraryEntry(id, name, rev, $"r{rev} · {count} 字"));
        }

        _selectedLibrary = Libraries.FirstOrDefault(l => l.Id == keep) ?? Libraries.FirstOrDefault();
        Raise(nameof(SelectedLibrary));
        LoadLibrary();
    }

    private void CreateLibrary()
    {
        string id = new string(NewId.Trim().Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray());
        if (Libraries.Any(l => l.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
        {
            _session.Dialogs.ShowInfo($"字库 {id} 已存在");
            return;
        }

        var entry = new LibraryEntry(id, id, 0, "新建（未发布）");
        Libraries.Add(entry);
        NewId = "";
        SelectedLibrary = entry;
    }

    private void LoadLibrary()
    {
        _base = _selectedLibrary == null || _selectedLibrary.Revision == 0 ? null : Store.Get(_selectedLibrary.Id, _selectedLibrary.Revision);
        LibraryName = _base?.Name ?? _selectedLibrary?.Id ?? "";
        LoadRevisions();
        _ = AnalyzeSafeAsync();
        RaiseMany(nameof(LibraryHeader), nameof(LibraryMeta), nameof(PublishText));
    }

    private void LoadRevisions()
    {
        Revisions.Clear();
        if (_selectedLibrary == null)
        {
            return;
        }

        if (_selectedLibrary.Revision == 0)
        {
            Revisions.Add(new RevisionEntry("r1", "草稿", "新建字库，发布后生成 r1", Tone.Review));
            return;
        }

        Revisions.Add(new RevisionEntry($"r{_selectedLibrary.Revision + 1}", "草稿", "发布后生成", Tone.Review));
        List<int> revs = Store.Revisions(_selectedLibrary.Id).OrderByDescending(r => r).ToList();
        for (int i = 0; i < revs.Count; i++)
        {
            GlyphLibrary? lib = Store.Get(_selectedLibrary.Id, revs[i]);
            GlyphLibrary? prev = i + 1 < revs.Count ? Store.Get(_selectedLibrary.Id, revs[i + 1]) : null;
            if (lib == null)
            {
                continue;
            }

            Revisions.Add(new RevisionEntry($"r{lib.Revision}", lib.CreatedAt.ToString("MM-dd HH:mm"), DescribeChange(prev, lib), i == 0 ? Tone.Ok : Tone.Neutral));
        }
    }

    private static string DescribeChange(GlyphLibrary? prev, GlyphLibrary lib)
    {
        if (prev == null)
        {
            return $"初版 {lib.Glyphs.Count} 字";
        }

        var before = prev.Glyphs.ToDictionary(g => g.Char, g => g.Image, StringComparer.Ordinal);
        var after = lib.Glyphs.ToDictionary(g => g.Char, g => g.Image, StringComparer.Ordinal);
        string added = string.Join(" ", after.Keys.Where(k => !before.ContainsKey(k)));
        string replaced = string.Join(" ", after.Where(kv => before.TryGetValue(kv.Key, out string? old) && old != kv.Value).Select(kv => kv.Key));
        string removed = string.Join(" ", before.Keys.Where(k => !after.ContainsKey(k)));
        var sb = new StringBuilder();
        if (added.Length > 0)
        {
            sb.Append("新增 ").Append(added).Append("  ");
        }

        if (replaced.Length > 0)
        {
            sb.Append("替换 ").Append(replaced).Append("  ");
        }

        if (removed.Length > 0)
        {
            sb.Append("删除 ").Append(removed);
        }

        return sb.Length == 0 ? "无变化" : sb.ToString().Trim();
    }

    private async Task AddSamplesAsync()
    {
        string[] files = _session.Dialogs.PickImages("选择良品样张（同一版式，可多选）");
        if (files.Length == 0)
        {
            return;
        }

        Func<string, GrayImage> load = _session.CreateRecipeLoader();
        List<(string, GrayImage)> loaded = await Task.Run(() => files.Select(f => (Path.GetFileName(f), load(f))).ToList());
        _sampleImages.AddRange(loaded);
        await AnalyzeAsync();
    }

    private async Task UseCurrentImageAsync()
    {
        if (_session.Gray == null)
        {
            return;
        }

        string name = _session.ImageName.Length > 0 ? _session.ImageName : "当前图像";
        if (!_sampleImages.Any(s => ReferenceEquals(s.Image, _session.Gray)))
        {
            _sampleImages.Add((name, _session.Gray));
        }

        await AnalyzeAsync();
    }

    private async Task RemoveSampleAsync()
    {
        if (_selectedSample?.Tag is int i && i >= 0 && i < _sampleImages.Count)
        {
            _sampleImages.RemoveAt(i);
            await AnalyzeAsync();
        }
    }

    private async Task AnalyzeSafeAsync()
    {
        try
        {
            await AnalyzeAsync();
        }
        catch (Exception ex)
        {
            AnalysisMessage = "分析失败：" + ex.Message;
            AnalysisTone = Tone.Error;
        }
    }

    /// <summary>取某张样张的字符身份文字。</summary>
    private string? IdentityText(GrayImage image, ZoneItem zone, ITextRecognizer? recognizer)
    {
        switch (_source.Value)
        {
            case EIdentitySource.Expected:
                return zone.Model.Content.Expected;
            case EIdentitySource.Manual:
                return ManualText;
            default:
                if (recognizer == null)
                {
                    return null;
                }

                ImageRect rect = zone.Model.Rect.ClampTo(image.Width, image.Height);
                var sb = new StringBuilder();
                foreach (ImageRect line in Inspection.TextLineSplitter.Split(image, rect, zone.MultiLine))
                {
                    sb.Append(recognizer.Recognize(image.Crop(line), System.Threading.CancellationToken.None).Text).Append('\n');
                }

                return sb.ToString();
        }
    }

    /// <summary>重新切字配对，重建草稿（保留已做的逐字决定无意义：样张变了，候选也变了）。</summary>
    private async Task AnalyzeAsync()
    {
        _draft = new GlyphDraft(_base, Thresholds.A);
        ZoneItem? zone = _zone;
        var samples = _sampleImages.ToList();
        ITextRecognizer? recognizer = _source.Value == EIdentitySource.Recognition ? _session.Host.CreateEngines().TextRecognizer : null;
        var items = new List<SampleItem>();
        var problems = new List<string>();
        if (zone != null && samples.Count > 0)
        {
            if (_source.Value == EIdentitySource.Recognition && recognizer == null)
            {
                problems.Add("文字识别模型未加载：请在“引擎”页加载，或改用固定期望值/手动输入");
            }

            List<(GlyphSample Sample, string Name)> analyzed = await Task.Run(() => samples.Select((s, i) =>
            {
                string? text = IdentityText(s.Image, zone, recognizer);
                return (GlyphSample.Analyze(s.Image, zone.Model.Rect, zone.MultiLine, text, s.Name), s.Name);
            }).ToList());
            for (int i = 0; i < analyzed.Count; i++)
            {
                GlyphSample g = analyzed[i].Sample;
                string state;
                Tone tone;
                if (g.IsMatched)
                {
                    _draft.AddSample(g);
                    state = "已配对";
                    tone = Tone.Ok;
                }
                else
                {
                    state = "未配对";
                    tone = Tone.Ng;
                    problems.Add($"{g.Name}：{g.Message}");
                }

                items.Add(new SampleItem { Name = g.Name, Note = string.Join("", g.Identities), State = state, Tone = tone, Tag = i, Thumbnail = BitmapIO.Thumbnail(samples[i].Image) });
            }
        }
        else if (samples.Count > 0)
        {
            items.AddRange(samples.Select((s, i) => new SampleItem { Name = s.Name, Note = "", Tag = i, Thumbnail = BitmapIO.Thumbnail(s.Image) }));
        }

        Samples.ReplaceAll(items);
        if (zone == null)
        {
            AnalysisMessage = "工作台里还没有文字区域：先在工作台画一个文字区域（或自动分区）。";
            AnalysisTone = Tone.Review;
        }
        else if (samples.Count == 0)
        {
            AnalysisMessage = "加入良品样张（可多张），或直接用工作台当前图像。";
            AnalysisTone = Tone.Neutral;
        }
        else if (problems.Count > 0)
        {
            AnalysisMessage = string.Join("\n", problems);
            AnalysisTone = Tone.Review;
        }
        else
        {
            AnalysisMessage = $"{_draft.Samples.Count} 张样张全部配对，共 {_draft.Candidates.Count} 个不同字符。";
            AnalysisTone = Tone.Ok;
        }

        _selectedSample = Samples.FirstOrDefault();
        Raise(nameof(SelectedSample));
        ShowZoneImage();
        RefreshGlyphs();
    }

    private void ShowZoneImage()
    {
        int index = _selectedSample?.Tag is int i ? i : -1;
        if (_zone == null || index < 0 || index >= _sampleImages.Count)
        {
            ZoneImage = null;
            Segments.ReplaceAll(Array.Empty<TileItem>());
            SegmentOverlays.ReplaceAll(Array.Empty<OverlayItem>());
            return;
        }

        GrayImage img = _sampleImages[index].Image;
        ImageRect zr = _zone.Model.Rect.ClampTo(img.Width, img.Height);
        if (zr.IsEmpty)
        {
            ZoneImage = null;
            return;
        }

        ZoneImage = BitmapIO.Crop(img, zr);
        GlyphSample? s = _draft.Samples.FirstOrDefault(x => x.Name == _sampleImages[index].Name)
                         ?? GlyphSample.Analyze(img, zr, _zone.MultiLine, null, _sampleImages[index].Name);
        var tiles = new List<TileItem>();
        var overlays = new List<OverlayItem>();
        for (int k = 0; k < s.Segments.Count; k++)
        {
            string id = k < s.Identities.Count ? s.Identities[k] : "?";
            Tone tone = !s.IsMatched ? Tone.Ng : StateTone(id);
            ImageRect r = s.Segments[k].Rect;
            overlays.Add(new OverlayItem { X = r.X - zr.X, Y = r.Y - zr.Y, Width = r.Width, Height = r.Height, Tone = tone, Label = id });
            tiles.Add(new TileItem { Text = id, Tone = tone, ToolTip = $"第 {k + 1} 块 → “{id}”", Tag = id });
        }

        Segments.ReplaceAll(tiles);
        SegmentOverlays.ReplaceAll(overlays);
    }

    private Tone StateTone(string ch)
    {
        if (!_draft.Candidates.TryGetValue(ch, out GlyphCandidate? c))
        {
            return Tone.Neutral;
        }

        return c.State switch
        {
            EGlyphCandidateState.New => Tone.Accent,
            EGlyphCandidateState.Changed => Tone.Review,
            _ => Tone.Ok,
        };
    }

    private void RefreshGlyphs()
    {
        string? keep = SelectedCharKey;
        var tiles = new List<TileItem>();
        foreach (string ch in _draft.Characters)
        {
            EGlyphDecision d = _draft.DecisionFor(ch);
            bool inBase = _base?.Find(ch) != null;
            Tone tone = d switch
            {
                EGlyphDecision.Accept when !inBase => Tone.Ok,
                EGlyphDecision.Accept => Tone.Review,
                EGlyphDecision.Remove => Tone.Ng,
                _ => Tone.Neutral,
            };
            Tone badge = _draft.Candidates.TryGetValue(ch, out GlyphCandidate? c) ? StateTone(ch) : Tone.Neutral;
            GrayImage? eff = _draft.EffectiveReference(ch) ?? (_base?.Find(ch) is GlyphReference gr ? ImageOps.DecodeReference(gr.Image) : null);
            tiles.Add(new TileItem
            {
                Text = eff == null ? ch : "",
                Image = eff == null ? null : BitmapIO.ToBitmap(eff),
                Tone = tone,
                Badge = badge == Tone.Ok ? Tone.Neutral : badge,
                ToolTip = $"“{ch}”" + (c != null ? $" · 采集 {c.Occurrences} 次" : "") + (d != EGlyphDecision.Keep ? $" · 待{(d == EGlyphDecision.Remove ? "删除" : inBase ? "替换" : "新增")}" : ""),
                Tag = ch,
            });
        }

        Glyphs.ReplaceAll(tiles);
        (int a, int r, int rm) = _draft.PendingChanges();
        PendingText = $"新增 {a} · 替换 {r} · 删除 {rm} · 共 {_draft.Characters.Count} 字";
        _selectedChar = Glyphs.FirstOrDefault(t => (string?)t.Tag == keep) ?? Glyphs.FirstOrDefault(t => _draft.Candidates.TryGetValue((string)t.Tag!, out GlyphCandidate? x) && x.State != EGlyphCandidateState.Same) ?? Glyphs.FirstOrDefault();
        Raise(nameof(SelectedChar));
        ShowDetail();
    }

    private void ShowDetail()
    {
        string? ch = SelectedCharKey;
        if (ch == null)
        {
            DetailTitle = "";
            DetailState = "";
            DetailText = "选择右侧的字符查看详情。";
            ReferenceImage = CandidateImage = DifferenceImage = null;
            return;
        }

        GlyphReference? baseRef = _base?.Find(ch);
        GrayImage? refImg = baseRef == null ? null : ImageOps.DecodeReference(baseRef.Image);
        _draft.Candidates.TryGetValue(ch, out GlyphCandidate? cand);
        ReferenceImage = refImg == null ? null : BitmapIO.ToBitmap(refImg);
        CandidateImage = cand == null ? null : BitmapIO.ToBitmap(cand.Patch);
        DifferenceImage = refImg != null && cand != null ? BitmapIO.Difference(refImg, cand.Patch) : null;
        DetailTitle = $"字符 “{ch}”";
        EGlyphDecision d = _draft.DecisionFor(ch);
        (DetailState, DetailTone) = (cand?.State, d) switch
        {
            (_, EGlyphDecision.Remove) => ("待删除", Tone.Ng),
            (EGlyphCandidateState.New, EGlyphDecision.Accept) => ("新增", Tone.Ok),
            (EGlyphCandidateState.New, _) => ("新字符 · 不加入", Tone.Neutral),
            (EGlyphCandidateState.Changed, EGlyphDecision.Accept) => ("将替换", Tone.Review),
            (EGlyphCandidateState.Changed, _) => ("与参考不同 · 待确认", Tone.Review),
            (EGlyphCandidateState.Same, _) => ("一致", Tone.Ok),
            _ => ("仅字库中有", Tone.Neutral),
        };
        var lines = new List<string>();
        if (cand != null)
        {
            if (cand.State != EGlyphCandidateState.New)
            {
                string g = ((EGrade)(int)Thresholds.Discrete(cand.DifferenceFromReference)).ToString();
                lines.Add($"与参考差异 {cand.DifferenceFromReference:P1}（相当于 {g} 级；一致阈值 {Thresholds.A:P0}）");
            }

            lines.Add($"采集 {cand.Occurrences} 次，样张之间最大差异 {cand.WorstSpread:P1}" + (cand.WorstSpread > Thresholds.B ? "（良品之间不一致，建议检查样张）" : ""));
            lines.Add($"尺寸 {cand.Patch.Width}×{cand.Patch.Height} px · 来源 {cand.Source}");
        }
        else
        {
            lines.Add("本次样张里没有这个字符；保留字库原参考。");
        }

        if (baseRef != null)
        {
            lines.Add($"字库参考来源：{baseRef.Source ?? "未知"}");
        }

        DetailText = string.Join("\n", lines);
    }

    private void Decide(EGlyphDecision decision)
    {
        if (SelectedCharKey is string ch)
        {
            _draft.SetDecision(ch, decision);
            RefreshGlyphs();
        }
    }

    private bool CanPublish()
    {
        if (_selectedLibrary == null)
        {
            return false;
        }

        (int a, int r, int rm) = _draft.PendingChanges();
        return a + r + rm > 0;
    }

    private void Publish()
    {
        if (_selectedLibrary == null)
        {
            return;
        }

        (List<GlyphReference> glyphs, List<string> remove) = _draft.BuildPublish();
        GlyphLibrary lib = Store.Publish(_selectedLibrary.Id, LibraryName, _draft.BaseRevision, glyphs, remove);
        string bound = "";
        if (BindAfterPublish && _zone != null)
        {
            _zone.SetGlyphBinding(lib.Id, lib.Revision);
            _session.InvalidateInspector();
            bound = $"，区域 {_zone.Name} 已改为引用 r{lib.Revision}";
        }

        _session.Status = $"字库 {lib.Id} 已发布 r{lib.Revision}（{lib.Glyphs.Count} 字）{bound}";
        RefreshLibraries();
    }

    private async Task TestAsync()
    {
        string? path = _session.Dialogs.PickImage("选择试比对图像");
        if (path == null || _zone == null)
        {
            if (_zone == null)
            {
                TestMessage = "没有文字区域。";
            }

            return;
        }

        ZoneItem zone = _zone;
        ITextRecognizer? recognizer = _source.Value == EIdentitySource.Recognition ? _session.Host.CreateEngines().TextRecognizer : null;
        GlyphDraft draft = _draft;
        GradeThresholds t = Thresholds;
        Func<string, GrayImage> load = _session.CreateRecipeLoader();
        (IReadOnlyList<(string Char, double Difference, ImageRect Rect)> rows, string msg) = await Task.Run(() =>
        {
            GrayImage img = load(path);
            string? text = IdentityText(img, zone, recognizer);
            GlyphSample s = GlyphSample.Analyze(img, zone.Model.Rect, zone.MultiLine, text, Path.GetFileName(path));
            IReadOnlyList<(string, double, ImageRect)> r = draft.Compare(s, out string m);
            return (r, m);
        });
        TestRows.ReplaceAll(rows.Select(r =>
        {
            if (double.IsNaN(r.Difference))
            {
                return new MetricItem { Name = r.Char, ValueText = "缺字", Fraction = 1, Grade = "—", Tone = Tone.Error };
            }

            var g = (EGrade)(int)Thresholds.Discrete(r.Difference);
            return new MetricItem { Name = r.Char, ValueText = $"{r.Difference:P0}", Fraction = Math.Min(1, r.Difference / Math.Max(1e-6, t.D)), Grade = g.ToString(), Tone = VerdictPresentation.GradeTone(g) };
        }));
        int bad = rows.Count(r => double.IsNaN(r.Difference) || t.Discrete(r.Difference) <= 1);
        TestMessage = $"{Path.GetFileName(path)}：{msg}" + (rows.Count > 0 ? $"，{bad} 个字低于 C 级（D 级下限 {t.D:P0} 处为满格）" : "");
    }
}
