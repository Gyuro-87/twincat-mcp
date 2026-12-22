using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TwinCatMcp.Session;

/// <summary>
/// Unexpected errors with their full stack, in a local file only (SPEC_0_6 5.3). The reply carries the type and the place,
/// never the stack. %LOCALAPPDATA%\twincat-mcp\logs\errors.log, cut to its last 1 MB.
/// </summary>
public static class ErrorLog
{
    public const long MaxBytes = 1024 * 1024;

    /// <summary>Arguments that hold code or element content; they are left out of the log.</summary>
    private static readonly HashSet<string> CodeArguments = new(StringComparer.OrdinalIgnoreCase)
    {
        "declaration", "implementation", "edits", "content", "code", "text", "elements", "xml",
    };

    private static readonly Lock Gate = new();

    private static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>The arguments of the tool call that is running, set by the filter of the server.</summary>
    public static readonly AsyncLocal<IDictionary<string, JsonElement>?> Arguments = new();

    /// <summary>For tests; null means the default folder.</summary>
    internal static string? FolderOverride { get; set; }

    public static string File => Path.Combine(
        FolderOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "twincat-mcp", "logs"), "errors.log");

    /// <summary>The first method of the server in the stack, as "EditTools.RenameObject line 120", or null.</summary>
    public static string? Place(Exception error)
    {
        foreach (var frame in new StackTrace(error, true).GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType;
            if (method is null || type?.Namespace is not { } ns || !ns.StartsWith("TwinCatMcp", StringComparison.Ordinal))
            {
                continue;
            }

            // Lambdas and iterators live in generated types such as "<>c__DisplayClass5_0" with methods such as "<Run>b__0".
            var name = method.Name.StartsWith('<') && method.Name.IndexOf('>') is var end and > 1 ? method.Name[1..end] : method.Name;
            while (type.DeclaringType is { } outer && type.Name.StartsWith('<'))
            {
                if (type.Name.IndexOf('>') is var close and > 1)
                {
                    name = type.Name[1..close];
                }

                type = outer;
            }

            var line = frame.GetFileLineNumber();
            return line > 0 ? string.Create(CultureInfo.InvariantCulture, $"{type.Name}.{name} line {line}") : $"{type.Name}.{name}";
        }

        return null;
    }

    /// <summary>Appends the error. Never throws: a log that cannot be written must not hide the error itself.</summary>
    public static bool Write(string tool, Exception error)
    {
        try
        {
            var entry = Entry(DateTime.Now, ServerInfo.Version, tool, Arguments.Value, error);
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File)!);
                System.IO.File.AppendAllText(File, entry, Utf8);
                Trim(File);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static string Entry(DateTime time, string version, string tool, IDictionary<string, JsonElement>? arguments, Exception error) =>
        new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"=== {time:yyyy-MM-dd HH:mm:ss} twincat-mcp {version} {tool}\n")
            .Append(CultureInfo.InvariantCulture, $"arguments: {Describe(arguments)}\n")
            .Append(error.ToString().Replace("\r\n", "\n", StringComparison.Ordinal)).Append("\n\n")
            .ToString();

    /// <summary>Short values as given; code, content, lists and long values only by their size.</summary>
    internal static string Describe(IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null || arguments.Count == 0)
        {
            return "none";
        }

        return string.Join(", ", arguments.Select(a => $"{a.Key}={Value(a.Key, a.Value)}"));

        static string Value(string key, JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Array => $"[{value.GetArrayLength()} items]",
            JsonValueKind.Object => "{...}",
            JsonValueKind.String when CodeArguments.Contains(key) => $"({value.GetString()!.Length} characters)",
            JsonValueKind.String when value.GetString()!.Length > 200 => $"({value.GetString()!.Length} characters)",
            _ when CodeArguments.Contains(key) => "(...)",
            _ => value.GetRawText(),
        };
    }

    /// <summary>Keeps the last MaxBytes, starting at an entry.</summary>
    internal static void Trim(string file)
    {
        var info = new FileInfo(file);
        if (!info.Exists || info.Length <= MaxBytes)
        {
            return;
        }

        var bytes = System.IO.File.ReadAllBytes(file);
        var tail = Encoding.UTF8.GetString(bytes, bytes.Length - (int)MaxBytes, (int)MaxBytes);
        var start = tail.IndexOf("\n=== ", StringComparison.Ordinal);
        System.IO.File.WriteAllText(file, start >= 0 ? tail[(start + 1)..] : tail, Utf8);
    }
}
