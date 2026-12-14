namespace TwinCatMcp.Plc;

/// <summary>
/// Paths of PLC objects. Tools use "Plc1/POUs/FB_Motor/Reset"; XAE uses "TIPC^Plc1^Plc1 Project^POUs^FB_Motor^Reset".
/// </summary>
public static class PlcPath
{
    /// <summary>Path below the PLC project, as segments. The nested "... Project" node of an XAE path is dropped.</summary>
    public static string[] Parse(string path)
    {
        var xae = path.Contains('^');
        var segments = path.Trim().Split(xae ? '^' : '/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (xae && segments.Length > 0 && segments[0].Equals("TIPC", StringComparison.OrdinalIgnoreCase))
        {
            segments = segments.Length > 2 ? [segments[1], .. segments[3..]] : segments[1..];
        }

        return segments.Length > 0 ? segments : throw new ToolException("path must not be empty.");
    }

    /// <summary>
    /// Places where the path may be: with the PLC project as first segment, and without it when the solution has only
    /// one PLC project.
    /// </summary>
    public static IReadOnlyList<(string Project, string[] Below)> Candidates(string[] segments, IReadOnlyList<string> projects)
    {
        var candidates = projects.Where(p => p.Equals(segments[0], StringComparison.OrdinalIgnoreCase)).Select(p => (p, segments[1..])).ToList();
        if (projects.Count == 1)
        {
            candidates.Add((projects[0], segments));
        }

        return candidates;
    }

    /// <summary>True when the full path ends with the given segments, so that "FB_Motor/Reset" finds its object.</summary>
    public static bool EndsWith(string fullPath, string[] segments)
    {
        var full = fullPath.Split('/');
        return full.Length > segments.Length
            && full[^segments.Length..].SequenceEqual(segments, StringComparer.OrdinalIgnoreCase);
    }
}
