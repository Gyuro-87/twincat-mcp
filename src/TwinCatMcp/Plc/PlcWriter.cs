using System.Text.RegularExpressions;
using EnvDTE;
using TCatSysManagerLib;
using TwinCatMcp.Session;

namespace TwinCatMcp.Plc;

/// <summary>
/// Changes PLC objects. STA thread only, after ChangeGuard.
/// Text changes save the file of the object only. Creating, renaming and deleting also change the .plcproj, which XAE
/// can only save together with everything else, so these refuse to run while other items are unsaved.
/// </summary>
public sealed class PlcWriter(XaeSession session)
{
    private const int MaxUses = 20;

    public PlcReader Reader { get; } = new(session);

    public XaeSession Session => session;

    public Visualizations Visualizations { get; } = new(session);

    // ---- text

    /// <summary>Writes the given sections (null = unchanged), reads them back and saves the file.</summary>
    public PlcCode SetText(PlcNode node, string? declaration, string? implementation, string? expectedHash = null)
    {
        var before = PlcReader.Read(node);
        if (expectedHash is not null && !expectedHash.Equals(before.Hash, StringComparison.OrdinalIgnoreCase))
        {
            throw new ToolException($"{node.Path} has changed since it was read (hash {before.Hash}, expected {expectedHash}). Nothing was written. Current code:\n{before.Format()}");
        }

        Validate(node, before, declaration, implementation);
        var unsaved = UnsavedDocuments();
        var after = Write(node, before, declaration, implementation);
        if (!ReferenceEquals(after, before))
        {
            Save(node, after, unsaved);
        }

        return after;
    }

    private static void Validate(PlcNode node, PlcCode current, string? declaration, string? implementation)
    {
        if (declaration is not null)
        {
            if (current.Declaration is null)
            {
                throw new ToolException($"{node.Path} ({PlcKinds.NameOf(node.Kind)}) has no declaration.");
            }

            if (Declarations.Check(node.Kind, node.Name, declaration) is { } error)
            {
                throw new ToolException($"{error} Nothing was written.");
            }
        }

        if (implementation is not null && current.Implementation is null)
        {
            throw new ToolException(current.GraphicalLanguage is { } language
                ? $"The implementation of {node.Path} is a {language} diagram. It can only be edited in XAE."
                : $"{node.Path} ({PlcKinds.NameOf(node.Kind)}) has no implementation.");
        }
    }

    private static PlcCode Write(PlcNode node, PlcCode before, string? declaration, string? implementation)
    {
        declaration = declaration is null ? null : PlcCode.Normalize(declaration);
        implementation = implementation is null ? null : PlcCode.Normalize(implementation);
        var setDeclaration = declaration is not null && declaration != before.Declaration;
        var setImplementation = implementation is not null && implementation != before.Implementation;
        if (!setDeclaration && !setImplementation)
        {
            return before;
        }

        if (setDeclaration)
        {
            ((ITcPlcDeclaration)node.Item).DeclarationText = declaration!.Replace("\n", "\r\n");
        }

        if (setImplementation)
        {
            ((ITcPlcImplementation)node.Item).ImplementationText = implementation!.Replace("\n", "\r\n");
        }

        var after = PlcReader.Read(node);
        if ((setDeclaration && after.Declaration != declaration) || (setImplementation && after.Implementation != implementation))
        {
            throw new ToolException($"XAE stored a different text for {node.Path} than was written. It was not saved. Current code:\n{after.Format()}");
        }

        return after;
    }

    /// <summary>Writes and reads back without saving. For changes of several objects that are saved together.</summary>
    public static void WriteUnsaved(PlcNode node, string? declaration, string? implementation)
    {
        if (declaration is not null || implementation is not null)
        {
            var before = PlcReader.Read(node);
            Validate(node, before, declaration, implementation);
            Write(node, before, declaration, implementation);
        }
    }

    /// <summary>Puts back the code read earlier.</summary>
    public static void Restore(PlcNode node, PlcCode code) => Write(node, PlcReader.Read(node), code.Declaration, code.Implementation);

    // ---- creating

