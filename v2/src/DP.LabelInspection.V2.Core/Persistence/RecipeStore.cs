using System;
using System.IO;
using System.Text.Json;
using DP.LabelInspection.V2.Recipes;
using DP.LabelInspection.V2.Results;

namespace DP.LabelInspection.V2.Persistence;

/// <summary>配方与报告的 JSON 读写。写入采用临时文件 + 原子替换，断电不会留下半个配方。</summary>
public static class RecipeStore
{
    public static string Serialize(InspectionRecipe recipe)
    {
        return JsonSerializer.Serialize(recipe, JsonOptions.Default);
    }

    public static InspectionRecipe Deserialize(string json)
    {
        InspectionRecipe recipe = JsonSerializer.Deserialize<InspectionRecipe>(json, JsonOptions.Default)
            ?? throw new InvalidDataException("配方为空");
        if (recipe.SchemaVersion > InspectionRecipe.CurrentSchemaVersion)
        {
            throw new InvalidDataException($"配方版本 {recipe.SchemaVersion} 高于本程序支持的 {InspectionRecipe.CurrentSchemaVersion}，请升级程序");
        }

        return recipe;
    }

    public static InspectionRecipe Load(string path)
    {
        return Deserialize(File.ReadAllText(path));
    }

    public static void Save(InspectionRecipe recipe, string path)
    {
        WriteAtomic(path, Serialize(recipe));
    }

    public static string SerializeReport(InspectionReport report)
    {
        return JsonSerializer.Serialize(report, JsonOptions.Default);
    }

    public static InspectionReport DeserializeReport(string json)
    {
        return JsonSerializer.Deserialize<InspectionReport>(json, JsonOptions.Default) ?? throw new InvalidDataException("报告为空");
    }

    public static void SaveReport(InspectionReport report, string path)
    {
        WriteAtomic(path, SerializeReport(report));
    }

    private static void WriteAtomic(string path, string content)
    {
        string full = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmp = full + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
        File.WriteAllText(tmp, content, new System.Text.UTF8Encoding(false));
        if (File.Exists(full))
        {
            File.Replace(tmp, full, null);
        }
        else
        {
            File.Move(tmp, full);
        }
    }
}
