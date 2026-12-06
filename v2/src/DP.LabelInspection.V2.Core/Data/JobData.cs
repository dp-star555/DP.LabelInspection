using System;
using System.Collections.Generic;

namespace DP.LabelInspection.V2.Data;

/// <summary>
/// 一张标签的下发数据快照（打印内容）。构造时复制字段，检测期间不会被外部修改。
/// </summary>
public sealed class JobData
{
    public JobData(string jobId, IReadOnlyDictionary<string, string> fields, DateTimeOffset? issuedAt = null, DateTimeOffset? expiresAt = null)
    {
        if (string.IsNullOrWhiteSpace(jobId))
        {
            throw new ArgumentException("JobId 不能为空", nameof(jobId));
        }

        JobId = jobId;
        Fields = new Dictionary<string, string>(fields, StringComparer.Ordinal);
        IssuedAt = issuedAt ?? DateTimeOffset.Now;
        ExpiresAt = expiresAt;
    }

    public string JobId { get; }

    public IReadOnlyDictionary<string, string> Fields { get; }

    public DateTimeOffset IssuedAt { get; }

    public DateTimeOffset? ExpiresAt { get; }

    public bool IsExpired(DateTimeOffset now)
    {
        return ExpiresAt.HasValue && now > ExpiresAt.Value;
    }

    /// <summary>解析 "Key=Value" 多行文本（界面调试与文件下发共用）。</summary>
    public static JobData Parse(string jobId, string text, DateTimeOffset? expiresAt = null)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            int eq = line.IndexOf('=');
            if (eq <= 0)
            {
                throw new FormatException($"无法解析数据行（应为 Key=Value）: {line}");
            }

            string key = line.Substring(0, eq).Trim();
            dict[key] = line.Substring(eq + 1);
        }

        return new JobData(jobId, dict, DateTimeOffset.Now, expiresAt);
    }
}
