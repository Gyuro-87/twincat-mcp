using System.Text;

namespace TwinCatMcp.Plc;

/// <summary>An expression of a visualization with the result of the variable check.</summary>
public sealed record CheckedVariable(string Path, VisuExpression Expression, VariableResult Result)
{
    private const int MaxLines = 30;

    /// <summary>Counts, then the missing ones, then those that were not checked. Empty without any expression.</summary>
    /// <param name="withPath">For several visualizations.</param>
    public static string Format(IReadOnlyList<CheckedVariable> all, bool withPath = false)
    {
        if (all.Count == 0)
        {
            return "";
        }

        var text = new StringBuilder($"Variables: {Count(VariableState.Found)} found, {Count(VariableState.Missing)} missing, {Count(VariableState.NotChecked)} not checked. "
            + "This compares names only; the proof is a build in a project with a client that shows the visualization.\n");
        foreach (var (state, word) in new[] { (VariableState.Missing, "missing"), (VariableState.NotChecked, "not checked") })
        {
            var some = all.Where(c => c.Result.State == state).ToList();
            foreach (var c in some.Take(MaxLines))
            {
                text.Append($"{word}: {(withPath ? $"{c.Path} | " : "")}{c.Expression} ({c.Result.Reason})\n");
            }

            text.Append(some.Count > MaxLines ? $"... {some.Count - MaxLines} more {word}\n" : "");
        }

        return text.ToString();

        int Count(VariableState state) => all.Count(c => c.Result.State == state);
    }
}
