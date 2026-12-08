using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Input;
using DP.LabelInspection.V2.Wpf.Controls;
using DP.LabelInspection.V2.Wpf.Controls.Mvvm;
using DP.LabelInspection.V2.Studio.Wizard;
using DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

namespace DP.LabelInspection.V2.Studio;

/// <summary>主窗口：五个页面共用一份工作台配方（节点页有自己的副本），页面之间用导航切换，不关闭不重建。</summary>
public sealed class ShellViewModel : ObservableObject, IDisposable
{
    public const string WorkbenchPage = "workbench";
    public const string GlyphsPage = "glyphs";
    public const string TrainingPage = "training";
    public const string NodePage = "node";
    public const string ReviewPage = "review";

    private readonly StudioHost _host;
    private string _page = WorkbenchPage;
    private bool _showShortcuts;

    public ShellViewModel()
    {
        _host = new StudioHost();
        Session = new EditorSession(_host);
        Glyphs = new GlyphStudioViewModel(Session);
        Training = new ReferenceTrainingViewModel(Session);
        Node = new NodeEditorViewModel(_host, Session);
        Review = new ReviewViewModel(Session);
        WizardCommand = new RelayCommand(OpenWizard, () => !Session.IsBusy);

        NavigateCommand = new RelayCommand(p => Navigate(p as string ?? WorkbenchPage));
        ToggleShortcutsCommand = new RelayCommand(() => ShowShortcuts = !ShowShortcuts);
        Session.NavigateRequested += (_, page) => Navigate(page);
        Node.Session.NavigateRequested += (_, page) => NavigateFromNode(page);
        Session.PropertyChanged += OnSessionChanged;
        Node.Session.PropertyChanged += OnSessionChanged;
        Review.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ReviewViewModel.PendingCount))
            {
                Raise(nameof(PendingReviews));
            }
        };
    }

    public EditorSession Session { get; }

    public GlyphStudioViewModel Glyphs { get; }

    public ReferenceTrainingViewModel Training { get; }

    public NodeEditorViewModel Node { get; }

    public ReviewViewModel Review { get; }

    /// <summary>新建配方向导（独立软件专有）。</summary>
    public ICommand WizardCommand { get; }

    /// <summary>由主窗口提供：显示向导窗口（模态）。</summary>
    public Func<RecipeWizardViewModel, bool?>? ShowWizard { get; set; }

    public ICommand NavigateCommand { get; }

    /// <summary>F1：显示/隐藏快捷键说明。</summary>
    public ICommand ToggleShortcutsCommand { get; }

    public bool ShowShortcuts
    {
        get { return _showShortcuts; }
        set { Set(ref _showShortcuts, value); }
    }

    /// <summary>快捷键说明（F1 弹出）。改快捷键时同步改这里。</summary>
    public IReadOnlyList<ShortcutItem> Shortcuts { get; } = new[]
    {
        new ShortcutItem("Ctrl+1 … 5", "切换页面：工作台 / 字库 / 良品 / 复核 / 节点"),
        new ShortcutItem("Ctrl+O", "打开图像（也可以拖进窗口）"),
        new ShortcutItem("F5", "检测当前图像"),
        new ShortcutItem("Esc", "取消正在进行的检测"),
        new ShortcutItem("Ctrl+N", "新建空白配方"),
        new ShortcutItem("Ctrl+Shift+O", "打开配方"),
        new ShortcutItem("Ctrl+S", "保存配方"),
        new ShortcutItem("Ctrl+Shift+S", "配方另存为"),
        new ShortcutItem("拖动空白处", "画新区域"),
        new ShortcutItem("方向键", "微调选中区域（Ctrl ×10，Shift 改尺寸）"),
        new ShortcutItem("Delete", "删除选中区域"),
        new ShortcutItem("Ctrl+D", "复制选中区域"),
        new ShortcutItem("Ctrl+滚轮", "缩放图像"),
        new ShortcutItem("F2 / F3 / F4", "复核页：确认 OK / 确认 NG / 丢弃"),
        new ShortcutItem("F1", "显示本说明"),
    };

    /// <summary>窗口标题：配方名（有改动加 *）。</summary>
    public string WindowTitle
    {
        get { return "标签检测 Studio — " + Session.Title; }
    }

    /// <summary>顶栏配方名下面的一行：文件名，或“未保存”。</summary>
    public string RecipeFileLine
    {
        get { return Session.IsDirty ? Session.RecipeFileText + " · 有未保存改动" : Session.RecipeFileText; }
    }

    public string Page
    {
        get { return _page; }
        private set
        {
            if (Set(ref _page, value))
            {
                RaiseMany(nameof(IsWorkbench), nameof(IsGlyphs), nameof(IsTraining), nameof(IsNode), nameof(IsReview), nameof(Status), nameof(IsBusy), nameof(ShowsWorkbenchRecipe));
            }
        }
    }

    public bool IsWorkbench
    {
        get { return _page == WorkbenchPage; }
        set { if (value) Navigate(WorkbenchPage); }
    }

    public bool IsGlyphs
    {
        get { return _page == GlyphsPage; }
        set { if (value) Navigate(GlyphsPage); }
    }

    public bool IsTraining
    {
        get { return _page == TrainingPage; }
        set { if (value) Navigate(TrainingPage); }
    }

    public bool IsNode
    {
        get { return _page == NodePage; }
        set { if (value) Navigate(NodePage); }
    }

    public bool IsReview
    {
        get { return _page == ReviewPage; }
        set { if (value) Navigate(ReviewPage); }
    }

    public int PendingReviews
    {
        get { return Review.PendingCount; }
    }

    /// <summary>工作台、字库、良品页编辑的是工作台配方；节点页编辑节点自己的副本。</summary>
    public bool ShowsWorkbenchRecipe
    {
        get { return _page != NodePage; }
    }

    private EditorSession ActiveSession
    {
        get { return _page == NodePage ? Node.Session : Session; }
    }

    public string Status
    {
        get { return ActiveSession.Status; }
    }

    public bool IsBusy
    {
        get { return ActiveSession.IsBusy; }
    }

    public string EngineSummary
    {
        get { return _host.EngineSummary; }
    }

    public string Version
    {
        get { return "v" + (typeof(ShellViewModel).Assembly.GetName().Version?.ToString(3) ?? "2"); }
    }

    public async Task StartAsync()
    {
        Session.Status = "正在查找并加载识别模型…";
        await _host.TryAutoLoadAsync();
        Session.RefreshEngines();
        Node.Session.RefreshEngines();
        Session.Status = _host.ModelPaths.Recognizer.Length == 0
            ? "就绪。未找到 OCR 模型：把 rec.onnx / dict.txt（可选 det.onnx）放到程序目录 models\\ 下，或在工作台“引擎”页加载。"
            : "就绪";
        Raise(nameof(EngineSummary));
    }

    public void Navigate(string page)
    {
        switch (page)
        {
            case GlyphsPage:
                Glyphs.Activate();
                break;
            case TrainingPage:
                Training.Activate();
                break;
            case NodePage:
                Node.Activate();
                break;
            case ReviewPage:
                break;
            default:
                page = WorkbenchPage;
                break;
        }

        Page = page;
    }

    /// <summary>
    /// 节点页里点了“字库制作 / 良品模型”：这些页面编辑的是工作台配方，所以先把节点配方复制到工作台再前往，
    /// 调完后在节点页点“从工作台导入配方”带回来。
    /// </summary>
    private void NavigateFromNode(string page)
    {
        if (page is GlyphsPage or TrainingPage
            && _host.Confirm("字库制作、良品模型、标定与评级都在工作台配方上进行。\n\n把节点配方复制到工作台并前往？调整完后在节点页点“从工作台导入配方”带回。", "前往")
            && Node.ExportToWorkbench())
        {
            Navigate(page);
        }
    }

    private void OpenWizard()
    {
        if (ShowWizard == null)
        {
            return;
        }

        var vm = new RecipeWizardViewModel(Session);
        if (ShowWizard(vm) == true)
        {
            Navigate(WorkbenchPage);
        }
    }

    /// <summary>关闭前确认：工作台配方有未保存改动时询问。</summary>
    public bool ConfirmClose()
    {
        return !Session.IsDirty || _host.Confirm("工作台的配方有未保存的改动，确定退出？", "退出");
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ReferenceEquals(sender, Session)
            && e.PropertyName is nameof(EditorSession.Title) or nameof(EditorSession.IsDirty) or nameof(EditorSession.RecipeFileText))
        {
            RaiseMany(nameof(WindowTitle), nameof(RecipeFileLine));
        }

        if (!ReferenceEquals(sender, ActiveSession))
        {
            return;
        }

        if (e.PropertyName == nameof(EditorSession.Status))
        {
            Raise(nameof(Status));
        }
        else if (e.PropertyName == nameof(EditorSession.IsBusy))
        {
            Raise(nameof(IsBusy));
        }
        else if (e.PropertyName == nameof(EditorSession.EngineStatus))
        {
            Raise(nameof(EngineSummary));
        }
    }

    public void Dispose()
    {
        _host.Dispose();
    }
}
