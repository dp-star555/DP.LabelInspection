using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Inspection;
using DP.LabelInspection.V2.Quality;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;
using DP.LabelInspection.V2.Review;
using DP.LabelInspection.V2.Wpf.Controls;
using DP.LabelInspection.V2.Wpf.Controls.Mvvm;
using DP.LabelInspection.V2.Wpf.Workbench.Imaging;
using DP.LabelInspection.V2.Zones;

namespace DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

/// <summary>复核列表的筛选。</summary>
public enum EReviewFilter
{
    Pending,
    ConfirmedOk,
    ConfirmedNg,
    Discarded,
    All,
}

/// <summary>复核列表一行。</summary>
public sealed class ReviewCaseRow : ObservableObject
{
    public ReviewCaseRow(ReviewCase c)
    {
        Case = c;
    }

    public ReviewCase Case { get; }

    public string Title
    {
        get { return $"{Case.CreatedAt:MM-dd HH:mm:ss}  {Case.Source}"; }
    }

    public string FileName
    {
        get { return Case.OriginalPath != null ? Path.GetFileName(Case.OriginalPath) : Case.ImageFile; }
    }

    public string Summary
    {
        get { return Case.Reasons.Count == 0 ? "" : Case.Reasons[0].Message + (Case.Reasons.Count > 1 ? $"（等 {Case.Reasons.Count} 条）" : ""); }
    }

    public string VerdictText
    {
        get { return VerdictPresentation.ToText(Case.Verdict); }
    }

    public Tone VerdictTone
    {
        get { return VerdictPresentation.ToTone(Case.Verdict); }
    }

    public string DecisionText
    {
        get { return ReviewViewModel.DecisionText(Case.Decision); }
    }

    public Tone DecisionTone
    {
        get { return ReviewViewModel.DecisionTone(Case.Decision); }
    }

    public void Refresh()
    {
        RaiseMany(nameof(DecisionText), nameof(DecisionTone));
    }
}

/// <summary>一条原因。</summary>
public sealed class ReasonRow
{
    public string Zone { get; init; } = "";

    public string Message { get; init; } = "";

    public string VerdictText { get; init; } = "";

    public Tone Tone { get; init; }
}

/// <summary>回归结果一行。</summary>
public sealed class RegressionRowItem
{
    public string Name { get; init; } = "";

    public string Expected { get; init; } = "";

    public string Actual { get; init; } = "";

    public string OutcomeText { get; init; } = "";

    public Tone Tone { get; init; }

    public string Message { get; init; } = "";

    public ReviewCase? Case { get; init; }
}

/// <summary>阈值建议一行。</summary>
public sealed class SuggestionRow : ObservableObject
{
    private bool _applied;

    public SuggestionRow(ThresholdSuggestion s)
    {
        Suggestion = s;
    }

    public ThresholdSuggestion Suggestion { get; }

    public string Name
    {
        get { return $"{Suggestion.Entry.Group} · {Suggestion.Entry.Name}"; }
    }

    public string CurrentText
    {
        get { return ReviewViewModel.Format(Suggestion.Current); }
    }

    public string SuggestedText
    {
        get { return ReviewViewModel.Format(Suggestion.Suggested); }
    }

    public string Effect
    {
        get
        {
            string s = $"可纠正 {Suggestion.OkCasesFixed} 张误判";
            return Suggestion.HasConflict ? s + $"，但会放过 {Suggestion.NgCasesReleased} 张确认不良" : s;
        }
    }

    public string Explanation
    {
        get { return Suggestion.Explanation; }
    }

    public Tone Tone
    {
        get { return _applied ? Tone.Ok : Suggestion.HasConflict ? Tone.Ng : Tone.Review; }
    }

    public bool Applied
    {
        get { return _applied; }
        set
        {
            Set(ref _applied, value);
            Raise(nameof(Tone));
        }
    }
}

