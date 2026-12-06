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
}
