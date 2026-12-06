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

    /// <summary>原图坐标下的位置（可空）。</summary>
    public ImageRect? Rect { get; set; }

    public override string ToString()
    {
        return $"[{Verdict}] {Code}: {Message}";
    }
}
