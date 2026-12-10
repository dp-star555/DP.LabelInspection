using DP.LabelInspection.V2.Imaging;

namespace DP.LabelInspection.V2.Results;

/// <summary>一条检测发现。Code 是稳定的机器可读代码，Message 为中文说明。</summary>
public sealed class Finding
{
    public Finding() { }

    public Finding(string code, EVerdict verdict, string message, ImageRect? rect = null)
    {
        Code = code;
        Verdict = verdict;
        Message = message;
        Rect = rect;
    }

    public string Code { get; set; } = "";

    public EVerdict Verdict { get; set; }

    public string Message { get; set; } = "";

    private EFindingAspect? _aspect;

    /// <summary>所属方面（识别/内容/印刷质量/成像/定位/系统）。默认按代码查表，个别场景可显式指定。</summary>
    public EFindingAspect Aspect
    {
        get { return _aspect ?? FindingAspects.Of(Code); }
        set { _aspect = value; }
    }

    /// <summary>原图坐标下的位置（可空）。</summary>
    public ImageRect? Rect { get; set; }

    public override string ToString()
    {
        return $"[{Verdict}] {Code}: {Message}";
    }
}