/// <summary>
/// 复核页：处理“复核”样本（人工确认良品/不良/舍弃），确认过的样本组成样本库；
/// 改了配方或阈值后用样本库回归，统计误判与漏检，并给出放宽阈值的建议（会放过不良品的建议标红）。
/// 默认打开工作台自己的复核目录，也可以打开节点在产线上采集的复核目录（格式相同）。
/// </summary>
public sealed class ReviewViewModel : ObservableObject
{
    private readonly EditorSession _session;
    private ReviewStore _store;
    private Option<EReviewFilter> _selectedFilter;
    private ReviewCaseRow? _selected;
    private BitmapSource? _image;
    private string _note = "";
    private string _imageInfo = "";
    private int _fitToken;
    private string _regressionSummary = "";
    private Tone _regressionTone = Tone.Neutral;
    private int _tab;
    private CancellationTokenSource? _cts;
    private IReadOnlyList<RegressionRow> _lastRows = Array.Empty<RegressionRow>();
    private int _loadToken;

    public ReviewViewModel(EditorSession session)
    {
        _session = session;
        _store = session.Reviews;
        Filters = new[]
        {
            new Option<EReviewFilter>(EReviewFilter.Pending, "待复核"),
            new Option<EReviewFilter>(EReviewFilter.ConfirmedOk, "确认良品"),
            new Option<EReviewFilter>(EReviewFilter.ConfirmedNg, "确认不良"),
            new Option<EReviewFilter>(EReviewFilter.Discarded, "已舍弃"),
            new Option<EReviewFilter>(EReviewFilter.All, "全部"),
        };
        _selectedFilter = Filters[0];

        RefreshCommand = new RelayCommand(Reload);
        OpenFolderCommand = new RelayCommand(OpenFolder);
        UseWorkbenchFolderCommand = new RelayCommand(() => SetStore(_session.Reviews));
        ConfirmOkCommand = new RelayCommand(() => Decide(EReviewDecision.ConfirmedOk), () => _selected != null);
        ConfirmNgCommand = new RelayCommand(() => Decide(EReviewDecision.ConfirmedNg), () => _selected != null);
        DiscardCommand = new RelayCommand(() => Decide(EReviewDecision.Discarded), () => _selected != null);
        ResetCommand = new RelayCommand(() => Decide(EReviewDecision.Pending), () => _selected is { Case.IsLabeled: true });
        DeleteCommand = new RelayCommand(Delete, () => _selected != null);
        OpenInWorkbenchCommand = new AsyncRelayCommand(OpenInWorkbenchAsync, _session.ShowError, () => _selected != null && !_session.IsBusy);
        RunRegressionCommand = new AsyncRelayCommand(RunRegressionAsync, _session.ShowError, () => !_session.IsBusy && LabeledCount > 0);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => _cts != null);
        ApplySuggestionCommand = new RelayCommand(p => Apply(p as SuggestionRow), p => p is SuggestionRow { Applied: false });

