using Microsoft.Win32;

namespace TwinCatMcp.Com;

/// <summary>Installed TwinCAT version and XAE builds, read from the registry and the file system only.</summary>
public sealed record TwinCatInstallation(string? Version, string? InstallDir, IReadOnlyList<string> XaeBuilds)
{
    public static TwinCatInstallation Read()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var system = root.OpenSubKey(@"SOFTWARE\Beckhoff\TwinCAT3\System");
        using var install = root.OpenSubKey(@"SOFTWARE\Beckhoff\TwinCAT3\3.1");
        var directory = install?.GetValue("InstallDir") as string;
        return new TwinCatInstallation(
            system?.GetValue("TcVersion") as string,
            directory,
            directory is null ? [] : FindBuilds(Path.Combine(directory, "Components", "Base")));
    }

    /// <summary>Each installed XAE build has its own Build_xxxx.yy folder, for example Build_4024.78.</summary>
    public static IReadOnlyList<string> FindBuilds(string baseDirectory) => Directory.Exists(baseDirectory)
        ? Directory.GetDirectories(baseDirectory, "Build_*")
            .Select(d => "3.1." + Path.GetFileName(d)["Build_".Length..])
            .Order(StringComparer.Ordinal)
            .ToList()
        : [];
}
