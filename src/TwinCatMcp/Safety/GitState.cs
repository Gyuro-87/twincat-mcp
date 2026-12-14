using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace TwinCatMcp.Safety;

/// <summary>Git state of a folder. WorkTree is null outside git; Error is set when git could not be asked.</summary>
public sealed record GitState(string? WorkTree, int ChangedFiles, string? Error)
{
    public static GitState Read(string directory)
    {
        try
        {
            var (exit, top) = Run(directory, "rev-parse", "--show-toplevel");
            if (exit != 0)
            {
                return new GitState(null, 0, null);
            }

            var (statusExit, status) = Run(directory, "status", "--porcelain");
            return new GitState(
                Path.GetFullPath(top.Trim()),
                status.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length,
                statusExit == 0 ? null : "git status failed");
        }
        catch (Exception e) when (e is Win32Exception or TimeoutException)
        {
            return new GitState(null, 0, $"git could not be run: {e.Message}");
        }
    }

    private static (int Exit, string Output) Run(string directory, params string[] arguments)
    {
        // stdin is redirected because our own carries the MCP protocol.
        using var process = Process.Start(new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        })!;
        process.StandardInput.Close();
        process.BeginErrorReadLine();
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(15_000))
        {
            process.Kill(true);
            throw new TimeoutException("no answer within 15 s");
        }

        return (process.ExitCode, output.GetAwaiter().GetResult());
    }
}