        _session.ReviewCaptured += (_, c) =>
        {
            if (string.Equals(Path.GetFullPath(_store.Directory), Path.GetFullPath(_session.Reviews.Directory), StringComparison.OrdinalIgnoreCase))
            {
                var row = new ReviewCaseRow(c);
                _all.Insert(0, row);
                if (Matches(row))
                {
                    Cases.Insert(0, row);
                }

                UpdateCounts();
            }
        };
        Reload();
    }

    private readonly List<ReviewCaseRow> _all = new();

    public ObservableCollection<ReviewCaseRow> Cases { get; } = new();

    public BulkObservableCollection<ReasonRow> Reasons { get; } = new();

    public BulkObservableCollection<OverlayItem> Overlays { get; } = new();

    public BulkObservableCollection<RegressionRowItem> RegressionRows { get; } = new();

    public BulkObservableCollection<SuggestionRow> Suggestions { get; } = new();

    public Option<EReviewFilter>[] Filters { get; }

    public Option<EReviewFilter> SelectedFilter
    {
        get { return _selectedFilter; }
        set
        {
            if (value != null && Set(ref _selectedFilter, value))
            {
                ApplyFilter();
            }
        }
    }

    public ReviewCaseRow? SelectedCase
    {
        get { return _selected; }
        set
        {
            if (Set(ref _selected, value))
            {
                Note = value?.Case.DecisionNote ?? "";
                _ = ShowCaseAsync(value);
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string Directory
    {
        get { return _store.Directory; }
    }

    public bool IsWorkbenchFolder
    {
        get { return string.Equals(Path.GetFullPath(_store.Directory), Path.GetFullPath(_session.Reviews.Directory), StringComparison.OrdinalIgnoreCase); }
    }

    public string Note
    {
        get { return _note; }
        set { Set(ref _note, value); }
    }

    public BitmapSource? Image
    {
        get { return _image; }
        private set { Set(ref _image, value); }
    }

    public string ImageInfo
    {
        get { return _imageInfo; }
        private set { Set(ref _imageInfo, value); }
    }

    public int FitToken
    {
        get { return _fitToken; }
        private set { Set(ref _fitToken, value); }
    }

    public int PendingCount
    {
        get { return _all.Count(r => r.Case.Decision == EReviewDecision.Pending); }
    }

    public int LabeledCount
    {
        get { return _all.Count(r => r.Case.IsLabeled); }
    }

    public string CountText
    {
        get
        {
            int ok = _all.Count(r => r.Case.Decision == EReviewDecision.ConfirmedOk);
            int ng = _all.Count(r => r.Case.Decision == EReviewDecision.ConfirmedNg);
            return $"待复核 {PendingCount} · 样本库 {ok} 良 / {ng} 不良";
        }
    }

    public int Tab
    {
        get { return _tab; }
        set { Set(ref _tab, value); }
    }

    public string RegressionSummary
    {
        get { return _regressionSummary; }
        private set { Set(ref _regressionSummary, value); }
    }

    public Tone RegressionTone
    {
        get { return _regressionTone; }
        private set { Set(ref _regressionTone, value); }
    }

    public string RecipeText
    {
        get { return $"回归使用工作台当前配方：{(_session.Recipe.Name.Length > 0 ? _session.Recipe.Name : "（未命名）")}"; }
    }

    public ICommand RefreshCommand { get; }

    public ICommand OpenFolderCommand { get; }

    public ICommand UseWorkbenchFolderCommand { get; }

    public ICommand ConfirmOkCommand { get; }

    public ICommand ConfirmNgCommand { get; }

    public ICommand DiscardCommand { get; }

    public ICommand ResetCommand { get; }

    public ICommand DeleteCommand { get; }

    public ICommand OpenInWorkbenchCommand { get; }

    public ICommand RunRegressionCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand ApplySuggestionCommand { get; }

    // ---------------- 列表 ----------------

    public void Reload()
    {
        string? keep = _selected?.Case.Id;
        IReadOnlyList<ReviewCase> cases;
        try
        {
            cases = _store.List();
        }
        catch (Exception ex)
        {
            _session.ShowError(new IOException("读取复核目录失败：" + ex.Message, ex));
            cases = Array.Empty<ReviewCase>();
        }

        _all.Clear();
        _all.AddRange(cases.Select(c => new ReviewCaseRow(c)));
        ApplyFilter();
        SelectedCase = Cases.FirstOrDefault(r => r.Case.Id == keep) ?? Cases.FirstOrDefault();
        RaiseMany(nameof(Directory), nameof(IsWorkbenchFolder), nameof(RecipeText));
    }

    private void SetStore(ReviewStore store)
    {
        _store = store;
        RegressionRows.ReplaceAll(Array.Empty<RegressionRowItem>());
        Suggestions.ReplaceAll(Array.Empty<SuggestionRow>());
        RegressionSummary = "";
        Reload();
    }

    private void OpenFolder()
    {
        string? dir = _session.Dialogs.PickFolder("选择复核目录（例如节点配置里的复核采集目录）");
        if (dir != null)
        {
            SetStore(new ReviewStore(dir));
        }
    }

    private bool Matches(ReviewCaseRow r)
    {
        return _selectedFilter.Value switch
        {
            EReviewFilter.Pending => r.Case.Decision == EReviewDecision.Pending,
            EReviewFilter.ConfirmedOk => r.Case.Decision == EReviewDecision.ConfirmedOk,
            EReviewFilter.ConfirmedNg => r.Case.Decision == EReviewDecision.ConfirmedNg,
            EReviewFilter.Discarded => r.Case.Decision == EReviewDecision.Discarded,
            _ => true,
        };
    }

    private void ApplyFilter()
    {
        ReviewCaseRow? sel = _selected;
        Cases.Clear();
        foreach (ReviewCaseRow r in _all.Where(Matches))
        {
            Cases.Add(r);
        }

        if (sel != null && Cases.Contains(sel))
        {
            SelectedCase = sel;
        }

        UpdateCounts();
    }

    private void UpdateCounts()
    {
        Filters[0].Label = $"待复核 {PendingCount}";
        Filters[1].Label = $"确认良品 {_all.Count(r => r.Case.Decision == EReviewDecision.ConfirmedOk)}";
        Filters[2].Label = $"确认不良 {_all.Count(r => r.Case.Decision == EReviewDecision.ConfirmedNg)}";
        Filters[3].Label = $"已舍弃 {_all.Count(r => r.Case.Decision == EReviewDecision.Discarded)}";
        Filters[4].Label = $"全部 {_all.Count}";
        RaiseMany(nameof(PendingCount), nameof(LabeledCount), nameof(CountText));
        CommandManager.InvalidateRequerySuggested();
    }

    // ---------------- 查看 ----------------

    private async Task ShowCaseAsync(ReviewCaseRow? row)
    {
        int token = ++_loadToken;
        Reasons.ReplaceAll(row?.Case.Reasons.Select(r => new ReasonRow
        {
            Zone = r.Zone,
            Message = r.Message,
            VerdictText = VerdictPresentation.ToText(r.Verdict),
            Tone = VerdictPresentation.ToTone(r.Verdict),
        }) ?? Array.Empty<ReasonRow>());
        Overlays.ReplaceAll(Array.Empty<OverlayItem>());
        if (row == null)
        {
            Image = null;
            ImageInfo = "";
            return;
        }

        ReviewCase c = row.Case;
        InspectionReport? report = c.Report;
        string path = _store.ImagePath(c);
        try
        {
            // 报告坐标在矫正后的图上：报告记录了矫正，就按工作台当前配方的矫正设置重做一次再叠加标记。
            (BitmapSource bmp, string info) = await Task.Run(() =>
            {
                (BitmapSource b, GrayImage g, ColorImage? col) = BitmapIO.LoadImage(path);
                if (report?.Rectification != null && report.ImageWidth > 0 && (g.Width != report.ImageWidth || g.Height != report.ImageHeight))
                {
                    (GrayImage Gray, ColorImage? Color)? r = _session.PrepareForRecipe(g, col);
                    if (r is { } ok && ok.Gray.Width == report.ImageWidth && ok.Gray.Height == report.ImageHeight)
                    {
                        return (ok.Color != null ? BitmapIO.ToBitmap(ok.Color) : BitmapIO.ToBitmap(ok.Gray), $"{g.Width}×{g.Height} · 已按当前配方矫正");
                    }

                    return (b, $"{g.Width}×{g.Height} · 矫正设置已变，标记位置可能不准");
                }

                return (b, $"{g.Width}×{g.Height}");
            });
            if (token != _loadToken)
            {
                return;
            }

            Image = bmp;
            ImageInfo = $"{row.FileName} · {info} · {c.RecipeName}";
            Overlays.ReplaceAll(BuildOverlays(report));
            FitToken++;
        }
        catch (Exception ex)
        {
            if (token == _loadToken)
            {
                Image = null;
                ImageInfo = "图像读取失败：" + ex.Message;
            }
        }
    }

    private static IEnumerable<OverlayItem> BuildOverlays(InspectionReport? report)
    {
        if (report == null)
        {
            yield break;
        }

        foreach (ZoneResult z in report.Zones.Where(z => z.Verdict != EVerdict.Pass || z.Kind != EZoneKind.Auto))
        {
            yield return new OverlayItem
            {
                X = z.Rect.X,
                Y = z.Rect.Y,
                Width = z.Rect.Width,
                Height = z.Rect.Height,
                Tone = VerdictPresentation.ToTone(z.Verdict),
                Dashed = z.Verdict == EVerdict.Pass,
                Label = $"{z.Name} {VerdictPresentation.ToText(z.Verdict)}",
            };
            foreach (Finding f in z.Findings.Where(f => f.Rect.HasValue && f.Verdict >= EVerdict.Review && f.Rect.Value != z.Rect))
            {
                yield return EditorSession.FindingMarker(f);
            }
        }

        foreach (Finding f in report.Findings.Where(f => f.Rect.HasValue && f.Verdict >= EVerdict.Review))
        {
            yield return EditorSession.FindingMarker(f);
        }
    }

    // ---------------- 判定 ----------------

    private void Decide(EReviewDecision d)
    {
        ReviewCaseRow? row = _selected;
        if (row == null)
        {
            return;
        }

        try
        {
            _store.Decide(row.Case, d, string.IsNullOrWhiteSpace(_note) ? null : _note.Trim());
        }
        catch (Exception ex)
        {
            _session.ShowError(new IOException("保存复核结果失败：" + ex.Message, ex));
            return;
        }

        row.Refresh();
        int index = Cases.IndexOf(row);
        if (!Matches(row))
        {
            Cases.Remove(row);
            SelectedCase = Cases.Count == 0 ? null : Cases[Math.Min(index, Cases.Count - 1)];
        }
        else if (index >= 0 && index + 1 < Cases.Count)
        {
            SelectedCase = Cases[index + 1];
        }

        UpdateCounts();
        _session.Status = $"已标记为“{DecisionText(d)}”";
    }

    private void Delete()
    {
        ReviewCaseRow? row = _selected;
        if (row == null || !_session.Dialogs.Confirm("删除这条复核记录及其图像？", "删除"))
        {
            return;
        }

        try
        {
            _store.Delete(row.Case);
        }
        catch (Exception ex)
        {
            _session.ShowError(ex);
            return;
        }

        int index = Cases.IndexOf(row);
        _all.Remove(row);
        Cases.Remove(row);
        SelectedCase = Cases.Count == 0 ? null : Cases[Math.Clamp(index, 0, Cases.Count - 1)];
        UpdateCounts();
    }

    private async Task OpenInWorkbenchAsync()
    {
        if (_selected == null)
        {
            return;
        }

        await _session.LoadImageAsync(_store.ImagePath(_selected.Case));
        _session.NavigateCommand.Execute("workbench");
    }

    // ---------------- 回归 ----------------

    private async Task RunRegressionAsync()
    {
        List<ReviewCase> cases = _all.Where(r => r.Case.IsLabeled).Select(r => r.Case).ToList();
        if (cases.Count == 0)
        {
            return;
        }

        InspectionRecipe recipe = _session.SnapshotRecipe();
        var inspector = new LabelInspector(_session.Host.CreateEngines());
        ReviewStore store = _store;
        _cts = new CancellationTokenSource();
        Tab = 1;
        RaiseMany(nameof(RecipeText));
        IReadOnlyList<RegressionRow> rows;
        using (_session.BeginBusy($"回归 0/{cases.Count}…"))
        {
            var progress = new Progress<int>(n => _session.Status = $"回归 {n}/{cases.Count}…");
            try
            {
                rows = await RegressionRunner.RunAsync(inspector, recipe, cases, c =>
                {
                    (_, GrayImage g, ColorImage? col) = BitmapIO.LoadImage(store.ImagePath(c));
                    return (g, col);
                }, progress, _cts.Token);
            }
            catch (OperationCanceledException)
            {
                _session.Status = "回归已取消";
                return;
            }
            finally
            {
                _cts.Dispose();
                _cts = null;
            }
        }

        _lastRows = rows;
        ShowRegression(recipe, rows);
    }

    private void ShowRegression(InspectionRecipe recipe, IReadOnlyList<RegressionRow> rows)
    {
        int Count(ERegressionOutcome o) => rows.Count(r => r.Outcome == o);
        int escape = Count(ERegressionOutcome.Escape);
        int falseReject = Count(ERegressionOutcome.FalseReject);
        int review = Count(ERegressionOutcome.StillReview);
        int error = Count(ERegressionOutcome.Error);
        int correct = Count(ERegressionOutcome.CorrectOk) + Count(ERegressionOutcome.CorrectNg);
        RegressionSummary = $"{rows.Count} 张：正确 {correct}，漏检 {escape}，误判 {falseReject}，仍需复核 {review}，出错 {error}";
        RegressionTone = escape > 0 ? Tone.Ng : falseReject + error > 0 ? Tone.Review : review > 0 ? Tone.Review : Tone.Ok;
        RegressionRows.ReplaceAll(rows
            .OrderBy(r => r.Outcome switch
            {
                ERegressionOutcome.Escape => 0,
                ERegressionOutcome.FalseReject => 1,
                ERegressionOutcome.Error => 2,
                ERegressionOutcome.StillReview => 3,
                _ => 4,
            })
            .Select(r => new RegressionRowItem
            {
                Case = r.Case,
                Name = r.Case.OriginalPath != null ? Path.GetFileName(r.Case.OriginalPath) : r.Case.ImageFile,
                Expected = DecisionText(r.Case.Decision),
                Actual = VerdictPresentation.ToText(r.Report.Verdict),
                OutcomeText = OutcomeText(r.Outcome),
                Tone = OutcomeTone(r.Outcome),
                Message = string.Join("；", ReviewStore.ReasonsOf(r.Report).Take(3).Select(x => x.Message)),
            }));
        Suggestions.ReplaceAll(ThresholdAdvisor.Suggest(recipe, rows).Select(s => new SuggestionRow(s)));
        _session.Status = "回归完成：" + RegressionSummary;
    }

    private void Apply(SuggestionRow? row)
    {
        if (row == null)
        {
            return;
        }

        if (row.Suggestion.HasConflict && !_session.Dialogs.Confirm(
                $"这条建议会放过 {row.Suggestion.NgCasesReleased} 张已确认的不良品。\n通常说明该参数区分不了好坏，应换检查方法而不是放宽阈值。\n\n仍然采用？", "阈值建议"))
        {
            return;
        }

        row.Suggestion.Entry.Set(_session.Recipe.Grading, row.Suggestion.Suggested);
        _session.NotifyRecipeEdited();
        row.Applied = true;
        _session.Status = $"已采用建议：{row.Name}（记得保存配方，再回归确认）";
        CommandManager.InvalidateRequerySuggested();
    }

    // ---------------- 文字 ----------------

    public static string DecisionText(EReviewDecision d)
    {
        return d switch
        {
            EReviewDecision.ConfirmedOk => "确认良品",
            EReviewDecision.ConfirmedNg => "确认不良",
            EReviewDecision.Discarded => "已舍弃",
            _ => "待复核",
        };
    }

    public static Tone DecisionTone(EReviewDecision d)
    {
        return d switch
        {
            EReviewDecision.ConfirmedOk => Tone.Ok,
            EReviewDecision.ConfirmedNg => Tone.Ng,
            EReviewDecision.Discarded => Tone.Neutral,
            _ => Tone.Review,
        };
    }

    private static string OutcomeText(ERegressionOutcome o)
    {
        return o switch
        {
            ERegressionOutcome.CorrectOk => "正确（良）",
            ERegressionOutcome.CorrectNg => "正确（不良）",
            ERegressionOutcome.FalseReject => "误判",
            ERegressionOutcome.Escape => "漏检",
            ERegressionOutcome.StillReview => "仍需复核",
            _ => "出错",
        };
    }

    private static Tone OutcomeTone(ERegressionOutcome o)
    {
        return o switch
        {
            ERegressionOutcome.CorrectOk or ERegressionOutcome.CorrectNg => Tone.Ok,
            ERegressionOutcome.Escape => Tone.Ng,
            ERegressionOutcome.Error => Tone.Error,
            _ => Tone.Review,
        };
    }

    public static string Format(GradeThresholds t)
    {
        return $"A {t.A:0.###} · B {t.B:0.###} · C {t.C:0.###} · D {t.D:0.###}";
    }
}
