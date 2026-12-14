using System.Globalization;
using Microsoft.Extensions.Logging;
using TwinCatMcp.Com;

namespace TwinCatMcp;

/// <summary>Invalid command line or environment setting.</summary>
public sealed class CliException(string message) : Exception(message);

/// <summary>Options set by the maintainer. They are the real limits of the server: no tool can change them.</summary>
public sealed record Cli
{
    public const string ProgIdVariable = "TWINCAT_MCP_PROGID";

    public string? ProgId { get; init; }
    public string? Solution { get; init; }
    public bool NoLaunch { get; init; }
    public bool AllowNoGit { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMilliseconds(60_000);
    public TimeSpan BuildTimeout { get; init; } = TimeSpan.FromMilliseconds(300_000);
    public LogLevel LogLevel { get; init; } = LogLevel.Warning;
    public bool Detect { get; init; }
    public bool Help { get; init; }
    public bool Version { get; init; }

    public const string HelpText = """
        twincat-mcp - MCP server for TwinCAT 3 XAE (stdio)

          --progid <id>          DTE ProgID (default: $TWINCAT_MCP_PROGID, else the newest registered TcXaeShell)
          --solution <path>      Bind the server to this .sln or .tsproj; every other solution is refused
          --no-launch            Only adopt a running XAE, never start one
          --allow-no-git         Allow changes to a solution outside a git work tree
          --timeout <ms>         COM call timeout (default: 60000)
          --build-timeout <ms>   Build timeout (default: 300000)
          --detect               Print installed shells, TwinCAT version and an MCP config, then exit
          --verbose, --debug     More logging on stderr
          --version, --help
        """;

    public static Cli Parse(IReadOnlyList<string> args, Func<string, string?> environment)
    {
        var cli = new Cli();
        for (var i = 0; i < args.Count; i++)
        {
            var option = args[i];
            cli = option switch
            {
                "--progid" => cli with { ProgId = ProgIds.Validate(Value()) },
                "--solution" => cli with { Solution = SolutionPath(Value()) },
                "--no-launch" => cli with { NoLaunch = true },
                "--allow-no-git" => cli with { AllowNoGit = true },
                "--timeout" => cli with { Timeout = Milliseconds(Value()) },
                "--build-timeout" => cli with { BuildTimeout = Milliseconds(Value()) },
                "--detect" => cli with { Detect = true },
                "--verbose" => cli with { LogLevel = cli.LogLevel < LogLevel.Information ? cli.LogLevel : LogLevel.Information },
                "--debug" => cli with { LogLevel = LogLevel.Debug },
                "--version" => cli with { Version = true },
                "--help" or "-h" => cli with { Help = true },
                _ => throw new CliException($"Unknown option '{option}'. See --help."),
            };

            string Value()
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new CliException($"Option {option} needs a value.");
                }

                return args[++i];
            }

            TimeSpan Milliseconds(string text) =>
                int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms > 0
                    ? TimeSpan.FromMilliseconds(ms)
                    : throw new CliException($"Option {option} needs a positive number of milliseconds, got '{text}'.");
        }

        if (cli.ProgId is null && environment(ProgIdVariable) is { } fromEnvironment && !string.IsNullOrWhiteSpace(fromEnvironment))
        {
            cli = cli with { ProgId = ProgIds.Validate(fromEnvironment.Trim()) };
        }

        return cli;
    }

    private static string SolutionPath(string path)
    {
        var extension = Path.GetExtension(path);
        if (!Path.IsPathFullyQualified(path)
            || !(extension.Equals(".sln", StringComparison.OrdinalIgnoreCase) || extension.Equals(".tsproj", StringComparison.OrdinalIgnoreCase)))
        {
            throw new CliException($"Option --solution needs the full path of a .sln or .tsproj file, got '{path}'.");
        }

        return Path.GetFullPath(path);
    }
}
