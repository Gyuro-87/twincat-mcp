using System.Globalization;
using System.Text.RegularExpressions;

namespace TwinCatMcp.Com;

/// <summary>A registered DTE: its ProgID and the executable behind it (null when it does not exist).</summary>
public sealed record ShellRegistration(string ProgId, string? Executable);

/// <summary>Selection of the DTE ProgID. Versions are never hard-coded; only versioned ProgIDs are accepted.</summary>
public static partial class ProgIds
{
    [GeneratedRegex(@"^(TcXaeShell|VisualStudio)\.DTE\.([0-9]{1,4})\.([0-9]{1,4})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Versioned();

    public static bool IsVersioned(string progId) => Versioned().IsMatch(progId);

    public static bool IsTcXaeShell(string progId) =>
        IsVersioned(progId) && progId.StartsWith("TcXaeShell.", StringComparison.OrdinalIgnoreCase);

    /// <summary>A version-independent ProgID such as VisualStudio.DTE may resolve to a shell without TwinCAT, so it is refused.</summary>
    public static string Validate(string progId) => IsVersioned(progId)
        ? progId
        : throw new CliException($"'{progId}' is not a versioned DTE ProgID. Use for example TcXaeShell.DTE.15.0; see --detect.");

    public static Version VersionOf(string progId)
    {
        var match = Versioned().Match(progId);
        return new Version(
            int.Parse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[3].ValueSpan, CultureInfo.InvariantCulture));
    }

    /// <summary>Newest TcXaeShell whose executable exists; null when there is none. Visual Studio needs an explicit --progid.</summary>
    public static string? SelectDefault(IEnumerable<ShellRegistration> registrations) => registrations
        .Where(r => r.Executable is not null && IsTcXaeShell(r.ProgId))
        .OrderByDescending(r => VersionOf(r.ProgId))
        .FirstOrDefault()?.ProgId;
}