    /// <summary>Resolves the parent of a path that does not exist yet.</summary>
    public (PlcNode Parent, string Name) ResolveNew(string path)
    {
        var segments = PlcPath.Parse(path);
        if (segments.Length < 2)
        {
            throw new ToolException($"'{path}' has no parent. Give the full path of the new object, for example Plc1/POUs/FB_New.");
        }

        Declarations.CheckName(segments[^1]);
        var parent = Reader.Resolve(string.Join('/', segments[..^1]));
        return Child(parent, segments[^1]) is null
            ? (parent, segments[^1])
            : throw new ToolException($"{parent.Path}/{segments[^1]} already exists. Nothing was changed.");
    }

    public static PlcNode? Child(PlcNode parent, string name)
    {
        var item = XaeSession.Children(parent.Item).FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return item is null ? null : Node(parent, item);
    }

    private static PlcNode Node(PlcNode parent, ITcSmTreeItem item) => new(item, $"{parent.Path}/{item.Name}", item.ItemType, parent.Depth + 1);

    public static void RequireContainer(PlcNode parent)
    {
        if (parent.Depth != 0 && parent.Kind != PlcKinds.Folder)
        {
            throw new ToolException($"{parent.Path} is a {PlcKinds.NameOf(parent.Kind)}. This object needs a folder or the PLC project as parent.");
        }
    }

    public static void RequireOwner(PlcNode parent, bool interfaceAllowed)
    {
        if (parent.Kind is not (PlcKinds.FunctionBlock or PlcKinds.Program) && !(interfaceAllowed && parent.Kind == PlcKinds.Interface))
        {
            throw new ToolException(
                $"{parent.Path} is a {(parent.Depth == 0 ? "PLC project" : PlcKinds.NameOf(parent.Kind))}. "
                + $"The parent must be a function block{(interfaceAllowed ? ", program or interface" : " or program")}.");
        }
    }

    /// <summary>Creates one object without saving. Text that is given is written and read back.</summary>
    public static PlcNode Create(PlcNode parent, string name, int kind, object? info, string? declaration = null, string? implementation = null)
    {
        if (declaration is not null && Declarations.Check(kind, name, declaration) is { } error)
        {
            throw new ToolException($"{error} Nothing was created.");
        }

        var node = Node(parent, parent.Item.CreateChild(name, kind, "", info));
        if (declaration is not null || implementation is not null)
        {
            var created = PlcReader.Read(node);
            Validate(node, created, declaration, implementation);
            Write(node, created, declaration, implementation);
        }

        return node;
    }

    public static void Delete(PlcNode node) => node.Item.Parent.DeleteChild(node.Item.Name);

    /// <summary>
    /// Runs a change of the project structure and saves it. When it fails, the objects it has created are deleted again.
    /// </summary>
    public T ChangeStructure<T>(Func<List<PlcNode>, T> change)
    {
        var unsaved = session.UnsavedItems();
        if (unsaved.Count > 0)
        {
            throw new ToolException(
                $"Unsaved changes in XAE: {string.Join(", ", unsaved)}. This tool has to save the whole project, which would include them. "
                + "Nothing was changed. Ask the user, then use save_project.");
        }

        var created = new List<PlcNode>();
        T result;
        try
        {
            result = change(created);
        }
        catch (Exception e) when (!XaeGateway.IsGone(e))
        {
            try
            {
                foreach (var node in Enumerable.Reverse(created))
                {
                    Delete(node);
                }

                session.SaveAll();
            }
            catch (Exception second) when (e is ToolException)
            {
                // The first error says what to do, for example where the backup is.
                throw new ToolException($"{e.Message} Saving after that failed too: {second.Message.Trim()}", second);
            }

            throw;
        }

        session.SaveAll();
        var left = session.UnsavedItems();
        return left.Count == 0
            ? result
            : throw new ToolException($"The change was made, but XAE did not save: {string.Join(", ", left)}. Check XAE.");
    }

    // ---- uses

