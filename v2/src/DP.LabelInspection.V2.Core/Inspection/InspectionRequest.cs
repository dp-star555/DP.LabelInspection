using DP.LabelInspection.V2.Data;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Recipes;

namespace DP.LabelInspection.V2.Inspection;

/// <summary>一次检测请求：图像 + 配方 + 本次下发数据（可空）。</summary>
public sealed class InspectionRequest
{
    public InspectionRequest(GrayImage image, InspectionRecipe recipe, JobData? job = null)
    {
        Image = image;
        Recipe = recipe;
        Job = job;
    }

    public GrayImage Image { get; }

    public InspectionRecipe Recipe { get; }

    public JobData? Job { get; }

    /// <summary>彩色原图（可空）：只有颜色区需要；与 <see cref="Image"/> 同尺寸、像素一一对应。</summary>
    public ColorImage? Color { get; init; }

    /// <summary>图像已按配方做过几何矫正（编辑器显示的就是矫正后的图），检测时不再矫正。</summary>
    public bool AlreadyRectified { get; init; }

    /// <summary>调用方已找到的标签纸面（内部复用，避免重复定位）；为空则检测时自行定位。</summary>
    internal Zoning.LabelRegion? KnownLabelRegion { get; init; }

    /// <summary>非空时，自动分区读到的码追加到这里（内部用于判断标签是否倒置）。</summary>
    internal System.Collections.Generic.List<Engines.BarcodeReading>? CapturedReadings { get; init; }
}
