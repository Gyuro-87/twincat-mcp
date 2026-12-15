namespace TwinCatMcp.Plc;

/// <summary>Whole-word search for identifiers over the code of a project, outside comments and strings. STA thread only.</summary>
public static class SymbolSearch
{
    /// <param name="scope">Paths whose objects and members are searched; null or empty searches everything.</param>
    public static List<CodeHit> Find(PlcReader reader, IReadOnlyCollection<string> names, IReadOnlyList<string>? scope)
    {
        var set = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hits = new List<CodeHit>();
        foreach (var code in Codes(reader, scope))
        {
            hits.AddRange(Find(code, set));
        }

        return hits;
    }

    public static IEnumerable<CodeHit> Find(PlcCode code, IReadOnlySet<string> names)
    {
        foreach (var (section, text) in Sections(code))
        {
            var lines = PlcCode.Lines(text);
            foreach (var line in StLexer.Words(text).Where(w => names.Contains(w.Text)).Select(w => w.Line).Distinct())
            {
                yield return new CodeHit(code.Path, section, line, lines[line - 1].Trim());
            }
        }
    }

    /// <summary>The code below the scope, each object once.</summary>
    public static List<PlcCode> Codes(PlcReader reader, IReadOnlyList<string>? scope)
    {
        var roots = scope is null || scope.Count == 0 ? [null] : scope.Select(s => (string?)s);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return roots.SelectMany(reader.CodeNodes).Where(n => seen.Add(n.Path)).Select(PlcReader.Read).ToList();
    }

    public static IEnumerable<(string Section, string Text)> Sections(PlcCode code)
    {
        if (code.Declaration is { } declaration)
        {
            yield return ("declaration", declaration);
        }

        if (code.Implementation is { } implementation)
        {
            yield return ("implementation", implementation);
        }
    }
}
