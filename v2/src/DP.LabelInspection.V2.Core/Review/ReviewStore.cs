using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DP.LabelInspection.V2.Imaging;
using DP.LabelInspection.V2.Persistence;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Review;

/// <summary>
/// 复核目录：每条记录一个 JSON（含报告）+ 一张图。Studio 和节点写同一种格式，
/// 所以节点在产线上攒下的复核项，可以在 Studio 里打开同一个目录逐条确认。
/// </summary>
public sealed class ReviewStore
{
    public ReviewStore(string directory)
    {
        Directory = Path.GetFullPath(directory);
    }

    public string Directory { get; }

    /// <summary>待复核项上限：超过后不再收新的（防止产线异常时写满磁盘）。</summary>
    public int MaxPending { get; set; } = 2000;

    public string ImagePath(ReviewCase c)
    {
        return Path.Combine(Directory, c.ImageFile);
    }

    /// <summary>
    /// 收一条复核项。图像：有原始文件就复制（保持原格式与位深），否则把内存中的图存成 BMP（有彩色存彩色）。
    /// 待复核项已满时返回 null。
    /// </summary>
    public ReviewCase? Add(InspectionReport report, GrayImage gray, ColorImage? color, string? originalPath, string source, string? configDigest = null)
    {
        System.IO.Directory.CreateDirectory(Directory);
        if (CountPending() >= MaxPending)
        {
            return null;
        }

        string id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
        string imageFile;
        if (originalPath != null && File.Exists(originalPath))
        {
            imageFile = id + Path.GetExtension(originalPath).ToLowerInvariant();
            File.Copy(originalPath, Path.Combine(Directory, imageFile));
        }
        else
        {
            imageFile = id + ".bmp";
            if (color != null)
            {
                ImageFile.SaveBmp(color, Path.Combine(Directory, imageFile));
            }
            else
            {
                ImageFile.SaveBmp(gray, Path.Combine(Directory, imageFile));
            }
        }

        var c = new ReviewCase
        {
            Id = id,
            Source = source,
            ImageFile = imageFile,
            OriginalPath = originalPath,
            RecipeName = report.RecipeName,
            ConfigDigest = configDigest,
            Verdict = report.Verdict,
            Reasons = ReasonsOf(report),
            Report = report,
        };
        Save(c);
        return c;
    }

    /// <summary>报告里导致非 Pass 的发现（最多 12 条，按严重程度）。</summary>
    public static List<ReviewReason> ReasonsOf(InspectionReport report)
    {
        IEnumerable<ReviewReason> global = report.Findings.Where(f => f.Verdict != EVerdict.Pass).Select(f => new ReviewReason(f.Code, f.Verdict, f.Message, ""));
        IEnumerable<ReviewReason> zones = report.Zones.SelectMany(z => z.Findings.Where(f => f.Verdict != EVerdict.Pass).Select(f => new ReviewReason(f.Code, f.Verdict, f.Message, z.Name)));
        IEnumerable<ReviewReason> bindings = report.Bindings.Where(b => b.Verdict != EVerdict.Pass).Select(b => new ReviewReason(b.Code.Length > 0 ? b.Code : "binding", b.Verdict, b.Message, b.BindingName));
        return global.Concat(zones).Concat(bindings).OrderByDescending(r => (int)r.Verdict).Take(12).ToList();
    }

    public void Save(ReviewCase c)
    {
        string path = Path.Combine(Directory, c.Id + ".json");
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(c, JsonOptions.Default));
        File.Move(tmp, path, true);
    }

    public IReadOnlyList<ReviewCase> List()
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            return Array.Empty<ReviewCase>();
        }

        var list = new List<ReviewCase>();
        foreach (string f in System.IO.Directory.EnumerateFiles(Directory, "*.json"))
        {
            try
            {
                ReviewCase? c = JsonSerializer.Deserialize<ReviewCase>(File.ReadAllText(f), JsonOptions.Default);
                if (c != null && c.Id.Length > 0)
                {
                    list.Add(c);
                }
            }
            catch (Exception)
            {
                // 写到一半的文件或别的 JSON：跳过。
            }
        }

        return list.OrderByDescending(c => c.CreatedAt).ToList();
    }

    public int CountPending()
    {
        return List().Count(c => c.Decision == EReviewDecision.Pending);
    }

    public void Decide(ReviewCase c, EReviewDecision decision, string? note)
    {
        c.Decision = decision;
        c.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        c.DecidedAt = decision == EReviewDecision.Pending ? null : DateTimeOffset.Now;
        Save(c);
    }

    public void Delete(ReviewCase c)
    {
        File.Delete(Path.Combine(Directory, c.Id + ".json"));
        string img = ImagePath(c);
        if (File.Exists(img))
        {
            File.Delete(img);
        }
    }
}
