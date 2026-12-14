using Microsoft.Win32;

namespace TwinCatMcp.Com;

/// <summary>Reads DTE registrations from the registry. Starts nothing.</summary>
public static class ComRegistration
{
    public static IReadOnlyList<ShellRegistration> FindShells()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, RegistryView.Registry64);
        return root.GetSubKeyNames()
            .Where(ProgIds.IsVersioned)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(p => new ShellRegistration(p, LocalServerExe(root, p)))
            .ToList();
    }

    private static string? LocalServerExe(RegistryKey root, string progId)
    {
        using var clsidKey = root.OpenSubKey($@"{progId}\CLSID");
        if (clsidKey?.GetValue(null) is not string clsid)
        {
            return null;
        }

        // The 4024 shell is 32-bit, the 4026 shell 64-bit: each registers its server in its own view.
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var viewRoot = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
            using var server = viewRoot.OpenSubKey($@"CLSID\{clsid}\LocalServer32");
            if (ExecutableFromCommand(server?.GetValue(null) as string) is { } executable)
            {
                return executable;
            }
        }

        return null;
    }

    /// <summary>
    /// Executable of a LocalServer32 command line. Handles quoted paths and unquoted paths with spaces, with or
    /// without trailing arguments. Returns null when no existing file can be identified.
    /// </summary>
    public static string? ExecutableFromCommand(string? command, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var raw = command?.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        if (raw.StartsWith('"'))
        {
            var end = raw.IndexOf('"', 1);
            var quoted = end > 0 ? raw[1..end] : raw[1..];
            return exists(quoted) ? quoted : null;
        }

        if (exists(raw))
        {
            return raw;
        }

        // Unquoted with arguments: the longest prefix ending before a space that names an existing file.
        for (var i = raw.LastIndexOf(' '); i > 0; i = raw.LastIndexOf(' ', i - 1))
        {
            var candidate = raw[..i].TrimEnd();
            if (exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
