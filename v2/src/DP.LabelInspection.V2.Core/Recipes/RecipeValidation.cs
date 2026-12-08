using System.Collections.Generic;

namespace DP.LabelInspection.V2.Recipes;

public sealed class RecipeValidation
{
    public List<string> Errors { get; } = new();

    public List<string> Warnings { get; } = new();

    public bool IsValid
    {
        get { return Errors.Count == 0; }
    }
}
