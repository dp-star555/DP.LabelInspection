using System;
using System.Collections.Generic;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Review;

/// <summary>人工复核结论。</summary>
public enum EReviewDecision
{
    /// <summary>待复核。</summary>
    Pending = 0,

    /// <summary>确认是良品（系统判复核 / NG 属于误判）。</summary>
    ConfirmedOk = 1,

    /// <summary>确认是不良品。</summary>
    ConfirmedNg = 2,

    /// <summary>图像本身有问题（没拍到、拍糊了），不作为样本。</summary>
    Discarded = 3,
}

/// <summary>复核项里记下的一条原因（来自报告的发现）。</summary>
public sealed record ReviewReason(string Code, EVerdict Verdict, string Message, string Zone);

/// <summary>
/// 一条复核记录：图像文件 + 当时的报告 + 人工结论。确认过的记录就是“样本库”，用于回归测试和阈值建议。
/// </summary>
public sealed class ReviewCase
{
    public string Id { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>来源（工作台 / 批量 / 节点 + 周期号）。</summary>
    public string Source { get; set; } = "";

    /// <summary>复核目录下的图像文件名。</summary>
    public string ImageFile { get; set; } = "";

    /// <summary>原始图像路径（有的话，仅供追溯）。</summary>
    public string? OriginalPath { get; set; }

    public string RecipeName { get; set; } = "";

    /// <summary>节点配置包摘要（节点产生的记录才有）。</summary>
    public string? ConfigDigest { get; set; }

    /// <summary>当时系统的判定。</summary>
    public EVerdict Verdict { get; set; }

    public List<ReviewReason> Reasons { get; set; } = new();

    public EReviewDecision Decision { get; set; }

    public string? DecisionNote { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>当时的完整报告（显示缺陷位置用）。</summary>
    public InspectionReport? Report { get; set; }

    public bool IsLabeled
    {
        get { return Decision is EReviewDecision.ConfirmedOk or EReviewDecision.ConfirmedNg; }
    }
}
