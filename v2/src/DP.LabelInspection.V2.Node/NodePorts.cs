using System.Collections.Generic;

namespace DP.LabelInspection.V2.Node;

public enum EPortDirection
{
    Input,
    Output,
}

/// <summary>端口说明（供流程设计器和配置页显示）。</summary>
public sealed record NodePort(string Key, string Name, EPortDirection Direction, string TypeName, string Description);

/// <summary>标签检测节点的输入输出契约。节点只有一个“成功”出口，下游按“判定”输出分支。</summary>
public static class NodePorts
{
    public const string Image = "image";
    public const string ColorImage = "color_image";
    public const string JobData = "job_data";
    public const string CycleId = "cycle_id";
    public const string Verdict = "verdict";
    public const string ReadVerdict = "read_verdict";
    public const string QualityVerdict = "quality_verdict";
    public const string ReadMargin = "read_margin";
    public const string ChecksComplete = "checks_complete";
    public const string ImagingProblems = "imaging_problems";
    public const string Readings = "readings";
    public const string Report = "report";
    public const string ConfigDigest = "config_digest";
    public const string QualityAlerts = "quality_alerts";

    public static IReadOnlyList<NodePort> All { get; } = new[]
    {
        new NodePort(Image, "待检图像", EPortDirection.Input, "GrayImage（Gray8；宿主负责从 BGR/stride 转换）", "只能绑定上游图像，不作为常量保存在配置里"),
        new NodePort(ColorImage, "彩色图像", EPortDirection.Input, "ColorImage?（RGB；可不连）", "只有颜色区需要；与待检图像同尺寸。黑白相机不连，配方里有颜色区时该区报“需要彩色图像”"),
        new NodePort(JobData, "下发数据", EPortDirection.Input, "JobData?", "MES/上位机下发的字段；按字段名自动配对区域，过期视为缺失"),
        new NodePort(CycleId, "采集周期", EPortDirection.Input, "string?", "流程周期 ID，写入报告便于追溯"),
        new NodePort(Verdict, "判定", EPortDirection.Output, "EVerdict（OK/NG/复核/错误）", "产品结论；下游条件节点按它分支"),
        new NodePort(ReadVerdict, "识别结论", EPortDirection.Output, "EVerdict", "只看识别与内容：读不出、读不准、内容不符。质量差但读得出的标签这里是 OK"),
        new NodePort(QualityVerdict, "质量结论", EPortDirection.Output, "EVerdict", "只看印刷质量：等级、粘连断笔漏印、压缩、污点。与识别结论分开，便于“读得出但印得差”单独分流或统计"),
        new NodePort(ReadMargin, "识别余量", EPortDirection.Output, "int?（0–4）", "各区域识别余量的最小值：图像逐级变差后还能读出几级。需在策略里开启“测识别余量”，未开启或无可读区域时为 null。余量低说明现在读得出、但现场稍有变化就可能读不出"),
        new NodePort(ChecksComplete, "检查完整", EPortDirection.Output, "bool + 未完成项", "所有要求的识别/评级都实际执行了；false 不等于发现缺陷"),
        new NodePort(ImagingProblems, "成像问题", EPortDirection.Output, "string[]", "image_noisy / image_glare / code_perspective / code_low_resolution 等成像方面的问题，提示调相机与光源，不是印刷 NG"),
        new NodePort(Readings, "读数", EPortDirection.Output, "Dictionary<区域, string[]>", "一个区域可以有多个码，不只取第一个"),
        new NodePort(Report, "完整报告", EPortDirection.Output, "InspectionReport", "区域、发现、绑定、阶段耗时、旋正/纠偏角度"),
        new NodePort(QualityAlerts, "质量趋势预警", EPortDirection.Output, "TrendAlert[]", "打印质量比基线明显下滑、接近下限或尺寸漂移（标签仍可能合格）；IsNew 为本张新出现，可只在新出现时提醒换色带/清洁打印头"),
        new NodePort(ConfigDigest, "配置摘要", EPortDirection.Output, "string", "本次实际使用的配置包 SHA-256"),
    };
}
