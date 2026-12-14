using System.ComponentModel;
using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using TwinCatMcp.Plc;
using TwinCatMcp.Session;

namespace TwinCatMcp.Tools;

[McpServerToolType]
public sealed class CodeTools(XaeGateway gateway)
{
    private const int MaxTreeLines = 1000;
    private const int DefaultMaxChars = 40_000;
    private const string PathHelp = "Object path, e.g. Plc1/POUs/FB_Motor/Reset. A unique ending such as FB_Motor is enough.";
    private const string RootHelp = "Folder or object to start from; default: all PLC projects.";

    [McpServerTool(Name = "browse_project", ReadOnly = true, OpenWorld = false)]
    [Description("List the objects of the PLC project as a tree with their kinds. With glob: a flat list of matching paths.")]
    public Task<string> BrowseProject(
        [Description(RootHelp)] string? rootPath = null,
        [Description("Levels below the start; default: all.")] int? maxDepth = null,
        [Description("Also list methods, properties, actions and transitions.")] bool includeMembers = false,
        [Description("Filter with * and ?, matched against the name, or against the full path if it contains '/'.")] string? glob = null,
        CancellationToken cancellationToken = default)
        => CallAsync("browse_project", s =>
        {
            var reader = new PlcReader(s);
            var text = new StringBuilder();
            var lines = 0;
            var hidden = 0;
            foreach (var root in reader.Roots(rootPath))
            {
                if (glob is null)
                {
                    text.Append(root.Path).Append('\n');
                }

                foreach (var node in reader.Walk(root, maxDepth is > 0 ? root.Depth + maxDepth.Value : int.MaxValue))
                {
                    if (!includeMembers && PlcKinds.IsMember(node.Kind) && glob is null)
                    {
                        continue;
                    }

                    if (glob is not null && !FileSystemName.MatchesSimpleExpression(glob, glob.Contains('/') ? node.Path : node.Name))
                    {
                        continue;
                    }

                    if (lines >= MaxTreeLines)
                    {
                        hidden++;
                        continue;
                    }

                    lines++;
                    text.Append(glob is null ? new string(' ', 2 * (node.Depth - root.Depth)) + node.Name : node.Path)
                        .Append($"  [{PlcKinds.NameOf(node.Kind)}]\n");
                }
            }

            if (lines == 0)
            {
                text.Append(glob is null ? "(empty)\n" : $"No object matches '{glob}'.\n");
            }

            if (hidden > 0)
            {
                text.Append($"... {hidden} more not shown. Use rootPath, maxDepth or glob.\n");
            }

            return text.ToString();
        }, cancellationToken);

    [McpServerTool(Name = "get_pou_code", ReadOnly = true, OpenWorld = false)]
    [Description("Read declaration and implementation of one object (POU, member, DUT, GVL), including unsaved edits, with a content hash.")]
    public Task<string> GetPouCode(
        [Description(PathHelp)] string path,
        [Description("declaration or implementation; default: both.")] string? section = null,
        [Description("First line to return, counted per section.")] int? startLine = null,
        [Description("Last line to return.")] int? endLine = null,
        [Description("Also return the methods, properties, actions and transitions of the object.")] bool includeChildren = false,
        CancellationToken cancellationToken = default)
    {
        if (section is not (null or "declaration" or "implementation"))
        {
            throw new ToolException("section must be 'declaration' or 'implementation'.");
        }

        return CallAsync("get_pou_code", s =>
        {
            var reader = new PlcReader(s);
            var node = reader.Resolve(path);
            var text = new StringBuilder(PlcReader.Read(node).Format(section, startLine, endLine));
            var members = reader.Walk(node).ToList();
            if (includeChildren)
            {
                foreach (var member in members.Where(m => PlcKinds.HasCode(m.Kind)))
                {
                    text.Append(PlcReader.Read(member).Format(section));
                }
            }
            else if (members.Count > 0)
            {
                text.Append($"--- members: {string.Join(", ", members.Select(m => m.Path[(node.Path.Length + 1)..]))}\n");
            }

            return text.ToString();
        }, cancellationToken);
    }

    [McpServerTool(Name = "get_all_pou_code", ReadOnly = true, OpenWorld = false)]
    [Description("Read the code of all objects below rootPath, in pages. Continue with the offset given at the end of the reply.")]
    public Task<string> GetAllPouCode(
        [Description(RootHelp)] string? rootPath = null,
        [Description("Number of objects to skip.")] int offset = 0,
        [Description("Approximate page size in characters.")] int maxChars = DefaultMaxChars,
        CancellationToken cancellationToken = default)
        => CallAsync("get_all_pou_code", s =>
        {
            var nodes = new PlcReader(s).CodeNodes(rootPath).ToList();
            var text = new StringBuilder();
            var index = Math.Max(offset, 0);
            for (; index < nodes.Count; index++)
            {
                s.Abandoned.ThrowIfCancellationRequested();
                var code = PlcReader.Read(nodes[index]).Format();
                if (text.Length > 0 && text.Length + code.Length > maxChars)
                {
                    break;
                }

                text.Append(code);
            }

            text.Append(index < nodes.Count
                ? $"=== objects {offset + 1}-{index} of {nodes.Count}; continue with offset={index}\n"
                : $"=== end, {nodes.Count} objects\n");
            return text.ToString();
        }, cancellationToken);

    [McpServerTool(Name = "search_code", ReadOnly = true, OpenWorld = false)]
    [Description("Search the code of all objects for a text or regex, line by line. Returns object, section, line and text.")]
    public Task<string> SearchCode(
        [Description("Text to find, or a .NET regular expression with regex=true.")] string pattern,
        [Description("Treat pattern as a regular expression.")] bool regex = false,
        [Description("Default: false, as in ST.")] bool caseSensitive = false,
        [Description(RootHelp)] string? rootPath = null,
        [Description("Maximum number of hits to return.")] int maxResults = 100,
        CancellationToken cancellationToken = default)
    {
        var expression = PlcCode.SearchPattern(pattern, regex, caseSensitive);
        return CallAsync("search_code", s =>
        {
            var hits = new List<CodeHit>();
            var total = 0;
            var objects = 0;
            var diagrams = 0;
            try
            {
                foreach (var node in new PlcReader(s).CodeNodes(rootPath))
                {
                    s.Abandoned.ThrowIfCancellationRequested();
                    var code = PlcReader.Read(node);
                    objects++;
                    diagrams += code.GraphicalLanguage is null ? 0 : 1;
                    foreach (var hit in code.Search(expression))
                    {
                        if (total++ < maxResults)
                        {
                            hits.Add(hit);
                        }
                    }
                }
            }
            catch (RegexMatchTimeoutException e)
            {
                throw new ToolException("The regular expression is too slow. Simplify it.", e);
            }

            var text = new StringBuilder();
            text.AppendJoin('\n', hits).Append(hits.Count > 0 ? "\n" : "");
            text.Append($"=== {total} hits in {objects} objects{(total > hits.Count ? $", first {hits.Count} shown" : "")}");
            text.Append(diagrams > 0 ? $"; {diagrams} graphical implementations not searched\n" : "\n");
            return text.ToString();
        }, cancellationToken);
    }

    private Task<string> CallAsync(string tool, Func<XaeSession, string> work, CancellationToken cancellationToken)
        => gateway.CallAsync(tool, s =>
        {
            s.EnsureProject();
            return work(s);
        }, cancellationToken, ProjectTools.ConnectTimeout);
}