    /// <summary>Objects and visualizations that contain the name as a whole word, without the object itself.</summary>
    public string DescribeUses(PlcNode node)
    {
        var word = new Regex($@"(?<!\w){Regex.Escape(node.Name)}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var hits = Reader.CodeNodes(null)
            .Where(n => n.Path != node.Path && !n.Path.StartsWith(node.Path + "/", StringComparison.Ordinal))
            .SelectMany(n => PlcReader.Read(n).Search(word))
            .ToList();
        var visualizations = Visualizations.Uses(Visualizations.Find(Visualizations.ProjectOf(node)).Where(n => n.Path != node.Path), node.Name);
        if (hits.Count == 0 && visualizations.Count == 0)
        {
            return "No other object mentions the name.";
        }

        return (hits.Count == 0 ? "" : $"The name is mentioned {hits.Count} times elsewhere:\n{string.Join('\n', hits.Take(MaxUses))}{(hits.Count > MaxUses ? "\n..." : "")}\n")
            + (visualizations.Count == 0 ? "" : $"Places in visualizations with the name:\n{string.Join('\n', visualizations.Take(MaxUses))}{(visualizations.Count > MaxUses ? "\n..." : "")}\n");
    }

    // ---- saving

    public string SaveProject()
    {
        // The TwinCAT projects are saved also when XAE marks nothing as unsaved: they hold changes that it does not mark, such as the
        // TmcHash after a build or a version change from opening (pilot H2). ChangeRunner notes a change of TcVersion or TcVersionFixed.
        var unsaved = session.UnsavedItems();
        session.SaveAll();
        return unsaved.Count > 0 ? $"Saved: {string.Join(", ", unsaved)}" : "Nothing was marked unsaved; the TwinCAT projects were saved anyway.";
    }

    private List<Document> UnsavedDocuments() => session.Dte.Documents.Cast<Document>().Where(d => !d.Saved).ToList();

    /// <summary>Saves the document of this object and leaves unrelated unsaved ones alone.</summary>
    private void Save(PlcNode node, PlcCode code, List<Document> unsavedBefore)
    {
        var names = unsavedBefore.Select(d => d.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unsaved = UnsavedDocuments();
        var mine = unsaved.Where(d => !names.Contains(d.FullName)).ToList();
        if (mine.Count == 0)
        {
            // The engineer had already changed the same object: its document was unsaved before.
            var key = DocumentKey(node);
            mine = unsaved.Where(d => KeyOf(d.Name).Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        // XAE writes a GVL, data type or interface that is not open in an editor to its file at once, without a document.
        if (mine.Count == 0 && IsOnDisk(node, code))
        {
            return;
        }

        if (mine.Count != 1)
        {
            throw new ToolException($"{node.Path} was changed in XAE, but its document could not be identified and is not saved (unsaved: {string.Join(", ", unsaved.Select(d => d.Name))}). Use save_project.");
        }

        if (mine[0].Save() != vsSaveStatus.vsSaveSucceeded)
        {
            throw new ToolException($"{node.Path} was changed in XAE, but saving was cancelled. Check whether the file is read-only.");
        }
    }

    private bool IsOnDisk(PlcNode node, PlcCode code)
    {
        var file = DocumentKey(node).Split(';')[0];
        return session.TwinCatProjects()
            .SelectMany(p => Directory.EnumerateFiles(Path.GetDirectoryName(p.FullName)!, file + ".Tc*", SearchOption.AllDirectories))
            .Where(f => Path.GetFileNameWithoutExtension(f).Equals(file, StringComparison.OrdinalIgnoreCase))
            .Any(f => Contains(File.ReadAllText(f), code));
    }

    internal static bool Contains(string xml, PlcCode code)
    {
        var text = PlcCode.Normalize(xml);
        return new[] { code.Declaration, code.Implementation }.OfType<string>()
            .All(section => text.Contains($"<![CDATA[{section}]]>", StringComparison.Ordinal));
    }

    /// <summary>"FB_Pump" for the POU and "FB_Pump;FB_Pump.Level.Get" for a member, like the document names of XAE.</summary>
    private static string DocumentKey(PlcNode node)
    {
        var segments = node.Path.Split('/');
        var item = node.Item;
        var members = 0;
        while (PlcKinds.IsMember(item.ItemType))
        {
            members++;
            item = item.Parent;
        }

        var owner = segments[^(members + 1)];
        return members == 0 ? owner : $"{owner};{string.Join('.', segments[^(members + 1)..])}";
    }

    /// <summary>"FB_Pump.TcPOU;FB_Pump.Reset" without the file extension.</summary>
    internal static string KeyOf(string documentName)
    {
        var parts = documentName.Split(';', 2);
        var file = Path.GetFileNameWithoutExtension(parts[0]);
        return parts.Length == 1 ? file : $"{file};{parts[1]}";
    }
}
